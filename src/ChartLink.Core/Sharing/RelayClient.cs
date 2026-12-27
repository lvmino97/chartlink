using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    /// <summary>HTTP client for the optional ChartLink relay (presence + catalog + NAT-friendly transfer fallback).</summary>
    public sealed class RelayClient : IDisposable
    {
        public const string DefaultRelayUrl = "http://127.0.0.1:8765";
        public const string FileNameHeader = "X-ChartLink-File-Name";
        public const string KindHeader = "X-ChartLink-Kind";
        public const string Sha256Header = "X-ChartLink-Sha256";
        public const string ErrorHeader = "X-ChartLink-Error";

        private readonly HttpClient _http;
        private readonly string _baseUrl;

        public string BaseUrl => _baseUrl;

        public RelayClient(string baseUrl)
        {
            _baseUrl = (baseUrl ?? DefaultRelayUrl).Trim().TrimEnd('/');
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true,
            };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ChartLink/1.0");
        }

        public static bool TryNormalizeUrl(string url, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(url)) return false;
            string u = url.Trim();
            if (!u.Contains("://")) u = "http://" + u;
            if (!Uri.TryCreate(u, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            normalized = u.TrimEnd('/');
            return true;
        }

        private string Url(string path) => _baseUrl + path;

        public async Task<RelayHealth> HealthAsync(CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var resp = await _http.GetAsync(Url("/health"), cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException("Relay health check failed (HTTP " + (int)resp.StatusCode + ").");
            return JsonUtil.FromJson<RelayHealth>(body);
        }

        public async Task<RelayPeersResponse> RegisterAsync(string room, PeerRegistration me, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Post, Url("/v1/rooms/" + Esc(room) + "/peers"));
            req.Content = new StringContent(JsonUtil.ToJson(me), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay registration failed"));
            return JsonUtil.FromJson<RelayPeersResponse>(body) ?? new RelayPeersResponse();
        }

        public async Task LeaveAsync(string room, string peerId, CancellationToken ct = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                using var req = new HttpRequestMessage(HttpMethod.Delete, Url("/v1/rooms/" + Esc(room) + "/peers/" + Esc(peerId)));
                using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            }
            catch { }
        }

        public async Task UploadLibraryAsync(string room, string peerId, LibraryUpload library, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var req = new HttpRequestMessage(HttpMethod.Put, Url("/v1/rooms/" + Esc(room) + "/peers/" + Esc(peerId) + "/library"));
            req.Content = new StringContent(JsonUtil.ToJson(library), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay catalog upload failed"));
        }

        public async Task<LibraryUpload> GetLibraryAsync(string room, string peerId, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await _http.GetAsync(Url("/v1/rooms/" + Esc(room) + "/peers/" + Esc(peerId) + "/library"), HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay catalog download failed"));
            return JsonUtil.FromJson<LibraryUpload>(body);
        }

        public async Task<string> CreateTransferAsync(string room, string peerId, string songId, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Post, Url("/v1/rooms/" + Esc(room) + "/peers/" + Esc(peerId) + "/transfers"));
            req.Content = new StringContent(JsonSerializer.Serialize(new { songId }), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay transfer request failed"));
            var r = JsonUtil.FromJson<CreateTransferResponse>(body);
            if (r == null || string.IsNullOrEmpty(r.TransferId)) throw new RelayException("Relay returned no transfer id.");
            return r.TransferId;
        }

        /// <summary>Long-polls for a pending download request from another peer. Returns null when the wait expires empty.</summary>
        public async Task<PendingTransfer> GetPendingTransferAsync(string room, string peerId, int waitSeconds, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(waitSeconds + 8));
            using var resp = await _http.GetAsync(Url("/v1/rooms/" + Esc(room) + "/peers/" + Esc(peerId) + "/requests?wait=" + waitSeconds), cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NoContent) return null;
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay request poll failed"));
            if (string.IsNullOrWhiteSpace(body)) return null;
            var r = JsonUtil.FromJson<PendingTransfer>(body);
            return string.IsNullOrEmpty(r?.TransferId) ? null : r;
        }

        public async Task<HttpResponseMessage> OpenRelayDownloadAsync(string transferId, CancellationToken ct = default)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, Url("/v1/transfers/" + Esc(transferId) + "/download"));
            // The relay holds the response until the sharer starts uploading (up to ~90 seconds), so the caller owns the timeout.
            var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return resp;
        }

        public async Task UploadTransferAsync(string transferId, string fileName, string kind, string sha256, long size, Func<Stream> openStream, Action<long, long> progress, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromHours(1));
            using var req = new HttpRequestMessage(HttpMethod.Put, Url("/v1/transfers/" + Esc(transferId) + "/upload"));
            req.Headers.TryAddWithoutValidation(FileNameHeader, Uri.EscapeDataString(fileName ?? "song.sng"));
            req.Headers.TryAddWithoutValidation(KindHeader, kind ?? "sng");
            if (!string.IsNullOrEmpty(sha256)) req.Headers.TryAddWithoutValidation(Sha256Header, sha256);
            using var file = openStream();
            using var progressStream = new ProgressReadStream(file, size, progress);
            req.Content = new StreamContent(progressStream, 131072);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            req.Content.Headers.ContentLength = size;
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new RelayException(ErrorFrom(resp, body, "Relay upload failed"));
        }

        public async Task UploadTransferErrorAsync(string transferId, string error, CancellationToken ct = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Put, Url("/v1/transfers/" + Esc(transferId) + "/upload"));
            req.Headers.TryAddWithoutValidation(ErrorHeader, error ?? "error");
            req.Content = new ByteArrayContent(Array.Empty<byte>());
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        }

        private static string Esc(string s) => Uri.EscapeDataString(s ?? "");

        private static string ErrorFrom(HttpResponseMessage resp, string body, string prefix)
        {
            string msg = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString();
            }
            catch { }
            if (string.IsNullOrWhiteSpace(msg)) msg = body;
            if (!string.IsNullOrWhiteSpace(msg) && msg.Length > 200) msg = msg.Substring(0, 200);
            return prefix + " (HTTP " + (int)resp.StatusCode + ")" + (string.IsNullOrWhiteSpace(msg) ? "." : ": " + msg);
        }

        public void Dispose() => _http.Dispose();
    }

    public sealed class RelayException : Exception
    {
        public RelayException(string message) : base(message) { }
    }

    /// <summary>Read-only stream wrapper that reports upload progress.</summary>
    internal sealed class ProgressReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _total;
        private readonly Action<long, long> _progress;
        private long _read;

        public ProgressReadStream(Stream inner, long total, Action<long, long> progress)
        {
            _inner = inner; _total = total; _progress = progress;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _total;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int r = _inner.Read(buffer, offset, count);
            if (r > 0) { _read += r; _progress?.Invoke(_read, _total); }
            return r;
        }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int r = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            if (r > 0) { _read += r; _progress?.Invoke(_read, _total); }
            return r;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
