using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    /// <summary>
    /// Small self-contained HTTP server (raw TcpListener, no URL ACL / admin rights needed)
    /// that serves this peer's catalog and song files directly to friends on reachable networks.
    /// </summary>
    public sealed class DirectServer : IDisposable
    {
        public const int DefaultPort = 14244;
        private const int MaxHeaderBytes = 32768;

        private readonly Func<PingResponse> _ping;
        private readonly Func<SongLibrary> _library;
        private readonly Action<SongItem, long> _onServeStart;
        private readonly Action<SongItem, long, long> _onServeProgress;
        private readonly Action<SongItem, Exception> _onServeDone;

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptLoop;
        private readonly SemaphoreSlim _connections = new SemaphoreSlim(8);
        private readonly ConcurrentDictionary<string, (long mtime, long size, string hash)> _hashCache = new ConcurrentDictionary<string, (long, long, string)>();
        private readonly object _libJsonSync = new object();
        private string _libJsonRevision;
        private byte[] _libJsonBytes;

        public int Port { get; private set; }
        public bool Running => _listener != null;
        public string LastError { get; private set; }

        public DirectServer(Func<PingResponse> ping, Func<SongLibrary> library,
            Action<SongItem, long> onServeStart = null,
            Action<SongItem, long, long> onServeProgress = null,
            Action<SongItem, Exception> onServeDone = null)
        {
            _ping = ping;
            _library = library;
            _onServeStart = onServeStart;
            _onServeProgress = onServeProgress;
            _onServeDone = onServeDone;
        }

        public bool Start(int preferredPort = DefaultPort)
        {
            if (_listener != null) return true;
            LastError = null;
            for (int p = Math.Max(1024, preferredPort); p < preferredPort + 10 && p <= 65535; p++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Any, p);
                    l.Start(100);
                    _listener = l;
                    Port = p;
                    _cts = new CancellationTokenSource();
                    _acceptLoop = Task.Run(() => AcceptLoopAsync(l, _cts.Token));
                    return true;
                }
                catch (SocketException ex)
                {
                    LastError = ex.Message;
                }
            }
            return false;
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { break; }
                _ = Task.Run(() => HandleClientAsync(client, ct));
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
        {
            if (!await _connections.WaitAsync(0).ConfigureAwait(false)) { client.Dispose(); return; }
            try
            {
                client.NoDelay = true;
                using var _ = client;
                using var stream = client.GetStream();
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                headerCts.CancelAfter(TimeSpan.FromSeconds(15));
                var req = await ReadRequestAsync(stream, headerCts.Token).ConfigureAwait(false);
                if (req == null) return;
                await RouteAsync(stream, req, serverCt).ConfigureAwait(false);
            }
            catch
            {
                // Connection errors are normal when a peer goes away.
            }
            finally
            {
                _connections.Release();
            }
        }

        private sealed class Request
        {
            public string Method;
            public string Path;
            public bool Head => string.Equals(Method, "HEAD", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<Request> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
        {
            var buf = new byte[4096];
            using var ms = new MemoryStream();
            while (ms.Length < MaxHeaderBytes)
            {
                int r;
                try { r = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false); }
                catch { return null; }
                if (r <= 0) return null;
                ms.Write(buf, 0, r);
                if (EndsWithHeaderTerminator(ms))
                {
                    string text = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    int lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
                    if (lineEnd <= 0) return null;
                    var parts = text.Substring(0, lineEnd).Split(' ');
                    if (parts.Length < 2) return null;
                    string path = parts[1];
                    int q = path.IndexOf('?');
                    if (q >= 0) path = path.Substring(0, q);
                    return new Request { Method = parts[0], Path = path };
                }
            }
            return null;
        }

        private static bool EndsWithHeaderTerminator(MemoryStream ms)
        {
            int len = (int)ms.Length;
            if (len < 4) return false;
            var b = ms.GetBuffer();
            return b[len - 4] == 13 && b[len - 3] == 10 && b[len - 2] == 13 && b[len - 1] == 10;
        }

        private async Task RouteAsync(NetworkStream stream, Request req, CancellationToken ct)
        {
            if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) && !req.Head)
            {
                await WriteJsonAsync(stream, 405, new { error = "method not allowed" }).ConfigureAwait(false);
                return;
            }
            const string prefix = "/chartlink/v1/";
            if (req.Path == "/health")
            {
                await WriteJsonAsync(stream, 200, new { ok = true, service = "chartlink" }).ConfigureAwait(false);
                return;
            }
            if (req.Path == prefix + "ping")
            {
                var p = _ping?.Invoke() ?? new PingResponse();
                await WriteJsonAsync(stream, 200, p).ConfigureAwait(false);
                return;
            }
            if (req.Path == prefix + "library")
            {
                var lib = _library?.Invoke();
                byte[] json;
                lock (_libJsonSync)
                {
                    string rev = lib?.Revision ?? "empty";
                    if (_libJsonBytes == null || _libJsonRevision != rev)
                    {
                        var upload = new LibraryUpload { Revision = rev, Items = lib?.Snapshot().ToList() ?? new List<SongItem>() };
                        _libJsonBytes = Encoding.UTF8.GetBytes(JsonUtil.ToJson(upload));
                        _libJsonRevision = rev;
                    }
                    json = _libJsonBytes;
                }
                await WriteBytesAsync(stream, 200, "application/json; charset=utf-8", json, req.Head, ct, null).ConfigureAwait(false);
                return;
            }
            string songsPrefix = prefix + "songs/";
            if (req.Path.StartsWith(songsPrefix, StringComparison.Ordinal))
            {
                string rest = req.Path.Substring(songsPrefix.Length);
                int slash = rest.LastIndexOf('/');
                if (slash <= 0 || rest.Substring(slash) != "/download")
                {
                    await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                    return;
                }
                string id = Uri.UnescapeDataString(rest.Substring(0, slash));
                var lib = _library?.Invoke();
                var item = lib?.FindById(id);
                if (item == null)
                {
                    await WriteJsonAsync(stream, 404, new { error = "song not in library" }).ConfigureAwait(false);
                    return;
                }
                await ServeSongAsync(stream, req, item, ct).ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
        }

        private async Task ServeSongAsync(NetworkStream stream, Request req, SongItem item, CancellationToken ct)
        {
            string tempZip = null;
            Exception error = null;
            try
            {
                string path;
                string kind = item.Kind ?? "sng";
                long size;
                string hash;
                if (kind == "sng")
                {
                    path = item.LocalPath;
                    if (!File.Exists(path)) throw new FileNotFoundException("song file missing");
                    var fi = new FileInfo(path);
                    size = fi.Length;
                    hash = GetHashCached(item.Id, path, fi.Length, fi.LastWriteTimeUtc.Ticks);
                }
                else
                {
                    tempZip = Path.Combine(Path.GetTempPath(), "chartlink-zip-" + Guid.NewGuid().ToString("N") + ".zip");
                    ArchiveUtil.CreateZipFromFolder(item.LocalPath, tempZip);
                    var fi = new FileInfo(tempZip);
                    size = fi.Length;
                    hash = GetHashCached(item.Id + ":zip:" + fi.Length + ":" + fi.LastWriteTimeUtc.Ticks, tempZip, fi.Length, fi.LastWriteTimeUtc.Ticks);
                    path = tempZip;
                    kind = "zip";
                }

                var headers = new StringBuilder();
                headers.Append("HTTP/1.1 200 OK\r\n");
                headers.Append("Content-Type: application/octet-stream\r\n");
                headers.Append("Content-Length: ").Append(size).Append("\r\n");
                headers.Append("Connection: close\r\n");
                headers.Append("X-ChartLink-Sha256: ").Append(hash).Append("\r\n");
                headers.Append("X-ChartLink-Kind: ").Append(kind).Append("\r\n");
                headers.Append("X-ChartLink-File-Name: ").Append(Uri.EscapeDataString(item.FileName ?? "song.sng")).Append("\r\n");
                headers.Append("\r\n");
                var hb = Encoding.ASCII.GetBytes(headers.ToString());
                await stream.WriteAsync(hb, 0, hb.Length, ct).ConfigureAwait(false);

                _onServeStart?.Invoke(item, size);
                if (!req.Head)
                {
                    long done = 0;
                    var buf = new byte[131072];
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
                    int r;
                    while ((r = await fs.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await stream.WriteAsync(buf, 0, r, ct).ConfigureAwait(false);
                        done += r;
                        _onServeProgress?.Invoke(item, done, size);
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                if (tempZip != null) ArchiveUtil.TryDelete(tempZip);
                try { _onServeDone?.Invoke(item, error); } catch { }
            }
        }

        private string GetHashCached(string key, string path, long size, long mtime)
        {
            if (_hashCache.TryGetValue(key, out var c) && c.size == size && c.mtime == mtime) return c.hash;
            string h = SongIdentity.Sha256File(path);
            _hashCache[key] = (mtime, size, h);
            // Bound the cache.
            if (_hashCache.Count > 256) _hashCache.Clear();
            return h;
        }

        private static async Task WriteJsonAsync(NetworkStream stream, int status, object value)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonUtil.ToJson(value));
            await WriteBytesAsync(stream, status, "application/json; charset=utf-8", bytes, false, CancellationToken.None, null).ConfigureAwait(false);
        }

        private static async Task WriteBytesAsync(NetworkStream stream, int status, string contentType, byte[] body, bool head, CancellationToken ct, string extraHeaders)
        {
            string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : status == 405 ? "Method Not Allowed" : "Error";
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
            sb.Append("\r\n");
            var hb = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(hb, 0, hb.Length, ct).ConfigureAwait(false);
            if (!head && body.Length > 0) await stream.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
        }

        public List<string> GetDirectUrls()
        {
            var urls = new List<string>();
            int port = Port == 0 ? DefaultPort : Port;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.") || ip.StartsWith("127.")) continue;
                        urls.Add("http://" + ip + ":" + port);
                    }
                }
            }
            catch { }
            urls.Add("http://127.0.0.1:" + port);
            return urls.Distinct().ToList();
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }
    }
}
