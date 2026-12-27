using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    public sealed class PeerOptions
    {
        public string RelayUrl { get; set; } = "";
        public string Room { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string PeerId { get; set; } = "";
        public string Version { get; set; } = "1.0.0";
        public int DirectPort { get; set; } = DirectServer.DefaultPort;
        public bool EnableSharing { get; set; } = true;
        public bool EnableRelay { get; set; } = true;
        public bool EnableRelayFallback { get; set; } = true;
        public bool EnableLanDiscovery { get; set; } = true;
        public bool EnableDirectTransfers { get; set; } = true;
        public List<string> ManualPeers { get; set; } = new List<string>();

        public PeerOptions Clone() => new PeerOptions
        {
            RelayUrl = RelayUrl, Room = Room, DisplayName = DisplayName, PeerId = PeerId, Version = Version,
            DirectPort = DirectPort, EnableSharing = EnableSharing, EnableRelay = EnableRelay,
            EnableRelayFallback = EnableRelayFallback, EnableLanDiscovery = EnableLanDiscovery,
            EnableDirectTransfers = EnableDirectTransfers,
            ManualPeers = ManualPeers == null ? new List<string>() : new List<string>(ManualPeers),
        };
    }

    public sealed class PeerLibrary
    {
        private readonly object _sync = new object();
        private string _missingRevision;
        private List<SongItem> _missing;

        public string Revision { get; }
        public List<SongItem> Items { get; }
        public DateTime FetchedUtc { get; }

        public PeerLibrary(string revision, List<SongItem> items)
        {
            Revision = revision ?? "empty";
            Items = items ?? new List<SongItem>();
            FetchedUtc = DateTime.UtcNow;
        }

        public List<SongItem> GetMissing(SongLibrary mine)
        {
            string rev = mine?.Revision ?? "empty";
            lock (_sync)
            {
                if (_missing != null && _missingRevision == rev) return _missing;
                var list = new List<SongItem>();
                foreach (var item in Items)
                {
                    if (!string.IsNullOrEmpty(item.Id) && (mine == null || !mine.ContainsId(item.Id))) list.Add(item);
                }
                list.Sort((a, b) =>
                {
                    int c = string.Compare(a.Artist, b.Artist, StringComparison.OrdinalIgnoreCase);
                    return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                });
                _missing = list;
                _missingRevision = rev;
                return list;
            }
        }

        public List<SongItem> Filter(string query, bool missingOnly, SongLibrary mine)
        {
            IEnumerable<SongItem> src = missingOnly && mine != null ? GetMissing(mine) : Items;
            if (string.IsNullOrWhiteSpace(query)) return missingOnly && mine != null ? (List<SongItem>)src : src.ToList();
            var tokens = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<SongItem>();
            foreach (var it in src)
            {
                string hay = (it.Title + " " + it.Artist + " " + it.Charter + " " + it.Album).ToLowerInvariant();
                bool ok = true;
                foreach (var t in tokens) { if (!hay.Contains(t.ToLowerInvariant())) { ok = false; break; } }
                if (ok) result.Add(it);
            }
            return result;
        }
    }

    public sealed class PeerView
    {
        public PeerInfo Info { get; set; } = new PeerInfo();
        public bool ViaRelay { get; set; }
        public DateTime LastRelaySeenUtc { get; set; }
        public DateTime LastLanSeenUtc { get; set; }
        public bool Manual { get; set; }
        public string ManualUrl { get; set; }
        public PeerLibrary Library { get; set; }
        public string LibraryError { get; set; }
        public string FetchingRevision { get; set; }
        public DateTime LastManualSeenUtc { get; set; }

        public bool IsOnline(DateTime utcNow)
        {
            if (Manual) return (utcNow - LastManualSeenUtc).TotalSeconds < 40;
            return (ViaRelay && (utcNow - LastRelaySeenUtc).TotalSeconds < 26)
                   || (LastLanSeenUtc != default && (utcNow - LastLanSeenUtc).TotalSeconds < 20);
        }

        public string SourceLabel(DateTime utcNow)
        {
            if (Manual) return IsOnline(utcNow) ? "direct" : "direct · offline";
            bool relay = ViaRelay && (utcNow - LastRelaySeenUtc).TotalSeconds < 26;
            bool lan = LastLanSeenUtc != default && (utcNow - LastLanSeenUtc).TotalSeconds < 20;
            if (relay && lan) return "room + LAN";
            if (relay) return "room";
            if (lan) return "LAN";
            return "offline";
        }

        public List<string> CurrentDirectUrls(DateTime utcNow)
        {
            if (Manual) return string.IsNullOrEmpty(ManualUrl) ? new List<string>() : new List<string> { ManualUrl };
            bool lan = LastLanSeenUtc != default && (utcNow - LastLanSeenUtc).TotalSeconds < 20;
            if (lan || (Info.DirectUrls != null && Info.DirectUrls.Count > 0)) return Info.DirectUrls ?? new List<string>();
            return new List<string>();
        }
    }

    public sealed class DownloadedSong
    {
        public string LocalPath { get; set; }
        public string Kind { get; set; }
    }

    /// <summary>
    /// Friend-sharing coordinator. Discovers peers in the same room via a relay and/or LAN broadcast,
    /// serves this library directly, and downloads friends' songs directly or through the relay fallback.
    /// </summary>
    public sealed class PeerService : IDisposable
    {
        public const int DiscoveryPort = 14245;
        private const int RelayHeartbeatSeconds = 8;

        private readonly SongLibrary _library;
        private readonly object _sync = new object();
        private readonly ConcurrentDictionary<string, PeerView> _peers = new ConcurrentDictionary<string, PeerView>(StringComparer.Ordinal);
        private readonly HttpClient _directHttp;
        private readonly ConcurrentDictionary<string, (long mtime, string hash)> _uploadHashCache = new ConcurrentDictionary<string, (long, string)>();

        private PeerOptions _options = new PeerOptions();
        private CancellationTokenSource _lifeCts = new CancellationTokenSource();
        private CancellationTokenSource _genCts;
        private Task _mainTask, _pollTask, _lanTask;
        private RelayClient _relay;
        private DirectServer _server;
        private UdpClient _udp;
        private string _relayStatus = "Not connected";
        private bool _relayOnline;
        private string _roomActive = "";
        private string _lastError = "";
        private int _generation;
        private string _uploadedLibraryRevision;
        private volatile bool _forceSync;

        /// <summary>Ask the main loop to register/upload again as soon as possible (e.g. after the local library was reindexed).</summary>
        public void TriggerSync() => _forceSync = true;

        public event Action<SongItem, long> UploadStarted;
        public event Action<SongItem, long, long> UploadProgress;
        public event Action<SongItem, Exception> UploadFinished;

        public SongLibrary Library => _library;
        public string RelayStatus { get { lock (_sync) return _relayStatus; } }
        public bool RelayOnline { get { lock (_sync) return _relayOnline; } }
        public string RoomActive { get { lock (_sync) return _roomActive; } }
        public string LastError { get { lock (_sync) return _lastError; } }
        public int DirectPort => _server?.Port ?? 0;
        public bool DirectServerRunning => _server?.Running == true;
        public PeerOptions Options { get { lock (_sync) return _options.Clone(); } }

        public PeerService(SongLibrary library)
        {
            _library = library;
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, AllowAutoRedirect = true };
            _directHttp = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _directHttp.DefaultRequestHeaders.UserAgent.ParseAdd("ChartLink/1.0");
        }

        public List<PeerView> GetPeers()
        {
            var now = DateTime.UtcNow;
            return _peers.Values
                .OrderByDescending(p => p.IsOnline(now))
                .ThenBy(p => p.Info.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public PeerView GetPeer(string peerId)
        {
            return peerId != null && _peers.TryGetValue(peerId, out var p) ? p : null;
        }

        /// <summary>Clears a previous catalog error and asks for the friend's library again.</summary>
        public void RetryLibraryFetch(string peerId)
        {
            if (peerId == null || !_peers.TryGetValue(peerId, out var pv)) return;
            lock (pv) { pv.FetchingRevision = null; pv.LibraryError = null; }
            EnsureLibraryFetch(pv, _lifeCts.Token);
        }

        public int OnlinePeerCount()
        {
            var now = DateTime.UtcNow;
            return _peers.Values.Count(p => p.IsOnline(now));
        }

        /// <summary>Restarts sharing with new options (room, relay URL, port, display name...). Non-blocking.</summary>
        public void ApplyOptions(PeerOptions options)
        {
            options = options?.Clone() ?? new PeerOptions();
            lock (_sync)
            {
                _options = options;
                _generation++;
                var oldGen = _genCts;
                _genCts = null;
                try { oldGen?.Cancel(); } catch { }
                _relay?.Dispose();
                _relay = null;
                _server?.Dispose();
                _server = null;
                try { _udp?.Dispose(); } catch { }
                _udp = null;
                _relayOnline = false;
                _relayStatus = "Connecting...";
                _roomActive = "";
                _lastError = "";
                _uploadedLibraryRevision = null;
                _peers.Clear();
            }
            // If sharing is disabled, keep the manual-peer list available by restarting anyway with just direct/manual support.
            StartGeneration(options);
        }

        private void StartGeneration(PeerOptions options)
        {
            var gen = new CancellationTokenSource();
            lock (_sync)
            {
                _genCts?.Dispose();
                _genCts = gen;
            }
            var token = gen.Token;
            if (options.EnableSharing)
            {
                var server = new DirectServer(BuildPing, () => _library,
                    (item, size) => { try { UploadStarted?.Invoke(item, size); } catch { } },
                    (item, done, total) => { try { UploadProgress?.Invoke(item, done, total); } catch { } },
                    (item, ex) => { try { UploadFinished?.Invoke(item, ex); } catch { } });
                if (server.Start(options.DirectPort))
                {
                    lock (_sync) _server = server;
                }
                else
                {
                    server.Dispose();
                    lock (_sync) SetStatusLocked("Direct sharing unavailable: " + server.LastError, false);
                }
                if (options.EnableLanDiscovery && !string.IsNullOrWhiteSpace(FormatUtil.SafeRoom(options.Room)))
                {
                    _lanTask = Task.Run(() => LanLoopAsync(options, token));
                }
            }
            _mainTask = Task.Run(() => MainLoopAsync(options, token));
        }

        private PingResponse BuildPing()
        {
            var o = Options;
            return new PingResponse
            {
                Ok = true, Service = "chartlink", Version = o.Version, PeerId = o.PeerId, Name = o.DisplayName,
                LibraryRevision = _library.Revision, Count = _library.Count,
            };
        }

        private void SetStatusLocked(string status, bool online)
        {
            _relayStatus = status ?? "";
            _relayOnline = online;
        }

        private async Task MainLoopAsync(PeerOptions options, CancellationToken ct)
        {
            string room = FormatUtil.SafeRoom(options.Room);
            string relayError = "";
            string normalizedRelay = null;
            bool hasRelayUrl = options.EnableRelay && RelayClient.TryNormalizeUrl(options.RelayUrl, out normalizedRelay);
            if (hasRelayUrl)
            {
                var relay = new RelayClient(normalizedRelay);
                lock (_sync) _relay = relay;
            }
            if (!options.EnableSharing)
            {
                lock (_sync) { _relayStatus = "Friend sharing is disabled"; _relayOnline = false; _roomActive = ""; }
            }
            else if (string.IsNullOrWhiteSpace(room))
            {
                lock (_sync) { _relayStatus = "Enter a room code to meet friends"; _relayOnline = false; _roomActive = ""; }
            }
            else if (!hasRelayUrl)
            {
                lock (_sync) { _relayStatus = "No relay URL — LAN + direct friends only"; _relayOnline = false; _roomActive = room; }
            }
            else
            {
                lock (_sync) _roomActive = room;
                _pollTask = Task.Run(() => RequestPollLoopAsync(room, options, ct));
            }

            DateTime nextRegister = DateTime.MinValue;
            DateTime nextManual = DateTime.MinValue;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    bool canUseRelay = options.EnableSharing && !string.IsNullOrWhiteSpace(room) && hasRelayUrl && actRelay() != null;
                    if (canUseRelay && (DateTime.UtcNow >= nextRegister || _forceSync))
                    {
                        _forceSync = false;
                        nextRegister = DateTime.UtcNow.AddSeconds(RelayHeartbeatSeconds);
                        try
                        {
                            await RegisterOnceAsync(room, options, actRelay(), ct).ConfigureAwait(false);
                            relayError = "";
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                        catch (Exception ex)
                        {
                            relayError = FriendlyError(ex);
                            lock (_sync) SetStatusLocked("Relay unreachable: " + relayError, false);
                            nextRegister = DateTime.UtcNow.AddSeconds(4);
                        }
                    }

                    if (DateTime.UtcNow >= nextManual)
                    {
                        nextManual = DateTime.UtcNow.AddSeconds(10);
                        _ = Task.Run(() => RefreshManualPeersAsync(options, ct));
                    }

                    PrunePeers();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    lock (_sync) _lastError = ex.Message;
                }
                try { await Task.Delay(500, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }

        private RelayClient actRelay()
        {
            lock (_sync) return _relay;
        }

        private async Task RegisterOnceAsync(string room, PeerOptions options, RelayClient relay, CancellationToken ct)
        {
            var urls = options.EnableDirectTransfers && _server != null ? _server.GetDirectUrls() : new List<string>();
            var reg = new PeerRegistration
            {
                PeerId = options.PeerId, Name = options.DisplayName, Port = _server?.Port ?? 0, DirectUrls = urls,
                LibraryRevision = _library.Revision, Count = _library.Count, Relay = true, Version = options.Version,
            };
            var resp = await relay.RegisterAsync(room, reg, ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in resp.Peers ?? new List<PeerInfo>())
            {
                if (p == null || string.IsNullOrEmpty(p.PeerId) || p.PeerId == options.PeerId) continue;
                seen.Add(p.PeerId);
                var pv = _peers.GetOrAdd(p.PeerId, _ => new PeerView());
                lock (pv)
                {
                    pv.Info = p;
                    pv.ViaRelay = true;
                    pv.LastRelaySeenUtc = now;
                    pv.Manual = false;
                    pv.ManualUrl = null;
                }
                EnsureLibraryFetch(pv, ct);
            }
            foreach (var kv in _peers)
            {
                if (kv.Value.Manual) continue;
                if (!seen.Contains(kv.Key))
                {
                    lock (kv.Value) { kv.Value.ViaRelay = false; kv.Value.LastRelaySeenUtc = default; }
                }
            }
            // Publish our own catalog once per library revision.
            string rev = _library.Revision;
            if (_uploadedLibraryRevision != rev)
            {
                var upload = new LibraryUpload { Revision = rev, Items = _library.Snapshot().ToList() };
                await relay.UploadLibraryAsync(room, options.PeerId, upload, ct).ConfigureAwait(false);
                _uploadedLibraryRevision = rev;
            }
            lock (_sync) SetStatusLocked("Connected · room \"" + room + "\"", true);
        }

        private void PrunePeers()
        {
            var now = DateTime.UtcNow;
            foreach (var kv in _peers)
            {
                var pv = kv.Value;
                // Drop peers that vanished from both relay and LAN for a while.
                if (!pv.Manual)
                {
                    bool relayStale = !pv.ViaRelay || (now - pv.LastRelaySeenUtc).TotalSeconds > 35;
                    bool lanStale = pv.LastLanSeenUtc == default || (now - pv.LastLanSeenUtc).TotalSeconds > 35;
                    if (relayStale && lanStale) _peers.TryRemove(kv.Key, out _);
                }
            }
        }

        private void EnsureLibraryFetch(PeerView pv, CancellationToken ct)
        {
            string wantRev;
            lock (pv)
            {
                wantRev = pv.Info?.LibraryRevision ?? "empty";
                if (pv.Library != null && pv.Library.Revision == wantRev) return;
                if (pv.FetchingRevision == wantRev) return;
                pv.FetchingRevision = wantRev;
                pv.LibraryError = null;
            }
            _ = Task.Run(() => FetchLibraryAsync(pv, wantRev, ct));
        }

        private async Task FetchLibraryAsync(PeerView pv, string wantRev, CancellationToken ct)
        {
            try
            {
                string peerId;
                bool viaRelay, manual;
                string manualUrl;
                List<string> directUrls;
                PeerOptions opt;
                lock (pv)
                {
                    peerId = pv.Info.PeerId;
                    viaRelay = pv.ViaRelay && (DateTime.UtcNow - pv.LastRelaySeenUtc).TotalSeconds < 30;
                    manual = pv.Manual;
                    manualUrl = pv.ManualUrl;
                    directUrls = pv.Info.DirectUrls?.ToList() ?? new List<string>();
                    if (manual && !string.IsNullOrEmpty(manualUrl)) directUrls = new List<string> { manualUrl };
                }
                opt = Options;
                string room = FormatUtil.SafeRoom(opt.Room);
                LibraryUpload upload = null;
                Exception last = null;
                // For manual/direct peers, try direct first. Otherwise try relay (catalog is cheap) then direct.
                if (viaRelay && !manual && actRelay() != null && !string.IsNullOrWhiteSpace(room))
                {
                    try
                    {
                        upload = await actRelay().GetLibraryAsync(room, peerId, ct).ConfigureAwait(false);
                        if (upload != null && upload.Revision != wantRev) upload = null; // relay catalog still uploading
                    }
                    catch (Exception ex) { last = ex; }
                }
                if (upload == null)
                {
                    foreach (var url in directUrls)
                    {
                        try
                        {
                            upload = await GetDirectLibraryAsync(url, ct).ConfigureAwait(false);
                            if (upload != null && upload.Revision == wantRev) break;
                            upload = null;
                        }
                        catch (Exception ex) { last = ex; }
                    }
                }
                if (upload == null)
                {
                    string msg = last != null ? FriendlyError(last) : (viaRelay && !manual ? "Catalog not uploaded yet." : "Peer is not reachable directly.");
                    lock (pv) { pv.LibraryError = msg; pv.FetchingRevision = null; }
                    return;
                }
                var lib = new PeerLibrary(upload.Revision, upload.Items ?? new List<SongItem>());
                lock (pv)
                {
                    pv.Library = lib;
                    pv.LibraryError = null;
                    pv.FetchingRevision = null;
                }
            }
            catch (OperationCanceledException)
            {
                lock (pv) { pv.FetchingRevision = null; }
            }
            catch (Exception ex)
            {
                lock (pv) { pv.LibraryError = FriendlyError(ex); pv.FetchingRevision = null; }
            }
        }

        private async Task<LibraryUpload> GetDirectLibraryAsync(string baseUrl, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await _directHttp.GetAsync(baseUrl.TrimEnd('/') + "/chartlink/v1/library", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("HTTP " + (int)resp.StatusCode + " from " + baseUrl);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return JsonUtil.FromJson<LibraryUpload>(body);
        }

        // ---------------------------------------------------------------- relay request worker

        private async Task RequestPollLoopAsync(string room, PeerOptions options, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var relay = actRelay();
                    if (relay == null) { await Task.Delay(1000, ct).ConfigureAwait(false); continue; }
                    var req = await relay.GetPendingTransferAsync(room, options.PeerId, 20, ct).ConfigureAwait(false);
                    if (req != null)
                    {
                        await HandleRelayUploadAsync(relay, req, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    lock (_sync) _lastError = "Relay requests: " + FriendlyError(ex);
                    try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task HandleRelayUploadAsync(RelayClient relay, PendingTransfer req, CancellationToken ct)
        {
            var item = _library.FindById(req.SongId);
            if (item == null)
            {
                try { await relay.UploadTransferErrorAsync(req.TransferId, "not-found", ct).ConfigureAwait(false); } catch { }
                return;
            }
            string tempZip = null;
            Exception error = null;
            string path = null;
            string kind = null;
            string hash = null;
            long size = 0;
            bool started = false;
            try
            {
                if (item.Kind == "sng")
                {
                    if (!File.Exists(item.LocalPath)) throw new FileNotFoundException("song file missing");
                    var fi = new FileInfo(item.LocalPath);
                    size = fi.Length;
                    hash = GetUploadHash(item, item.LocalPath, fi.LastWriteTimeUtc.Ticks);
                    path = item.LocalPath;
                    kind = "sng";
                }
                else
                {
                    tempZip = Path.Combine(Path.GetTempPath(), "chartlink-relayzip-" + Guid.NewGuid().ToString("N") + ".zip");
                    ArchiveUtil.CreateZipFromFolder(item.LocalPath, tempZip);
                    var fi = new FileInfo(tempZip);
                    size = fi.Length;
                    hash = SongIdentity.Sha256File(tempZip);
                    path = tempZip;
                    kind = "zip";
                }
                UploadStarted?.Invoke(item, size);
                started = true;
                await relay.UploadTransferAsync(req.TransferId, item.FileName ?? "song.sng", kind, hash, size,
                    () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan),
                    (done, total) => UploadProgress?.Invoke(item, done, total), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
                if (!started)
                {
                    try { await relay.UploadTransferErrorAsync(req.TransferId, "upload-failed", ct).ConfigureAwait(false); } catch { }
                }
            }
            finally
            {
                if (tempZip != null) ArchiveUtil.TryDelete(tempZip);
                if (started) { try { UploadFinished?.Invoke(item, error); } catch { } }
            }
        }

        private string GetUploadHash(SongItem item, string path, long mtime)
        {
            string key = item.Id + "|" + item.Size;
            if (_uploadHashCache.TryGetValue(key, out var c) && c.mtime == mtime) return c.hash;
            string hash = SongIdentity.Sha256File(path);
            _uploadHashCache[key] = (mtime, hash);
            return hash;
        }

        // ---------------------------------------------------------------- LAN discovery

        private async Task LanLoopAsync(PeerOptions options, CancellationToken ct)
        {
            string room = FormatUtil.SafeRoom(options.Room);
            if (string.IsNullOrEmpty(room)) return;
            try
            {
                var udp = new UdpClient();
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                udp.EnableBroadcast = true;
                lock (_sync) _udp = udp;

                var recvTask = Task.Run(() => LanReceiveLoopAsync(udp, room, options, ct));
                DateTime nextSend = DateTime.MinValue;
                while (!ct.IsCancellationRequested)
                {
                    if (DateTime.UtcNow >= nextSend)
                    {
                        nextSend = DateTime.UtcNow.AddSeconds(4);
                        await SendDiscoveryAsync(udp, room, options, null, false, ct).ConfigureAwait(false);
                    }
                    try { await Task.Delay(500, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (_sync) _lastError = "LAN discovery: " + FriendlyError(ex);
            }
        }

        private async Task SendDiscoveryAsync(UdpClient udp, string room, PeerOptions options, IPEndPoint unicast, bool reply, CancellationToken ct)
        {
            try
            {
                var packet = new DiscoveryPacket
                {
                    Room = room, PeerId = options.PeerId, Name = options.DisplayName, Port = _server?.Port ?? 0,
                    DirectUrls = _server?.GetDirectUrls() ?? new List<string>(), LibraryRevision = _library.Revision,
                    Count = _library.Count, Reply = reply,
                };
                var bytes = Encoding.UTF8.GetBytes(JsonUtil.ToJson(packet));
                if (unicast != null)
                {
                    await udp.SendAsync(bytes, bytes.Length, unicast).ConfigureAwait(false);
                }
                else
                {
                    var targets = new List<IPEndPoint> { new IPEndPoint(IPAddress.Broadcast, DiscoveryPort), new IPEndPoint(IPAddress.Loopback, DiscoveryPort) };
                    try
                    {
                        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                        {
                            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                            {
                                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                                var ip = ua.Address.GetAddressBytes(); var mask = ua.IPv4Mask.GetAddressBytes();
                                var bc = new byte[4];
                                for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                                targets.Add(new IPEndPoint(new IPAddress(bc), DiscoveryPort));
                            }
                        }
                    }
                    catch { }
                    foreach (var ep in targets.Distinct())
                    {
                        try { await udp.SendAsync(bytes, bytes.Length, ep).ConfigureAwait(false); } catch { }
                    }
                }
            }
            catch { }
        }

        private async Task LanReceiveLoopAsync(UdpClient udp, string room, PeerOptions options, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult res;
                try { res = await udp.ReceiveAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
                try
                {
                    var text = Encoding.UTF8.GetString(res.Buffer);
                    var p = JsonUtil.FromJson<DiscoveryPacket>(text);
                    if (p == null || p.Magic != "CHARTLINK-DISCOVERY-1" || p.Room != room || string.IsNullOrEmpty(p.PeerId) || p.PeerId == options.PeerId || p.Port <= 0) continue;
                    var senderUrl = "http://" + res.RemoteEndPoint.Address + ":" + p.Port;
                    var pv = _peers.GetOrAdd(p.PeerId, _ => new PeerView());
                    lock (pv)
                    {
                        var urls = new List<string> { senderUrl };
                        if (p.DirectUrls != null) foreach (var u in p.DirectUrls) if (!urls.Contains(u) && !u.Contains("127.0.0.1")) urls.Add(u);
                        pv.Info = new PeerInfo { PeerId = p.PeerId, Name = p.Name, Port = p.Port, DirectUrls = urls, LibraryRevision = p.LibraryRevision, Count = p.Count, Relay = false };
                        pv.LastLanSeenUtc = DateTime.UtcNow;
                    }
                    EnsureLibraryFetch(pv, ct);
                    if (!p.Reply)
                    {
                        await SendDiscoveryAsync(udp, room, options, res.RemoteEndPoint, true, ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- manual / direct peers

        public async Task<string> AddManualPeerAsync(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return "Enter a friend's address as host:port.";
            string url;
            string a = address.Trim();
            if (a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = a.TrimEnd('/');
            else
            {
                string host = a; int port = DirectServer.DefaultPort;
                if (a.Count(c => c == ':') == 1)
                {
                    var parts = a.Split(':');
                    host = parts[0]; int.TryParse(parts[1], out port);
                }
                if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535) return "Invalid address. Use host:port, for example 192.168.1.20:14244.";
                url = "http://" + host + ":" + port;
            }
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                using var resp = await _directHttp.GetAsync(url + "/chartlink/v1/ping", cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return "That address answered HTTP " + (int)resp.StatusCode + ".";
                var ping = JsonUtil.FromJson<PingResponse>(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (ping == null || !ping.Ok || ping.Service != "chartlink" || string.IsNullOrEmpty(ping.PeerId)) return "That address is not a ChartLink friend.";
                var pv = _peers.GetOrAdd(ping.PeerId, _ => new PeerView());
                lock (pv)
                {
                    pv.Info = new PeerInfo { PeerId = ping.PeerId, Name = string.IsNullOrWhiteSpace(ping.Name) ? ping.PeerId : ping.Name, DirectUrls = new List<string> { url }, LibraryRevision = ping.LibraryRevision, Count = ping.Count };
                    pv.Manual = true;
                    pv.ManualUrl = url;
                    pv.LastManualSeenUtc = DateTime.UtcNow;
                    pv.ViaRelay = false;
                }
                var opt = Options;
                if (!opt.ManualPeers.Contains(url, StringComparer.OrdinalIgnoreCase)) opt.ManualPeers.Add(url);
                lock (_sync) _options.ManualPeers = new List<string>(opt.ManualPeers);
                EnsureLibraryFetch(pv, _lifeCts.Token);
                return null;
            }
            catch (Exception ex)
            {
                return "Could not reach friend: " + FriendlyError(ex);
            }
        }

        public void RemoveManualPeer(string peerId)
        {
            if (peerId == null) return;
            if (_peers.TryGetValue(peerId, out var pv) && pv.Manual)
            {
                _peers.TryRemove(peerId, out _);
                lock (_sync) _options.ManualPeers.RemoveAll(u => string.Equals(u, pv.ManualUrl, StringComparison.OrdinalIgnoreCase));
            }
        }

        private async Task RefreshManualPeersAsync(PeerOptions options, CancellationToken ct)
        {
            if (options.ManualPeers == null || options.ManualPeers.Count == 0) return;
            foreach (var url in options.ManualPeers.ToList())
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    using var resp = await _directHttp.GetAsync(url.TrimEnd('/') + "/chartlink/v1/ping", cts.Token).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;
                    var ping = JsonUtil.FromJson<PingResponse>(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                    if (ping == null || !ping.Ok || string.IsNullOrEmpty(ping.PeerId)) continue;
                    var pv = _peers.GetOrAdd(ping.PeerId, _ => new PeerView());
                    lock (pv)
                    {
                        pv.Info = new PeerInfo { PeerId = ping.PeerId, Name = string.IsNullOrWhiteSpace(ping.Name) ? ping.PeerId : ping.Name, DirectUrls = new List<string> { url }, LibraryRevision = ping.LibraryRevision, Count = ping.Count };
                        pv.Manual = true;
                        pv.ManualUrl = url;
                        pv.LastManualSeenUtc = DateTime.UtcNow;
                        pv.ViaRelay = false;
                    }
                    EnsureLibraryFetch(pv, ct);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- downloads

        public async Task<DownloadedSong> DownloadSongAsync(PeerView peer, SongItem song, string installDir, IProgress<(long done, long total)> progress, CancellationToken ct = default)
        {
            if (peer == null || song == null) throw new ArgumentNullException();
            PeerOptions opt = Options;
            string room = FormatUtil.SafeRoom(opt.Room);
            PeerInfo info;
            bool viaRelay, manual;
            string manualUrl;
            lock (peer)
            {
                info = peer.Info;
                viaRelay = peer.ViaRelay && (DateTime.UtcNow - peer.LastRelaySeenUtc).TotalSeconds < 30;
                manual = peer.Manual;
                manualUrl = peer.ManualUrl;
            }
            var urls = new List<string>();
            if (opt.EnableDirectTransfers)
            {
                if (manual && !string.IsNullOrEmpty(manualUrl)) urls.Add(manualUrl);
                else if (info.DirectUrls != null) urls.AddRange(info.DirectUrls);
            }
            var errors = new List<string>();
            foreach (var baseUrl in urls.Distinct())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    string url = baseUrl.TrimEnd('/') + "/chartlink/v1/songs/" + Uri.EscapeDataString(song.Id) + "/download";
                    using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    headerCts.CancelAfter(TimeSpan.FromSeconds(6));
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    using var resp = await _directHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                    return await ReceiveToLibraryAsync(resp, song, installDir, progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { errors.Add(FriendlyError(ex)); }
            }
            // Direct attempts failed (or no direct URL). Use the relay tunnel if allowed.
            var relay = actRelay();
            if (relay != null && viaRelay && !string.IsNullOrWhiteSpace(room) && opt.EnableRelayFallback)
            {
                try
                {
                    string transferId = await relay.CreateTransferAsync(room, info.PeerId, song.Id, ct).ConfigureAwait(false);
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(140));
                    using var resp = await relay.OpenRelayDownloadAsync(transferId, waitCts.Token).ConfigureAwait(false);
                    return await ReceiveToLibraryAsync(resp, song, installDir, progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (OperationCanceledException) { throw new TimeoutException("Friend did not answer through the relay in time."); }
                catch (Exception ex) { errors.Add("relay: " + FriendlyError(ex)); }
            }
            string msg = errors.Count > 0 ? errors[errors.Count - 1] : "No route to that friend.";
            throw new IOException("Download failed: " + msg);
        }

        private async Task<DownloadedSong> ReceiveToLibraryAsync(HttpResponseMessage resp, SongItem song, string installDir, IProgress<(long done, long total)> progress, CancellationToken ct)
        {
            if (!resp.IsSuccessStatusCode)
            {
                string body = "";
                try { body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
                string msg = "HTTP " + (int)resp.StatusCode;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? msg;
                }
                catch { }
                throw new IOException(msg);
            }
            string kind = GetHeader(resp, RelayClient.KindHeader);
            if (string.IsNullOrEmpty(kind)) kind = song.Kind == "folder" ? "zip" : "sng";
            string fileName = Uri.UnescapeDataString(GetHeader(resp, RelayClient.FileNameHeader) ?? song.FileName ?? "song.sng");
            string expectedSha = GetHeader(resp, RelayClient.Sha256Header);
            long total = resp.Content.Headers.ContentLength ?? song.Size;

            Directory.CreateDirectory(installDir);
            string incoming = Path.Combine(installDir, ".chartlink-incoming");
            Directory.CreateDirectory(incoming);
            string part = Path.Combine(incoming, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long done = 0;
                progress?.Report((0, total));
                using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                using (var fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                {
                    var buf = new byte[131072];
                    while (true)
                    {
                        int r;
                        using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            readCts.CancelAfter(TimeSpan.FromSeconds(45));
                            try { r = await input.ReadAsync(buf, 0, buf.Length, readCts.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Friend stopped sending data."); }
                        }
                        if (r <= 0) break;
                        await fs.WriteAsync(buf, 0, r, ct).ConfigureAwait(false);
                        sha.AppendData(buf, 0, r);
                        done += r;
                        progress?.Report((done, total > 0 ? total : done));
                    }
                }
                if (!string.IsNullOrEmpty(expectedSha))
                {
                    string actual = SongIdentity.ToHex(sha.GetHashAndReset(), 32);
                    if (!string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Transfer was corrupted (checksum mismatch).");
                }
                if (kind == "sng")
                {
                    if (!SngReader.HasMagicFile(part)) throw new InvalidDataException("Received file is not a valid .sng chart.");
                    string path = ArchiveUtil.PublishFile(part, installDir, fileName, song.Id);
                    progress?.Report((done, done));
                    return new DownloadedSong { LocalPath = path, Kind = "sng" };
                }
                if (kind == "zip")
                {
                    string dir = ArchiveUtil.ExtractZipToNewFolder(part, installDir, fileName);
                    ArchiveUtil.TryDelete(part);
                    progress?.Report((done, done));
                    return new DownloadedSong { LocalPath = dir, Kind = "folder" };
                }
                throw new InvalidDataException("Unsupported transfer kind: " + kind);
            }
            catch
            {
                ArchiveUtil.TryDelete(part);
                throw;
            }
        }

        private static string GetHeader(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out var vals)) return vals.FirstOrDefault();
            if (resp.Content != null && resp.Content.Headers.TryGetValues(name, out var vals2)) return vals2.FirstOrDefault();
            return null;
        }

        private static string FriendlyError(Exception ex)
        {
            var inner = ex;
            while (inner is AggregateException ae && ae.InnerException != null) inner = ae.InnerException;
            while (inner.InnerException != null && (inner is HttpRequestException || inner is IOException || inner is SocketException)) inner = inner.InnerException;
            string m = inner.Message;
            return string.IsNullOrWhiteSpace(m) ? inner.GetType().Name : m;
        }

        public void Dispose()
        {
            try { _genCts?.Cancel(); } catch { }
            try { _lifeCts?.Cancel(); } catch { }
            try { _server?.Dispose(); } catch { }
            try { _udp?.Dispose(); } catch { }
            try { _relay?.Dispose(); } catch { }
            try { _directHttp.Dispose(); } catch { }
        }
    }
}
