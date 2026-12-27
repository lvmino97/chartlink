# ChartLink Relay

Zero-dependency Python 3.10+ server that lets ChartLink users in the same room find each other and tunnel downloads when a direct connection is not possible.

## Run

```powershell
python relay.py --host 0.0.0.0 --port 8765
```

Give every player the printed URL (for example `http://192.168.1.10:8765`) as **Relay URL** in ChartLink Settings, and the same **Room code**.

Useful options:

- `--port 8765` — listen port (TCP).
- `--host 0.0.0.0` — listen on all interfaces; use `127.0.0.1` for local-only tests.
- `--ttl 25` — seconds before an idle peer is dropped.
- `--verbose` — print request logs to stderr.

Check it with `curl http://127.0.0.1:8765/health`.

## What it stores

In memory only, per room:

- peer presence: id, display name, announced song count, catalog revision, direct URLs, last-seen time;
- each peer's catalog (song metadata, no files) until they leave or time out;
- short-lived transfer records while a requested file is being tunneled.

Files are never stored on disk or cached. A transfer only happens when a downloader in the room requests a specific song and the sharer's mod responds with that file.

## Security

There is **no account system, authorization or TLS** in this relay. Anyone who knows a room code can see the peers in that room and request songs from them. Run it on a trusted LAN or private overlay network, or publish it only behind an HTTPS reverse proxy with access control.

## Firewall

Only the relay port (TCP 8765 by default) needs to be reachable by all players. Direct transfers between players use TCP 14244–14253 (optional), and LAN discovery uses UDP 14245 (optional).
