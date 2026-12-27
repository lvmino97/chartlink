#!/usr/bin/env python3
"""
ChartLink Relay - tiny zero-dependency rendezvous + NAT-friendly transfer relay
for the ChartLink Clone Hero mod.

Run:
    python relay.py --host 0.0.0.0 --port 8765

Friends point their ChartLink Settings -> Relay URL at http://<your-ip-or-host>:8765
and use the same room code. The relay only forwards catalogs and files between
mod clients in the same room; it does not download anything from the internet.
"""
from __future__ import annotations

import argparse
import json
import socket
import sys
import threading
import time
import uuid
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, unquote, urlparse

VERSION = "1.0.0"
MAX_JSON_BODY = 64 * 1024 * 1024
MAX_PENDING_PER_PEER = 16
MAX_TRANSFERS_PER_ROOM = 256
UPLOAD_CHUNK = 128 * 1024
QUEUE_HIGH_WATER = 8
TRANSFER_DOWNLOAD_TIMEOUT = 100.0
TRANSFER_UPLOAD_WAIT_DOWNLOADER = 30.0


class Transfer:
    def __init__(self, transfer_id: str, room: str, peer_id: str, song_id: str):
        self.id = transfer_id
        self.room = room
        self.peer_id = peer_id
        self.song_id = song_id
        self.created = time.time()
        self.uploader_started = False
        self.uploader_headers: dict[str, str] = {}
        self.upload_error: str | None = None
        self.content_length: int = 0
        self.downloader_attached = False
        self.uploader_done = False
        self.uploader_aborted = False
        self.downloader_done = False
        self.canceled = False
        self.chunks: deque[bytes] = deque()
        self.finished_at: float | None = None


class Peer:
    def __init__(self, peer_id: str):
        self.peer_id = peer_id
        self.info: dict = {}
        self.last_seen = time.time()
        self.library: dict | None = None
        self.pending: deque[str] = deque()


class Room:
    def __init__(self, room_id: str):
        self.room_id = room_id
        self.peers: dict[str, Peer] = {}
        self.transfers: dict[str, Transfer] = {}


class State:
    def __init__(self, ttl: float):
        self.lock = threading.RLock()
        self.cv = threading.Condition(self.lock)
        self.rooms: dict[str, Room] = {}
        self.ttl = ttl

    def room(self, room_id: str, create: bool = False) -> Room | None:
        room = self.rooms.get(room_id)
        if room is None and create:
            room = Room(room_id)
            self.rooms[room_id] = room
        return room

    def prune_locked(self) -> None:
        now = time.time()
        for room_id in list(self.rooms):
            room = self.rooms[room_id]
            for pid in list(room.peers):
                peer = room.peers[pid]
                if now - peer.last_seen > self.ttl:
                    del room.peers[pid]
            # Drop finished/abandoned transfers.
            for tid in list(room.transfers):
                tr = room.transfers[tid]
                age = now - tr.created
                stale = (tr.finished_at is not None and now - tr.finished_at > 60) or age > 600 or (
                    not tr.uploader_started and age > 180 and not tr.downloader_attached)
                if stale:
                    tr.canceled = True
                    del room.transfers[tid]
            if not room.peers and not room.transfers:
                del self.rooms[room_id]
        self.cv.notify_all()


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "ChartLinkRelay/" + VERSION
    state: State
    verbose: bool = False

    def log_message(self, fmt, *args):  # noqa: A003
        if self.verbose:
            sys.stderr.write("[relay] %s - %s\n" % (self.address_string(), fmt % args))

    # ------------------------------------------------------------ helpers
    def _send_json(self, status: int, obj: dict) -> None:
        body = json.dumps(obj, separators=(",", ":")).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError, OSError):
            pass

    def _send_empty(self, status: int) -> None:
        self.send_response(status)
        self.send_header("Content-Length", "0")
        self.end_headers()

    def _read_json(self) -> dict | None:
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            return None
        if length <= 0 or length > MAX_JSON_BODY:
            return None
        data = self.rfile.read(length)
        try:
            return json.loads(data.decode("utf-8"))
        except Exception:
            return None

    def _read_body(self, length: int) -> bytes:
        remaining = length
        parts = []
        while remaining > 0:
            chunk = self.rfile.read(min(remaining, 1024 * 1024))
            if not chunk:
                break
            parts.append(chunk)
            remaining -= len(chunk)
        return b"".join(parts)

    def _parts(self) -> list[str]:
        path = urlparse(self.path).path
        return [unquote(p) for p in path.strip("/").split("/") if p != ""]

    def _base(self) -> str:
        host = self.headers.get("Host") or (self.server.server_address[0] + ":" + str(self.server.server_address[1]))
        return "http://" + host

    # ------------------------------------------------------------ routing
    def do_GET(self):  # noqa: N802
        parts = self._parts()
        if parts == ["health"]:
            with self.state.lock:
                self.state.prune_locked()
                rooms = len(self.state.rooms)
                peers = sum(len(r.peers) for r in self.state.rooms.values())
            self._send_json(200, {"ok": True, "service": "chartlink-relay", "version": VERSION, "rooms": rooms, "peers": peers})
            return
        if len(parts) == 6 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers" and parts[5] == "requests":
            self._handle_requests(parts[2], parts[4])
            return
        if len(parts) == 6 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers" and parts[5] == "library":
            self._handle_get_library(parts[2], parts[4])
            return
        if len(parts) == 4 and parts[0] == "v1" and parts[1] == "transfers" and parts[3] == "download":
            self._handle_transfer_download(parts[2])
            return
        self._send_json(404, {"error": "not found"})

    def do_POST(self):  # noqa: N802
        parts = self._parts()
        if len(parts) == 4 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers":
            self._handle_register(parts[2])
            return
        if len(parts) == 6 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers" and parts[5] == "transfers":
            self._handle_create_transfer(parts[2], parts[4])
            return
        self._send_json(404, {"error": "not found"})

    def do_PUT(self):  # noqa: N802
        parts = self._parts()
        if len(parts) == 6 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers" and parts[5] == "library":
            self._handle_put_library(parts[2], parts[4])
            return
        if len(parts) == 4 and parts[0] == "v1" and parts[1] == "transfers" and parts[3] == "upload":
            self._handle_transfer_upload(parts[2])
            return
        self._send_json(404, {"error": "not found"})

    def do_DELETE(self):  # noqa: N802
        parts = self._parts()
        if len(parts) == 5 and parts[0] == "v1" and parts[1] == "rooms" and parts[3] == "peers":
            self._handle_leave(parts[2], parts[4])
            return
        self._send_json(404, {"error": "not found"})

    # ------------------------------------------------------------ presence + catalog
    def _handle_register(self, room_id: str):
        body = self._read_json()
        if not isinstance(body, dict):
            self._send_json(400, {"error": "invalid JSON body"})
            return
        peer_id = str(body.get("peerId") or "").strip()
        if not peer_id or len(peer_id) > 128:
            self._send_json(400, {"error": "peerId required"})
            return
        if not room_id or len(room_id) > 64:
            self._send_json(400, {"error": "invalid room"})
            return
        info = {
            "peerId": peer_id,
            "name": str(body.get("name") or "Friend")[:64],
            "port": int(body.get("port") or 0),
            "libraryRevision": str(body.get("libraryRevision") or "empty")[:64],
            "count": int(body.get("count") or 0),
            "relay": bool(body.get("relay", True)),
            "version": str(body.get("version") or "")[:32],
            "directUrls": [str(u)[:300] for u in (body.get("directUrls") or [])][:12],
        }
        # Keep only http(s) direct URLs.
        info["directUrls"] = [u for u in info["directUrls"] if u.startswith("http://") or u.startswith("https://")]
        now = time.time()
        with self.state.cv:
            self.state.prune_locked()
            room = self.state.room(room_id, create=True)
            peer = room.peers.get(peer_id) or Peer(peer_id)
            peer.info = info
            peer.last_seen = now
            room.peers[peer_id] = peer
            peers = []
            for pid, p in room.peers.items():
                if pid == peer_id:
                    continue
                item = dict(p.info)
                item["lastSeen"] = int(p.last_seen)
                peers.append(item)
            self.state.cv.notify_all()
        self._send_json(200, {"peers": peers, "now": int(now)})

    def _handle_leave(self, room_id: str, peer_id: str):
        with self.state.cv:
            room = self.state.room(room_id)
            if room is not None:
                room.peers.pop(peer_id, None)
                existing = list(room.transfers.values())
                for tr in existing:
                    if tr.peer_id == peer_id:
                        tr.canceled = True
                self.state.prune_locked()
                self.state.cv.notify_all()
        self._send_json(200, {"ok": True})

    def _handle_put_library(self, room_id: str, peer_id: str):
        body = self._read_json()
        if not isinstance(body, dict) or not isinstance(body.get("items"), list):
            self._send_json(400, {"error": "invalid library"})
            return
        revision = str(body.get("revision") or "empty")[:64]
        items = body.get("items")
        if len(items) > 100000:
            self._send_json(413, {"error": "library too large"})
            return
        with self.state.cv:
            self.state.prune_locked()
            room = self.state.room(room_id)
            peer = room.peers.get(peer_id) if room else None
            if peer is None:
                self._send_json(404, {"error": "register before uploading a library"})
                return
            peer.library = {"revision": revision, "items": items}
            self.state.cv.notify_all()
        self._send_json(200, {"ok": True, "revision": revision, "count": len(items)})

    def _handle_get_library(self, room_id: str, peer_id: str):
        with self.state.cv:
            self.state.prune_locked()
            room = self.state.room(room_id)
            peer = room.peers.get(peer_id) if room else None
            lib = peer.library if peer else None
        if lib is None:
            self._send_json(404, {"error": "no library for that peer"})
            return
        self._send_json(200, lib)

    def _handle_requests(self, room_id: str, peer_id: str):
        wait = 0
        try:
            qs = parse_qs(urlparse(self.path).query)
            wait = max(0, min(30, int((qs.get("wait") or ["0"])[0])))
        except Exception:
            wait = 15
        deadline = time.time() + wait
        pending = None
        with self.state.cv:
            while True:
                room = self.state.room(room_id)
                peer = room.peers.get(peer_id) if room else None
                if peer is not None and peer.pending:
                    transfer_id = peer.pending.popleft()
                    tr = room.transfers.get(transfer_id)
                    if tr is not None and not tr.canceled:
                        pending = {"transferId": tr.id, "songId": tr.song_id, "peerId": peer_id, "room": room_id}
                        break
                remaining = deadline - time.time()
                if remaining <= 0 or peer is None:
                    break
                self.state.cv.wait(min(remaining, 1.0))
        if pending is None:
            self._send_empty(204)
        else:
            self._send_json(200, pending)

    # ------------------------------------------------------------ transfers
    def _handle_create_transfer(self, room_id: str, peer_id: str):
        body = self._read_json()
        song_id = str((body or {}).get("songId") or "").strip()
        if not song_id or len(song_id) > 128:
            self._send_json(400, {"error": "songId required"})
            return
        with self.state.cv:
            self.state.prune_locked()
            room = self.state.room(room_id)
            peer = room.peers.get(peer_id) if room else None
            if peer is None:
                self._send_json(404, {"error": "peer is not in that room"})
                return
            if len(peer.pending) >= MAX_PENDING_PER_PEER:
                self._send_json(429, {"error": "friend has too many pending requests"})
                return
            if len(room.transfers) >= MAX_TRANSFERS_PER_ROOM:
                self._send_json(429, {"error": "relay is busy, try again"})
                return
            transfer_id = uuid.uuid4().hex
            room.transfers[transfer_id] = Transfer(transfer_id, room_id, peer_id, song_id)
            peer.pending.append(transfer_id)
            self.state.cv.notify_all()
        self._send_json(200, {"transferId": transfer_id})

    def _handle_transfer_upload(self, transfer_id: str):
        state = self.state
        tr = None
        for room in state.rooms.values():
            if transfer_id in room.transfers:
                tr = room.transfers[transfer_id]
                break
        if tr is None:
            # Drain body so the client gets a clean error.
            try:
                length = int(self.headers.get("Content-Length") or 0)
                if 0 < length <= 1024 * 1024 * 1024:
                    self._read_body(min(length, 256 * 1024))
            except Exception:
                pass
            self._send_json(404, {"error": "unknown transfer"})
            return
        error_header = self.headers.get("X-ChartLink-Error")
        if error_header:
            self._read_body(int(self.headers.get("Content-Length") or 0) or 0)
            with state.cv:
                tr.upload_error = error_header[:64]
                tr.uploader_started = True
                tr.uploader_done = True
                tr.finished_at = time.time()
                state.cv.notify_all()
            self._send_json(200, {"ok": True})
            return
        try:
            length = int(self.headers.get("Content-Length") or -1)
        except ValueError:
            length = -1
        if length <= 0 or length > 2 * 1024 * 1024 * 1024:
            self.read_body_abort()
            self._send_json(411, {"error": "Content-Length required"})
            return
        headers = {}
        for name in ("X-ChartLink-File-Name", "X-ChartLink-Kind", "X-ChartLink-Sha256"):
            value = self.headers.get(name)
            if value:
                headers[name] = value[:512]
        with state.cv:
            now = time.time()
            if tr.canceled or (tr.downloader_attached is False and now - tr.created > 120):
                tr.canceled = True
                self.read_body_abort()
                self._send_json(410, {"error": "transfer expired"})
                return
            tr.uploader_headers = headers
            tr.content_length = length
            tr.uploader_started = True
            state.cv.notify_all()
            deadline = time.time() + TRANSFER_UPLOAD_WAIT_DOWNLOADER
            while not tr.downloader_attached and not tr.canceled and time.time() < deadline:
                state.cv.wait(min(0.5, max(0.01, deadline - time.time())))
            if not tr.downloader_attached or tr.canceled:
                tr.uploader_done = True
                tr.uploader_aborted = True
                tr.finished_at = time.time()
                state.cv.notify_all()
                self.read_body_abort()
                self._send_json(410, {"error": "downloader did not connect"})
                return

        # Stream the request body into the transfer queue while the downloader drains it.
        remaining = length
        self.connection.settimeout(60)
        try:
            while remaining > 0:
                chunk = self.rfile.read(min(UPLOAD_CHUNK, remaining))
                if not chunk:
                    raise IOError("upload ended early")
                remaining -= len(chunk)
                with state.cv:
                    while len(tr.chunks) >= QUEUE_HIGH_WATER and not tr.canceled and not tr.downloader_done:
                        state.cv.wait(0.5)
                    if tr.canceled or (tr.downloader_done and not tr.chunks):
                        tr.uploader_aborted = True
                        break
                    tr.chunks.append(chunk)
                    state.cv.notify_all()
            with state.cv:
                tr.uploader_done = True
                tr.finished_at = time.time()
                state.cv.notify_all()
            self._send_json(200, {"ok": True})
        except Exception as exc:
            with state.cv:
                tr.uploader_aborted = True
                tr.uploader_done = True
                tr.finished_at = time.time()
                state.cv.notify_all()
            try:
                self._send_json(500, {"error": "upload failed: %s" % exc})
            except Exception:
                pass

    def read_body_abort(self):
        # Close instead of trying to drain a huge rejected upload.
        self.close_connection = True

    def _handle_transfer_download(self, transfer_id: str):
        state = self.state
        tr = None
        for room in state.rooms.values():
            if transfer_id in room.transfers:
                tr = room.transfers[transfer_id]
                break
        if tr is None:
            self._send_json(404, {"error": "unknown transfer"})
            return
        with state.cv:
            tr.downloader_attached = True
            state.cv.notify_all()
            deadline = time.time() + TRANSFER_DOWNLOAD_TIMEOUT
            while not tr.uploader_started and not tr.canceled and time.time() < deadline:
                state.cv.wait(min(0.5, max(0.01, deadline - time.time())))
            if tr.upload_error:
                tr.downloader_done = True
                tr.finished_at = time.time()
                state.cv.notify_all()
                self._send_json(404, {"error": "friend could not share that song (%s)" % tr.upload_error})
                return
            if tr.canceled or not tr.uploader_started:
                tr.downloader_done = True
                tr.finished_at = time.time()
                state.cv.notify_all()
                self._send_json(410 if tr.canceled else 504, {"error": "transfer was canceled or timed out"})
                return
            headers = dict(tr.uploader_headers)
            length = tr.content_length

        try:
            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(length))
            self.send_header("Connection", "close")
            self.send_header("Cache-Control", "no-store")
            for name, value in headers.items():
                self.send_header(name, value)
            self.end_headers()
        except (BrokenPipeError, ConnectionResetError, OSError):
            with state.cv:
                tr.downloader_done = True
                tr.canceled = True
                state.cv.notify_all()
            return

        self.close_connection = True
        sent = 0
        try:
            while True:
                with state.cv:
                    while not tr.chunks and not tr.uploader_done and not tr.canceled:
                        state.cv.wait(0.5)
                    if not tr.chunks:
                        break
                    chunk = tr.chunks.popleft()
                    state.cv.notify_all()
                self.wfile.write(chunk)
                self.wfile.flush()
                sent += len(chunk)
        except (BrokenPipeError, ConnectionResetError, OSError):
            pass
        finally:
            with state.cv:
                tr.downloader_done = True
                tr.finished_at = tr.finished_at or time.time()
                if sent < length:
                    tr.canceled = True
                state.cv.notify_all()


class RelayServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True
    request_queue_size = 128

    def handle_error(self, request, client_address):
        # Downloaders routinely close the socket as soon as the last byte arrives; keep the console clean.
        import sys as _sys
        exc = _sys.exc_info()[1]
        if isinstance(exc, (ConnectionResetError, BrokenPipeError, ConnectionAbortedError, TimeoutError)):
            return
        super().handle_error(request, client_address)


def lan_ips() -> list[str]:
    ips = set()
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ip = info[4][0]
            if not ip.startswith("127."):
                ips.add(ip)
    except Exception:
        pass
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("8.8.8.8", 80))
        ips.add(s.getsockname()[0])
        s.close()
    except Exception:
        pass
    return sorted(ips)


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="ChartLink relay server for Clone Hero")
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--ttl", type=float, default=25.0, help="seconds before an idle peer is dropped")
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args(argv)

    state = State(ttl=args.ttl)
    handler = type("BoundHandler", (Handler,), {"state": state, "verbose": args.verbose})
    server = RelayServer((args.host, args.port), handler)
    actual_port = server.server_address[1]

    def cleaner():
        while True:
            time.sleep(5)
            try:
                with state.cv:
                    state.prune_locked()
            except Exception:
                pass

    threading.Thread(target=cleaner, daemon=True).start()
    print("ChartLink Relay %s listening on %s:%d" % (VERSION, args.host, actual_port), flush=True)
    for ip in lan_ips():
        print("  Relay URL: http://%s:%d" % (ip, actual_port), flush=True)
    print("  Health:    http://127.0.0.1:%d/health" % actual_port, flush=True)
    try:
        server.serve_forever(poll_interval=0.25)
    except KeyboardInterrupt:
        print("\nStopping relay...", flush=True)
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
