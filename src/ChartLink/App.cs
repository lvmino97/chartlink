using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx;
using ChartLink.Core;
using UnityEngine;

namespace ChartLink
{
    /// <summary>Application state shared between the BepInEx plugin, the Unity component, and the IMGUI overlay.</summary>
    public sealed class ChartLinkApp
    {
        public ChartLinkPlugin Plugin { get; }
        public AppSettings Settings { get; private set; }
        public string PeerId { get; }
        public GameFolders Folders { get; private set; }
        public SongLibrary Library { get; }
        public ChorusClient Chorus { get; }
        public PeerService Peers { get; }
        public TransferManager Transfers { get; }
        public InstalledChartStore Installed { get; }
        public UguiOverlay Overlay { get; }

        public bool OverlayOpen { get; private set; }
        public bool GameOnline { get; private set; }
        public bool GameInGameplay { get; private set; }
        public string StatusMessage { get; set; } = "Ready.";
        public string LibraryStatus { get; private set; } = "Library not indexed yet.";
        public string RescanStatus { get; private set; } = "";
        public long LastStatusChangeMs { get; private set; } = Environment.TickCount64;

        private readonly ConcurrentQueue<Action> _mainQueue = new ConcurrentQueue<Action>();
        private KeyCode _hotkey = KeyCode.F7;
        private CursorLockMode _prevLock;
        private bool _prevCursorVisible, _cursorSaved;

        private long _nextInitialRefreshMs;
        private long _nextLibraryRefreshMs = long.MaxValue;
        private long _nextRescanMs = long.MaxValue;
        private long _nextOnlinePollMs;
        private long _nextInputPatchMs = 12000;
        private string _lastRescanMessage;
        private string _pendingRefreshReason;
        private bool _refreshingLibrary;
        private bool _rescanPending;
        private volatile bool _shutdown;
        private readonly string _shotDir;
        private KeyCode _shotKey = KeyCode.F12;
        private readonly List<(long AtMs, string Cmd, string Arg)> _testSteps = new List<(long, string, string)>();
        private long _testStartMs;
        private int _testIndex;
        private bool _prevHotkeyDown, _prevShotDown;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static int ToVirtualKey(KeyCode k)
        {
            if (k >= KeyCode.F1 && k <= KeyCode.F12) return 0x70 + (k - KeyCode.F1);
            if (k >= KeyCode.A && k <= KeyCode.Z) return 0x41 + (k - KeyCode.A);
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return 0x30 + (k - KeyCode.Alpha0);
            switch (k)
            {
                case KeyCode.Insert: return 0x2D;
                case KeyCode.Delete: return 0x2E;
                case KeyCode.Home: return 0x24;
                case KeyCode.End: return 0x23;
                case KeyCode.PageUp: return 0x21;
                case KeyCode.PageDown: return 0x22;
                case KeyCode.Pause: return 0x13;
                case KeyCode.ScrollLock: return 0x91;
                case KeyCode.Tab: return 0x09;
                case KeyCode.Space: return 0x20;
                case KeyCode.BackQuote: return 0xC0;
                case KeyCode.Minus: return 0xBD;
                case KeyCode.Equals: return 0xBB;
                case KeyCode.LeftBracket: return 0xDB;
                case KeyCode.RightBracket: return 0xDD;
                case KeyCode.Backslash: return 0xDC;
                case KeyCode.Semicolon: return 0xBA;
                case KeyCode.Quote: return 0xDE;
                case KeyCode.Comma: return 0xBC;
                case KeyCode.Period: return 0xBE;
                case KeyCode.Slash: return 0xBF;
                default: return 0;
            }
        }

        /// <summary>Polls the OS key state (Rewired/IL2CPP builds are not reliable with UnityEngine.Input.GetKeyDown).</summary>
        private bool HotkeyPressed(KeyCode k, ref bool wasDown)
        {
            int vk = ToVirtualKey(k);
            if (vk == 0)
            {
                try { return Input.GetKeyDown(k); } catch { return false; }
            }
            try
            {
                bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                bool pressed = down && !wasDown;
                wasDown = down;
                return pressed;
            }
            catch { return false; }
        }

        public ChartLinkApp(ChartLinkPlugin plugin, AppSettings settings, string peerId)
        {
            Plugin = plugin;
            Settings = settings.Clone();
            PeerId = peerId;
            Folders = GameFolders.Resolve(Paths.GameRootPath, settings.InstallFolderOverride);
            string stateDir = Path.Combine(Paths.ConfigPath, "ChartLink");
            Directory.CreateDirectory(stateDir);
            Library = new SongLibrary(Path.Combine(stateDir, "library-cache.json"));
            Installed = new InstalledChartStore(Path.Combine(stateDir, "installed-charts.json"));
            Chorus = new ChorusClient();
            Peers = new PeerService(Library);
            Transfers = new TransferManager(Chorus, Peers, Installed, Folders.InstallDir);
            Overlay = new UguiOverlay(this);
            Transfers.DownloadCompleted += OnDownloadCompleted;
            ParseHotkey(settings.Hotkey);
            _nextInitialRefreshMs = Environment.TickCount64 + 3500;
            ApplyPeerOptionsFromSettings();
            try { Installed.Prune(); } catch { }
            // Optional VM/test helper: when CHARTLINK_SHOT_DIR is set, the shot key (default F12) saves a real Unity framebuffer capture (including this overlay).
            try
            {
                _shotDir = Environment.GetEnvironmentVariable("CHARTLINK_SHOT_DIR");
                if (!string.IsNullOrWhiteSpace(_shotDir))
                {
                    Directory.CreateDirectory(_shotDir);
                    string sk = Environment.GetEnvironmentVariable("CHARTLINK_SHOT_KEY");
                    if (!string.IsNullOrWhiteSpace(sk) && Enum.TryParse<KeyCode>(sk.Trim(), true, out var shotK)) _shotKey = shotK;
                    Plugin.Log.LogInfo("Framebuffer capture hotkey enabled: " + _shotKey + " -> " + _shotDir);
                }
            }
            catch { _shotDir = null; }
            LoadTestPlan();
        }

        private void LoadTestPlan()
        {
            _testStartMs = Environment.TickCount64;
            try
            {
                string plan = Environment.GetEnvironmentVariable("CHARTLINK_TEST_PLAN");
                if (string.IsNullOrWhiteSpace(plan)) return;
                foreach (var raw in plan.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = raw.Trim().Split(new[] { ':' }, 3);
                    if (parts.Length < 2 || !long.TryParse(parts[0].Trim(), out long atMs)) continue;
                    string cmd = parts[1].Trim().ToLowerInvariant();
                    string arg = parts.Length > 2 ? parts[2].Trim() : "";
                    if (string.IsNullOrEmpty(arg) && cmd == "search") arg = ""; // empty search is meaningful
                    _testSteps.Add((atMs, cmd, arg));
                }
                _testSteps.Sort((a, b) => a.AtMs.CompareTo(b.AtMs));
                if (_testSteps.Count > 0) Plugin.Log.LogInfo("Test plan loaded: " + _testSteps.Count + " step(s)");
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Test plan parse failed: " + ex.Message); }
        }

        private void TickTestPlan()
        {
            if (_testSteps.Count == 0 || _testIndex >= _testSteps.Count) return;
            long elapsed = Environment.TickCount64 - _testStartMs;
            while (_testIndex < _testSteps.Count && elapsed >= _testSteps[_testIndex].AtMs)
            {
                var step = _testSteps[_testIndex++];
                try
                {
                    string res = "ok";
                    switch (step.Cmd)
                    {
                        case "open": if (!OverlayOpen) OpenOverlay(); break;
                        case "close": if (OverlayOpen) CloseOverlay(); break;
                        case "tab":
                            if (Enum.TryParse<OverlayTab>(step.Arg, true, out var tab)) Overlay.TestSetTab(tab);
                            else res = "bad tab";
                            break;
                        case "search":
                            if (!OverlayOpen) OpenOverlay();
                            Overlay.TestSearch(step.Arg);
                            break;
                        case "downloadfirst": res = Overlay.TestDownloadFirstChorus() ? "started" : "no search result"; break;
                        case "capture":
                            if (string.IsNullOrEmpty(_shotDir)) { res = "no CHARTLINK_SHOT_DIR"; break; }
                            string shotPath = Path.Combine(_shotDir, FormatUtil.SafeFileName(string.IsNullOrEmpty(step.Arg) ? "shot" : step.Arg, 60) + ".png");
                            ScreenCapture.CaptureScreenshot(shotPath);
                            res = shotPath;
                            break;
                        case "capturepng":
                            if (string.IsNullOrEmpty(_shotDir)) { res = "no CHARTLINK_SHOT_DIR"; break; }
                            string pngPath = Path.Combine(_shotDir, FormatUtil.SafeFileName(string.IsNullOrEmpty(step.Arg) ? "shot" : step.Arg, 60) + ".png");
                            res = Overlay.TestCaptureToPng(pngPath) ? pngPath : "capture failed";
                            break;
                        case "join":
                            var jp = step.Arg.Split('|');
                            if (jp.Length >= 2) Overlay.TestJoinRoom(jp[0], jp[1], jp.Length > 2 ? jp[2] : null);
                            else res = "bad join arg";
                            break;
                        case "selectpeer": res = Overlay.TestSelectPeer(step.Arg) ? "selected" : "peer not found"; break;
                        case "peersearch": Overlay.TestPeerSearch(step.Arg); break;
                        case "missing": Overlay.TestSetMissing(string.Equals(step.Arg, "on", StringComparison.OrdinalIgnoreCase)); break;
                        case "peerdownload": res = Overlay.TestDownloadFirstPeerSong() ? "started" : "no downloadable song"; break;
                        default: res = "unknown command"; break;
                    }
                    Plugin.Log.LogInfo("Test step " + step.AtMs + ":" + step.Cmd + " -> " + res);
                }
                catch (Exception ex) { Plugin.Log.LogError("Test step " + step.Cmd + " failed: " + ex); }
            }
        }

        private void ParseHotkey(string text)
        {
            if (!string.IsNullOrWhiteSpace(text) && Enum.TryParse<KeyCode>(text.Trim(), true, out var k)) _hotkey = k;
            else _hotkey = KeyCode.F7;
        }

        // ------------------------------------------------------------ settings

        public void OnSettingsChanged(AppSettings newSettings)
        {
            var old = Settings;
            Settings = newSettings.Clone();
            ParseHotkey(Settings.Hotkey);
            var newFolders = GameFolders.Resolve(Paths.GameRootPath, Settings.InstallFolderOverride);
            bool installChanged = !string.Equals(old.InstallFolderOverride ?? "", Settings.InstallFolderOverride ?? "", StringComparison.OrdinalIgnoreCase);
            Folders = newFolders;
            Transfers.DefaultInstallDir = Folders.InstallDir;
            ApplyPeerOptionsFromSettings();
            if (installChanged)
            {
                ScheduleLibraryRefresh("install folder changed", 300);
                PostStatus("Settings saved. Install folder: " + Folders.InstallDir);
            }
            else
            {
                PostStatus("Settings saved.");
            }
        }

        public void ApplyPeerOptionsFromSettings()
        {
            var o = new PeerOptions
            {
                RelayUrl = Settings.RelayUrl,
                Room = FormatUtil.SafeRoom(Settings.RoomCode),
                DisplayName = string.IsNullOrWhiteSpace(Settings.DisplayName) ? "Player" : Settings.DisplayName,
                PeerId = PeerId,
                Version = ChartLinkPlugin.Version,
                DirectPort = Settings.DirectPort,
                EnableSharing = Settings.EnableSharing,
                EnableRelay = Settings.EnableRelay,
                EnableRelayFallback = Settings.EnableRelayFallback,
                EnableLanDiscovery = Settings.EnableLanDiscovery,
                EnableDirectTransfers = Settings.EnableDirectTransfers,
                ManualPeers = Settings.ManualPeers == null ? new List<string>() : new List<string>(Settings.ManualPeers),
            };
            Peers.ApplyOptions(o);
        }

        // ------------------------------------------------------------ main thread tick

        public void Tick()
        {
            if (_shutdown) return;
            while (_mainQueue.TryDequeue(out var action))
            {
                try { action(); } catch (Exception ex) { Plugin.Log.LogError("Queued UI action: " + ex); }
            }
            long now = Environment.TickCount64;
            GameInGameplay = GameBridge.IsGameplayScene();
            if (now >= _nextOnlinePollMs)
            {
                _nextOnlinePollMs = now + 1500;
                GameOnline = GameBridge.IsGameOnline();
            }
            if (now >= _nextInputPatchMs)
            {
                _nextInputPatchMs = now + 5000;
                try { Plugin.TryInstallInputBlock(); } catch { }
            }
            try
            {
                if (HotkeyPressed(_hotkey, ref _prevHotkeyDown))
                {
                    if (OverlayOpen) CloseOverlay();
                    else if (GameInGameplay) { PostStatus("ChartLink is paused while a song is playing."); }
                    else OpenOverlay();
                }
            }
            catch { }
            if (!string.IsNullOrEmpty(_shotDir))
            {
                try
                {
                    if (HotkeyPressed(_shotKey, ref _prevShotDown))
                    {
                        string shotPath = Path.Combine(_shotDir, "shot-" + DateTime.Now.ToString("HHmmss-fff") + ".png");
                        ScreenCapture.CaptureScreenshot(shotPath);
                        Plugin.Log.LogInfo("Framebuffer capture requested: " + shotPath);
                    }
                }
                catch (Exception ex) { Plugin.Log.LogWarning("Capture hotkey failed: " + ex.Message); }
            }
            TickTestPlan();

            if (OverlayOpen)
            {
                if (GameInGameplay) CloseOverlay();
                else
                {
                    try { if (!Cursor.visible) Cursor.visible = true; Cursor.lockState = CursorLockMode.None; } catch { }
                    try { Overlay.Tick(); } catch (Exception ex) { Plugin.Log.LogError("Overlay.Tick: " + ex); }
                }
            }

            if (now >= _nextInitialRefreshMs && _nextInitialRefreshMs != long.MaxValue)
            {
                _nextInitialRefreshMs = long.MaxValue;
                ScheduleLibraryRefresh("startup", 0);
            }
            if (now >= _nextLibraryRefreshMs)
            {
                _nextLibraryRefreshMs = long.MaxValue;
                _ = RefreshLibraryAsync(_pendingRefreshReason ?? "refresh");
            }
            if (_rescanPending && now >= _nextRescanMs)
            {
                if (GameBridge.TryStartScan(out string msg))
                {
                    _rescanPending = false;
                    RescanStatus = "Song scan started — new charts are being added to Clone Hero.";
                    StatusMessage = RescanStatus;
                    LastStatusChangeMs = Environment.TickCount64;
                    Plugin.Log.LogInfo("Auto scan: " + (msg ?? "started"));
                }
                else
                {
                    RescanStatus = msg ?? "Waiting to rescan...";
                    if (RescanStatus != _lastRescanMessage) { _lastRescanMessage = RescanStatus; Plugin.Log.LogInfo("Auto scan waiting: " + RescanStatus); }
                    _nextRescanMs = now + 2500;
                }
            }
        }

        public void RunOnMain(Action action)
        {
            if (action != null) _mainQueue.Enqueue(action);
        }

        public void PostStatus(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            if (RunOnMainSynchronouslyIfMain(message)) return;
            RunOnMain(() => { StatusMessage = message; LastStatusChangeMs = Environment.TickCount64; });
        }

        private bool RunOnMainSynchronouslyIfMain(string message)
        {
            // Called from the Unity main thread? We cannot know cheaply; queue is always safe.
            return false;
        }

        public void OpenOverlay()
        {
            if (OverlayOpen || GameBridge.IsGameplayScene()) return;
            OverlayOpen = true;
            try
            {
                _prevCursorVisible = Cursor.visible;
                _prevLock = Cursor.lockState;
                _cursorSaved = true;
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            catch { }
            Overlay.OnOpened();
            Plugin.Log.LogInfo("ChartLink overlay opened.");
        }

        public void CloseOverlay()
        {
            if (!OverlayOpen) return;
            OverlayOpen = false;
            try
            {
                if (_cursorSaved)
                {
                    Cursor.visible = _prevCursorVisible;
                    Cursor.lockState = _prevLock;
                    _cursorSaved = false;
                }
            }
            catch { }
            Overlay.OnClosed();
            Plugin.Log.LogInfo("ChartLink overlay closed.");
        }

        public void DrawGui()
        {
            // uGUI is retained-mode; rendering happens through the Canvas built by UguiOverlay, not IMGUI.
        }

        // ------------------------------------------------------------ library + rescan

        public void ScheduleLibraryRefresh(string reason, int delayMs = 400)
        {
            _pendingRefreshReason = reason;
            long due = Environment.TickCount64 + Math.Max(0, delayMs);
            if (due < _nextLibraryRefreshMs) _nextLibraryRefreshMs = due;
        }

        private async Task RefreshLibraryAsync(string reason)
        {
            if (_refreshingLibrary) { ScheduleLibraryRefresh(reason, 1500); return; }
            _refreshingLibrary = true;
            try
            {
                LibraryStatus = "Indexing song library...";
                var roots = Folders.LibraryRoots.ToList();
                int lastShown = 0;
                var progress = new Progress<(int done, int total)>(p =>
                {
                    if (p.total > 0 && (p.done - lastShown >= 250 || p.done == p.total))
                    {
                        lastShown = p.done;
                        LibraryStatus = "Indexing song library... " + p.done + " / " + p.total;
                    }
                });
                var res = await Library.RefreshAsync(roots, (d, t) => ((IProgress<(int, int)>)progress).Report((d, t))).ConfigureAwait(false);
                RunOnMain(() =>
                {
                    LibraryStatus = "Library: " + res.Total.ToString("N0") + " songs indexed" +
                                    (res.Added > 0 ? " · " + res.Added + " new" : "") +
                                    (res.Skipped > 0 ? " · " + res.Skipped + " unreadable skipped" : "") +
                                    " · " + res.Seconds.ToString("0.0") + "s";
                    Peers.TriggerSync();
                });
                Plugin.Log.LogInfo("Library refresh (" + reason + "): " + res.Total + " songs, +" + res.Added + " / -" + res.Removed + ", skipped " + res.Skipped + ", " + res.Seconds.ToString("0.00") + "s");
            }
            catch (Exception ex)
            {
                RunOnMain(() => LibraryStatus = "Library indexing failed: " + ex.Message);
                Plugin.Log.LogWarning("Library refresh failed: " + ex);
            }
            finally
            {
                _refreshingLibrary = false;
            }
        }

        public void RequestLibraryRebuild()
        {
            ScheduleLibraryRefresh("manual rebuild", 50);
            PostStatus("Rebuilding song library index...");
        }

        private void OnDownloadCompleted(string path, TransferKind kind)
        {
            if (kind == TransferKind.FriendUpload) return;
            RunOnMain(() =>
            {
                string label = kind == TransferKind.ChorusDownload ? "Chart downloaded" : "Song received from friend";
                StatusMessage = label + ". Rescanning Clone Hero's library...";
                LastStatusChangeMs = Environment.TickCount64;
                _rescanPending = true;
                _nextRescanMs = Environment.TickCount64 + 700;
                ScheduleLibraryRefresh("download completed", 1500);
                Overlay.OnDownloadFinished(kind);
            });
        }

        // ------------------------------------------------------------ service helpers used by the UI

        public TransferTask StartChorusDownload(ChorusChart chart)
        {
            var t = Transfers.StartChorusDownload(chart, Folders.InstallDir);
            PostStatus("Downloading \"" + chart.DisplayName + "\" from Chorus Encore...");
            return t;
        }

        public TransferTask StartFriendDownload(PeerView peer, SongItem song)
        {
            var t = Transfers.StartFriendDownload(peer, song, Folders.InstallDir);
            PostStatus("Downloading \"" + song.DisplayName + "\" from " + (peer?.Info?.Name ?? "friend") + "...");
            return t;
        }

        public bool IsChorusDownloading(string md5, out double fraction)
        {
            fraction = 0;
            if (string.IsNullOrEmpty(md5)) return false;
            foreach (var t in Transfers.GetTasks())
            {
                if (t.Kind == TransferKind.ChorusDownload && !t.IsFinished && string.Equals(t.ChorusMd5, md5, StringComparison.OrdinalIgnoreCase))
                {
                    fraction = t.Fraction;
                    return true;
                }
            }
            return false;
        }

        public bool IsFriendDownloading(string songId, out double fraction)
        {
            fraction = 0;
            if (string.IsNullOrEmpty(songId)) return false;
            foreach (var t in Transfers.GetTasks())
            {
                if (t.Kind == TransferKind.FriendDownload && !t.IsFinished && t.SongId == songId)
                {
                    fraction = t.Fraction;
                    return true;
                }
            }
            return false;
        }

        public void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            try { if (OverlayOpen) CloseOverlay(); } catch { }
            try { Transfers.Dispose(); } catch { }
            try { Peers.Dispose(); } catch { }
        }
    }
}
