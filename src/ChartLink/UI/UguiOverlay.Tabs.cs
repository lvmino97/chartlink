using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ChartLink.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

namespace ChartLink
{
    public sealed partial class UguiOverlay
    {
        // Discover input handle
        private TMP_InputField _searchInput;

        // Friends state
        private bool _friendsFieldsInit;
        private string _fRoom = "", _fName = "", _fRelay = "", _fPort = "14244", _fManual = "";
        private bool _fSharing = true, _fRelayOn = true, _fFallback = true, _fLan = true, _fDirectOn = true;
        private string _peerSelectedId;
        private string _peerQuery = "";
        private bool _peerMissingOnly = true;
        private int _peerPage = 1;
        private List<SongItem> _peerFiltered = new List<SongItem>();
        private string _friendsMessage = "";

        // Settings state
        private string _sName = "", _sHotkey = "F7", _sRelay = "", _sRoom = "", _sPort = "14244", _sInstall = "";
        private bool _sSharing = true, _sRelayOn = true, _sFallback = true, _sLan = true, _sDirectOn = true;
        private string _settingsMessage = "";
        private TMP_InputField _installInput;

        // ============================================================ Discover

        private void StartSearch(string query, int page)
        {
            _searching = true;
            _discoverMessage = "";
            int seq = ++_searchSeq;
            string q = query ?? "";
            page = Math.Max(1, page);
            Task.Run(async () =>
            {
                var res = await _app.Chorus.SearchAsync(q, page, ChorusPerPage).ConfigureAwait(false);
                _app.RunOnMain(() =>
                {
                    if (seq != _searchSeq) return;
                    _searching = false;
                    _searchResult = res;
                    _discoverPage = res.Page > 0 ? res.Page : page;
                    if (!res.Ok) _discoverMessage = res.Error ?? "Search failed.";
                    _dirty = true;
                });
            });
        }

        private void BuildDiscoverTab()
        {
            float W = VW - 48;
            Text(_content, "SearchLabel", "Search Chorus Encore", 0, 0, 260, 40, 22, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            var inp = Input(_content, "SearchInput", 266, 2, 520, 36, _searchText, "song, artist or charter...", 100, v => _searchText = v);
            _searchInput = inp.input;
            _searchInput.onSubmit.AddListener((UnityAction<string>)(v =>
            {
                _searchText = v ?? "";
                try { if (_eventSystem != null) _eventSystem.SetSelectedGameObject(null); } catch { }
                StartSearch(_searchText, 1);
                _dirty = true;
            }));
            Button(_content, "SearchBtn", 794, 2, 116, 36, _searching ? "Searching..." : "Search", ColAccent, Color.white, Color.white, ColDarkText, 15, () =>
            {
                if (_searchInput != null) _searchText = _searchInput.text ?? "";
                try { if (_eventSystem != null) _eventSystem.SetSelectedGameObject(null); } catch { }
                StartSearch(_searchText, 1);
                _dirty = true;
            });
            Button(_content, "ClearBtn", 918, 2, 84, 36, "Clear", ColButton, ColButtonHover, ColButton, ColBody, 14, () =>
            {
                _searchText = "";
                StartSearch("", 1);
                _dirty = true;
            });
            Text(_content, "DiscoverHint", "98,000+ community charts · .sng installs straight into your library", 1010, 2, 520, 36, 12, ColSmall, TextAlignmentOptions.MidlineLeft);

            int page = _searchResult?.Page ?? 1;
            int total = _searchResult?.Found ?? 0;
            int totalPages = Math.Max(1, (total + ChorusPerPage - 1) / ChorusPerPage);
            string info;
            Color infoCol = ColSub;
            if (_searching) { info = "Searching Chorus Encore..."; infoCol = ColGood; }
            else if (!string.IsNullOrEmpty(_discoverMessage)) { info = _discoverMessage; infoCol = ColBad; }
            else if (_searchResult != null) info = total.ToString("N0") + " charts found  ·  page " + page + " of " + totalPages + (_searchResult.OutOf > 0 && _searchResult.OutOf != total ? "  ·  " + _searchResult.OutOf.ToString("N0") + " in database" : "");
            else info = "";
            Text(_content, "DiscoverInfo", info, 0, 46, 1100, 30, 14, infoCol, TextAlignmentOptions.MidlineLeft);
            if (!_searching && _searchResult != null)
            {
                bool canPrev = page > 1, canNext = page < totalPages;
                if (canPrev) Button(_content, "PrevBtn", W - 170, 46, 80, 28, "‹ Prev", ColButton, ColButtonHover, ColButton, ColBody, 12, () => { StartSearch(_searchText, page - 1); _dirty = true; });
                else Button(_content, "PrevBtn", W - 170, 46, 80, 28, "‹ Prev", ColButtonDisabled, ColButtonDisabled, ColButtonDisabled, ColSmall, 12, null);
                if (canNext) Button(_content, "NextBtn", W - 84, 46, 80, 28, "Next ›", ColButton, ColButtonHover, ColButton, ColBody, 12, () => { StartSearch(_searchText, page + 1); _dirty = true; });
                else Button(_content, "NextBtn", W - 84, 46, 80, 28, "Next ›", ColButtonDisabled, ColButtonDisabled, ColButtonDisabled, ColSmall, 12, null);
            }

            if (_searchResult == null || _searchResult.Items.Count == 0)
            {
                Text(_content, "EmptyBig", _searching ? "Talking to api.enchor.us..." : "No charts to show. Search for a song, artist or charter above.", 0, 240, W, 36, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "EmptySmall", "Downloads go to " + _app.Folders.InstallDir, 0, 284, W, 28, 14, ColSmall, TextAlignmentOptions.Center);
                return;
            }

            float y = 86;
            for (int i = 0; i < _searchResult.Items.Count; i++)
            {
                var c = _searchResult.Items[i];
                float cx = 0, cw = W, ch = 88;
                Rect(_content, "Card" + i, cx, y, cw, ch, i % 2 == 0 ? ColCard : ColCardAlt, false);
                string title = string.IsNullOrWhiteSpace(c.Artist) ? c.Name : c.Artist + "  —  " + c.Name;
                Text(_content, "Title" + i, title, cx + 14, y + 7, 1300, 28, 18, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
                string sub = "";
                if (!string.IsNullOrWhiteSpace(c.Album)) sub += c.Album + (string.IsNullOrWhiteSpace(c.Year) ? "" : " (" + c.Year + ")") + "  ·  ";
                sub += "charter: " + (string.IsNullOrWhiteSpace(c.Charter) ? "?" : c.Charter);
                if (!string.IsNullOrWhiteSpace(c.Genre)) sub += "  ·  " + c.Genre;
                Text(_content, "Sub" + i, sub, cx + 14, y + 35, 1300, 22, 13, ColSub, TextAlignmentOptions.MidlineLeft);
                float chipX = cx + 14;
                var chips = new List<string>();
                foreach (var ins in c.Instruments.Take(6)) chips.Add(ins.ToUpperInvariant());
                if (c.HasVideoBackground) chips.Add("VIDEO BG");
                if (c.Modchart) chips.Add("MODCHART");
                foreach (var chip in chips)
                {
                    float chipW = Mathf.Max(50f, 18f + chip.Length * 7.5f);
                    if (chipX + chipW > cx + cw - 220) break;
                    Rect(_content, "ChipBg", chipX, y + 60, chipW, 20, ColChip, false);
                    Text(_content, "Chip", chip, chipX, y + 60, chipW, 20, 11, ColBody, TextAlignmentOptions.Center, FontStyles.Bold);
                    chipX += chipW + 4;
                }
                Text(_content, "Dur" + i, FormatUtil.Duration(c.LengthMs), chipX + 6, y + 60, 70, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft);

                float bx = cx + cw - 182, by = y + 23;
                if (_app.IsChorusDownloading(c.Md5, out double frac))
                {
                    Text(_content, "DlPct", "Downloading " + (frac > 0 ? Mathf.RoundToInt((float)frac * 100) + "%" : "…"), bx, y + 15, 168, 22, 14, ColGood, TextAlignmentOptions.Center, FontStyles.Bold);
                    Progress(_content, bx, y + 41, 168, 10, (float)frac, ColAccent);
                    Text(_content, "DlSrc", "Chorus Encore", bx, y + 55, 168, 18, 12, ColSmall, TextAlignmentOptions.Center);
                }
                else if (_app.Installed.IsInstalled(c.Md5, out _))
                {
                    Text(_content, "Inst", "INSTALLED", bx, y + 24, 168, 24, 14, ColGood, TextAlignmentOptions.Center, FontStyles.Bold);
                    Text(_content, "InstSub", "in your library", bx, y + 48, 168, 18, 12, ColSmall, TextAlignmentOptions.Center);
                }
                else
                {
                    var chart = c;
                    Button(_content, "DlBtn" + i, bx, by, 168, 40, "Download .sng", ColAccent, Color.white, Color.white, ColDarkText, 15, () =>
                    {
                        if (_searchResult != null && _searchInput != null) _searchText = _searchInput.text ?? _searchText;
                        _app.StartChorusDownload(chart);
                        _discoverMessage = "";
                        RebuildTab();
                    });
                    Text(_content, "DlHint" + i, "saves to your ChartLink folder", bx, y + 64, 168, 16, 11, ColSmall, TextAlignmentOptions.Center);
                }
                y += 94;
            }
        }

        // ============================================================ Downloads

        private void BuildDownloadsTab()
        {
            float W = VW - 48;
            Text(_content, "Title", "Transfers", 0, 0, 160, 40, 22, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            int active = _tasksCache.Count(t => !t.IsFinished);
            Text(_content, "Count", active + " active  ·  " + _tasksCache.Count + " shown", 166, 0, 500, 40, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            Button(_content, "ClearFinished", W - 142, 3, 142, 34, "Clear finished", ColButton, ColButtonHover, ColButton, ColBody, 14, () =>
            {
                _app.Transfers.ClearFinished();
                RefreshTasksCache(true);
                _taskPage = 1;
                RebuildTab();
            });

            if (_tasksCache.Count == 0)
            {
                Text(_content, "EmptyBig", "No transfers yet", 0, 230, W, 36, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "EmptySmall", "Download a chart from Discover, or grab a missing song from a friend in the Friends tab.", 0, 276, W, 28, 14, ColSmall, TextAlignmentOptions.Center);
                return;
            }

            int totalPages = Math.Max(1, (_tasksCache.Count + TaskPageSize - 1) / TaskPageSize);
            if (_taskPage > totalPages) _taskPage = totalPages;
            if (_taskPage < 1) _taskPage = 1;
            int from = (_taskPage - 1) * TaskPageSize;
            int to = Math.Min(_tasksCache.Count, from + TaskPageSize);
            Text(_content, "PageInfo", "Showing " + (from + 1) + "–" + to + " of " + _tasksCache.Count + " transfers", 0, 46, 500, 28, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            if (totalPages > 1)
            {
                int tp = _taskPage;
                Button(_content, "Prev", W - 170, 44, 80, 28, "‹ Prev", tp > 1 ? ColButton : ColButtonDisabled, ColButtonHover, ColButton, ColBody, 12, () => { if (_taskPage > 1) { _taskPage--; RebuildTab(); } });
                Text(_content, "PageLbl", "Page " + tp + " / " + totalPages, W - 84, 44, 84, 28, 12, ColSmall, TextAlignmentOptions.MidlineRight);
            }

            float y = 84;
            for (int i = from; i < to; i++)
            {
                var t = _tasksCache[i];
                Rect(_content, "Task" + i, 0, y, W, 98, i % 2 == 0 ? ColCard : ColCardAlt, false);
                Text(_content, "TTitle", t.Title, 14, y + 7, 1040, 26, 18, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
                string kind = t.Kind == TransferKind.ChorusDownload ? "CHORUS" : t.Kind == TransferKind.FriendDownload ? "FROM FRIEND" : "SHARED";
                Rect(_content, "KindBg", 1070, y + 10, 140, 22, ColChip, false);
                Text(_content, "Kind", kind, 1070, y + 10, 140, 22, 11, ColBody, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "TSub", t.Subtitle, 14, y + 33, 1380, 20, 13, ColSub, TextAlignmentOptions.MidlineLeft);
                Color barCol = t.State == TransferState.Failed ? ColDanger : t.State == TransferState.Completed ? ColAccent : t.Kind == TransferKind.FriendUpload ? ColCyan : ColAccent;
                Progress(_content, 14, y + 58, 1410, 10, (float)t.Fraction, barCol);
                string detail; Color detailCol = ColSmall; FontStyles ds = FontStyles.Normal;
                switch (t.State)
                {
                    case TransferState.Queued: detail = "Queued..."; break;
                    case TransferState.Running:
                        detail = (t.Kind == TransferKind.FriendUpload ? "Sending " : "Receiving ") + FormatUtil.Bytes(t.BytesDone) + (t.BytesTotal > 0 ? " / " + FormatUtil.Bytes(t.BytesTotal) : "") + (t.SpeedBps > 0 ? "  ·  " + FormatUtil.Speed(t.SpeedBps) : "");
                        detailCol = ColGood; ds = FontStyles.Bold; break;
                    case TransferState.Completed: detail = "Completed  ·  " + (t.LocalPath ?? ""); detailCol = ColGood; ds = FontStyles.Bold; break;
                    case TransferState.Canceled: detail = "Canceled"; detailCol = ColWarn; ds = FontStyles.Bold; break;
                    default: detail = "Failed: " + t.Error; detailCol = ColBad; ds = FontStyles.Bold; break;
                }
                Text(_content, "TDetail", detail, 14, y + 72, 1410, 20, 12, detailCol, TextAlignmentOptions.MidlineLeft, ds);
                if (!t.IsFinished)
                {
                    string id = t.Id;
                    Button(_content, "Cancel" + i, W - 110, y + 30, 96, 32, "Cancel", ColDanger, ColDanger, ColDanger, ColText, 12, () => { _app.Transfers.Cancel(id); _tasksCacheMs = 0; RefreshTasksCache(true); RebuildTab(); });
                }
                else
                {
                    string st = t.State == TransferState.Completed ? "DONE" : t.State == TransferState.Canceled ? "CANCELED" : "FAILED";
                    Color sc = t.State == TransferState.Completed ? ColGood : t.State == TransferState.Canceled ? ColWarn : ColBad;
                    Text(_content, "State", st, W - 116, y + 33, 102, 26, 14, sc, TextAlignmentOptions.MidlineRight, FontStyles.Bold);
                }
                y += 104;
            }
        }

        // ============================================================ Friends

        private void OnFriendsOpened()
        {
            if (!_friendsFieldsInit)
            {
                SyncFriendsFieldsFromSettings();
                _friendsFieldsInit = true;
            }
        }

        private void SyncFriendsFieldsFromSettings()
        {
            var s = _app.Settings;
            _fRoom = s.RoomCode ?? "";
            _fName = s.DisplayName ?? "";
            _fRelay = s.RelayUrl ?? "";
            _fPort = s.DirectPort.ToString();
            _fSharing = s.EnableSharing;
            _fRelayOn = s.EnableRelay;
            _fFallback = s.EnableRelayFallback;
            _fLan = s.EnableLanDiscovery;
            _fDirectOn = s.EnableDirectTransfers;
        }

        private void ApplyFriendsFields()
        {
            if (!int.TryParse(_fPort?.Trim(), out int port) || port < 1024 || port > 65535)
            {
                _friendsMessage = "Direct port must be between 1024 and 65535.";
                RebuildTab();
                return;
            }
            if (!string.IsNullOrWhiteSpace(_fRelay) && !RelayClient.TryNormalizeUrl(_fRelay, out _))
            {
                _friendsMessage = "Relay URL is invalid. Use http://host:port or leave it blank.";
                RebuildTab();
                return;
            }
            var s = _app.Settings.Clone();
            string oldRoom = s.RoomCode;
            s.RoomCode = _fRoom; s.DisplayName = _fName; s.RelayUrl = _fRelay; s.DirectPort = port;
            s.EnableSharing = _fSharing; s.EnableRelay = _fRelayOn; s.EnableRelayFallback = _fFallback;
            s.EnableLanDiscovery = _fLan; s.EnableDirectTransfers = _fDirectOn;
            var saved = _app.Plugin.SaveSettings(s);
            if (!string.Equals(oldRoom, saved.RoomCode, StringComparison.OrdinalIgnoreCase)) _peerSelectedId = null;
            SyncFriendsFieldsFromSettings();
            _friendsMessage = string.IsNullOrEmpty(saved.RoomCode) ? "Saved. Enter a room code, or add a direct friend below." : "Applied room \"" + saved.RoomCode + "\". Waiting for friends...";
            RebuildTab();
        }

        private void BuildFriendsTab()
        {
            float W = VW - 48;
            // -------- top bar
            Rect(_content, "TopCard", 0, 0, W, 112, ColCard, false);
            Text(_content, "FriendsTitle", "Friends", 14, 8, 96, 36, 22, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "RoomLbl", "Room", 112, 8, 52, 36, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "RoomInput", 164, 10, 184, 34, _fRoom, "room code", 32, v => _fRoom = v);
            Button(_content, "JoinBtn", 356, 10, 132, 34, "Apply & Join", ColAccent, Color.white, Color.white, ColDarkText, 14, ApplyFriendsFields);
            Button(_content, "RefreshBtn", 496, 10, 88, 34, "Refresh", ColButton, ColButtonHover, ColButton, ColBody, 14, () =>
            {
                _app.Peers.TriggerSync();
                _friendsMessage = "Refreshing friends...";
                RebuildTab();
            });
            Text(_content, "MpStatus", _app.GameOnline ? "● Clone Hero online lobby detected" : "Open ChartLink in the lobby (F7) and share this room code", 602, 8, 930, 36, 15, _app.GameOnline ? ColGood : ColSub, TextAlignmentOptions.MidlineLeft, _app.GameOnline ? FontStyles.Bold : FontStyles.Normal);

            bool relayOn = _app.Peers.RelayOnline;
            Text(_content, "RelayStatus", (relayOn ? "● " : "○ ") + _app.Peers.RelayStatus, 14, 50, 430, 24, 14, relayOn ? ColGood : ColSub, TextAlignmentOptions.MidlineLeft, relayOn ? FontStyles.Bold : FontStyles.Normal);
            Text(_content, "OnlineCount", "Friends online: " + _app.Peers.OnlinePeerCount(), 452, 50, 180, 24, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "PortStatus", "Direct port: " + (_app.Peers.DirectPort > 0 ? _app.Peers.DirectPort.ToString() : "off"), 642, 50, 170, 24, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "FriendsMsg", _friendsMessage, 860, 50, 672, 24, 14, ColGood, TextAlignmentOptions.MidlineRight, FontStyles.Bold);
            Text(_content, "FriendsHelp", "Everyone opens ChartLink with F7 in the same Clone Hero lobby, enters the same room, then downloads the songs they are missing. Direct transfer is tried first; the relay is the fallback.", 14, 80, 1520, 22, 12, ColSmall, TextAlignmentOptions.MidlineLeft);

            // -------- left peer list
            Rect(_content, "LeftPanel", 0, 122, 340, 636, ColCardAlt, false);
            Text(_content, "InRoom", "In this room", 14, 132, 120, 26, 15, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "ShareCount", _app.Library.Count.ToString("N0") + " songs shared by you", 100, 132, 226, 26, 12, ColSmall, TextAlignmentOptions.MidlineRight);

            var peers = _app.Peers.GetPeers();
            if (_peerSelectedId != null && peers.All(p => p.Info.PeerId != _peerSelectedId)) _peerSelectedId = null;
            var now = DateTime.UtcNow;
            if (peers.Count == 0)
            {
                Text(_content, "NoFriendsBig", "No friends here yet", 12, 190, 316, 30, 19, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "NoFriendsSmall", "Same room + relay, same LAN, or add a friend's address below.", 30, 226, 280, 54, 13, ColSmall, TextAlignmentOptions.Center, FontStyles.Normal, true);
            }
            else
            {
                float py = 164;
                int shown = 0;
                foreach (var p in peers)
                {
                    if (shown >= 6) break;
                    bool selected = p.Info.PeerId == _peerSelectedId;
                    bool online = p.IsOnline(now);
                    Rect(_content, "PeerBg" + shown, 8, py, 324, 60, selected ? ColCardSel : ColCard, false);
                    var peer = p;
                    var hit = Rect(_content, "PeerHit" + shown, 8, py, 324, 60, new Color(0, 0, 0, 0), true);
                    var btn = hit.gameObject.AddComponent<Button>();
                    btn.transition = Selectable.Transition.None;
                    btn.onClick.AddListener((UnityAction)(() =>
                    {
                        _peerSelectedId = peer.Info.PeerId;
                        _peerQuery = "";
                        _peerPage = 1;
                        _peerMissingOnly = true;
                        try { if (_eventSystem != null) _eventSystem.SetSelectedGameObject(null); } catch { }
                        RebuildTab();
                    }));
                    Text(_content, "PeerName" + shown, string.IsNullOrWhiteSpace(p.Info.Name) ? "Friend" : p.Info.Name, 20, py + 5, 294, 24, 15, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
                    string psub = (p.Library != null ? p.Library.Items.Count.ToString("N0") : p.Info.Count.ToString("N0")) + " songs  ·  " + p.SourceLabel(now);
                    Text(_content, "PeerSub" + shown, psub, 20, py + 30, 286, 20, 12, online ? ColSub : ColSmall, TextAlignmentOptions.MidlineLeft);
                    Rect(_content, "PeerDot" + shown, 316, py + 12, 9, 9, online ? ColAccent : ColPillGrey, false);
                    py += 66;
                    shown++;
                }
                if (peers.Count > 6) Text(_content, "MorePeers", "+" + (peers.Count - 6) + " more friends in this room", 12, py, 316, 20, 12, ColSmall, TextAlignmentOptions.Center);
            }

            // manual direct friend controls (bottom of left panel)
            var selectedPeer = peers.FirstOrDefault(p => p.Info.PeerId == _peerSelectedId);
            bool manualSel = selectedPeer != null && selectedPeer.Manual;
            float my = manualSel ? 500 : 528;
            Text(_content, "ManualLbl", "Add direct friend (host:port)", 14, my, 312, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Input(_content, "ManualInput", 14, my + 22, 232, 34, _fManual, "192.168.1.20:14244", 80, v => _fManual = v);
            Button(_content, "AddBtn", 252, my + 22, 74, 34, "Add", ColAccent, Color.white, Color.white, ColDarkText, 13, AddManualFriendClicked);
            if (manualSel)
            {
                var peer = selectedPeer;
                Button(_content, "RemoveBtn", 14, my + 62, 312, 28, "Remove direct friend", ColDanger, ColDanger, ColDanger, ColText, 12, () =>
                {
                    _app.Peers.RemoveManualPeer(peer.Info.PeerId);
                    _peerSelectedId = null;
                    _friendsMessage = "Direct friend removed.";
                    var remaining = _app.Settings.Clone();
                    remaining.ManualPeers = new List<string>(_app.Peers.Options.ManualPeers);
                    _app.Plugin.SaveSettings(remaining);
                    RebuildTab();
                });
            }

            // -------- right panel
            float rx = 354, rw = W - 354;
            Rect(_content, "RightPanel", rx, 122, rw, 636, ColCardAlt, false);
            if (selectedPeer == null)
            {
                Text(_content, "PickBig", "Pick a friend to see the songs you are missing", rx + 40, 350, rw - 80, 34, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "PickSmall", "They keep their files — ChartLink transfers only the songs you choose, directly when possible or through the relay.", rx + 100, 392, rw - 200, 50, 14, ColSmall, TextAlignmentOptions.Center, FontStyles.Normal, true);
                return;
            }
            string name = string.IsNullOrWhiteSpace(selectedPeer.Info.Name) ? "Friend" : selectedPeer.Info.Name;
            BuildPeerLibrary(selectedPeer, name, rx, rw);
        }

        private void BuildPeerLibrary(PeerView peer, string name, float rx, float rw)
        {
            Text(_content, "PeerLibTitle", name + "'s library", rx + 16, 130, 340, 36, 22, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            if (peer.Library == null)
            {
                if (!string.IsNullOrEmpty(peer.LibraryError))
                {
                    Text(_content, "LibErrBig", "Could not load this library", rx + 40, 300, rw - 80, 34, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                    Text(_content, "LibErr", peer.LibraryError, rx + 100, 344, rw - 200, 44, 14, ColBad, TextAlignmentOptions.Center, FontStyles.Bold, true);
                    string pid = peer.Info.PeerId;
                    Button(_content, "RetryBtn", rx + rw / 2 - 55, 404, 110, 36, "Retry", ColAccent, Color.white, Color.white, ColDarkText, 14, () => { _app.Peers.RetryLibraryFetch(pid); RebuildTab(); });
                }
                else
                {
                    Text(_content, "LibLoadBig", "Loading " + name + "'s song list...", rx + 40, 300, rw - 80, 34, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                    Text(_content, "LibLoadSmall", peer.Info.Count.ToString("N0") + " songs announced. This can take a few seconds for large libraries.", rx + 100, 344, rw - 200, 30, 14, ColSmall, TextAlignmentOptions.Center);
                }
                return;
            }

            var lib = peer.Library;
            var mine = _app.Library;
            _peerFiltered = lib.Filter(_peerQuery, _peerMissingOnly, mine);
            int missing = lib.GetMissing(mine).Count;
            Text(_content, "LibCounts", "  ·  " + lib.Items.Count.ToString("N0") + " songs  ·  " + missing.ToString("N0") + " missing", rx + 326, 130, 420, 36, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "FindLbl", "Find", rx + 748, 130, 36, 34, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Input(_content, "PeerSearch", rx + 788, 132, 200, 32, _peerQuery, "filter songs...", 60, v => { _peerQuery = v; _peerPage = 1; });
            Button(_content, "MissingToggle", rx + 996, 132, 184, 32, _peerMissingOnly ? "Missing only: ON" : "Missing only: OFF",
                _peerMissingOnly ? ColAccent : ColButton, _peerMissingOnly ? Color.white : ColButtonHover, ColButton, _peerMissingOnly ? ColDarkText : ColBody, 13, () =>
                {
                    _peerMissingOnly = !_peerMissingOnly;
                    _peerPage = 1;
                    try { if (_eventSystem != null) _eventSystem.SetSelectedGameObject(null); } catch { }
                    RebuildTab();
                });

            if (lib.Items.Count == 0)
            {
                Text(_content, "NoSongsBig", name + " is not sharing any playable songs yet.", rx + 40, 350, rw - 80, 34, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                return;
            }
            if (_peerFiltered.Count == 0)
            {
                string big = _peerMissingOnly && string.IsNullOrWhiteSpace(_peerQuery) ? "You already have every song " + name + " is sharing." : "No songs match that filter.";
                string small = _peerMissingOnly ? "Turn Missing only off to browse their whole library." : "Try a different search, or clear the search box.";
                Text(_content, "PeerEmptyBig", big, rx + 40, 330, rw - 80, 34, 21, ColSub, TextAlignmentOptions.Center, FontStyles.Bold);
                Text(_content, "PeerEmptySmall", small, rx + 40, 372, rw - 80, 28, 14, ColSmall, TextAlignmentOptions.Center);
                return;
            }

            int totalPages = Math.Max(1, (_peerFiltered.Count + PeerPageSize - 1) / PeerPageSize);
            if (_peerPage > totalPages) _peerPage = totalPages;
            if (_peerPage < 1) _peerPage = 1;
            int from = (_peerPage - 1) * PeerPageSize;
            int to = Math.Min(_peerFiltered.Count, from + PeerPageSize);
            Text(_content, "Showing", "Showing " + (from + 1) + "–" + to + " of " + _peerFiltered.Count.ToString("N0") + (_peerMissingOnly ? " missing songs" : " songs"), rx + 16, 174, 520, 28, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            if (_peerPage > 1) Button(_content, "PPeerPrev", rx + 930, 172, 76, 28, "‹ Prev", ColButton, ColButtonHover, ColButton, ColBody, 12, () => { _peerPage--; RebuildTab(); });
            else Button(_content, "PPeerPrev", rx + 930, 172, 76, 28, "‹ Prev", ColButtonDisabled, ColButtonDisabled, ColButtonDisabled, ColSmall, 12, null);
            Text(_content, "PageLbl", "Page " + _peerPage + " / " + totalPages, rx + 1012, 172, 90, 28, 12, ColSmall, TextAlignmentOptions.Center);
            if (_peerPage < totalPages) Button(_content, "PPeerNext", rx + 1108, 172, 76, 28, "Next ›", ColButton, ColButtonHover, ColButton, ColBody, 12, () => { _peerPage++; RebuildTab(); });
            else Button(_content, "PPeerNext", rx + 1108, 172, 76, 28, "Next ›", ColButtonDisabled, ColButtonDisabled, ColButtonDisabled, ColSmall, 12, null);

            float py = 212;
            for (int i = from; i < to; i++)
            {
                var song = _peerFiltered[i];
                bool have = mine.ContainsId(song.Id);
                Rect(_content, "Song" + i, rx + 12, py, rw - 24, 72, i % 2 == from % 2 ? ColCard : ColCardAlt, false);
                Text(_content, "SongTitle" + i, song.Title, rx + 28, py + 6, rw - 220, 26, 17, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
                string sub = (string.IsNullOrWhiteSpace(song.Artist) ? "" : song.Artist + "  ·  ") +
                             (string.IsNullOrWhiteSpace(song.Charter) ? "" : "charter: " + song.Charter + "  ·  ") +
                             FormatUtil.Duration(song.DurationMs) + "  ·  " + FormatUtil.Bytes(song.Size) + (song.Kind == "folder" ? "  ·  folder (.zip)" : "  ·  .sng");
                Text(_content, "SongSub" + i, sub, rx + 28, py + 34, rw - 220, 20, 12, ColSub, TextAlignmentOptions.MidlineLeft);
                float bx = rx + rw - 160;
                if (_app.IsFriendDownloading(song.Id, out double frac))
                {
                    Text(_content, "FdPct", "Downloading " + (frac > 0 ? Mathf.RoundToInt((float)frac * 100) + "%" : "…"), bx, py + 14, 140, 20, 13, ColGood, TextAlignmentOptions.Center, FontStyles.Bold);
                    Progress(_content, bx + 4, py + 38, 132, 10, (float)frac, ColAccent);
                }
                else if (have)
                {
                    Text(_content, "Have", "HAVE", bx, py + 22, 140, 28, 15, ColGood, TextAlignmentOptions.Center, FontStyles.Bold);
                }
                else
                {
                    var peerRef = peer; var songRef = song;
                    Button(_content, "PeerDl" + i, bx + 4, py + 19, 132, 34, "Download", ColAccent, Color.white, Color.white, ColDarkText, 14, () =>
                    {
                        _app.StartFriendDownload(peerRef, songRef);
                        _friendsMessage = "Downloading \"" + songRef.DisplayName + "\" from " + peerRef.Info.Name + "...";
                        RebuildTab();
                    });
                }
                py += 76;
            }
        }

        private void AddManualFriendClicked()
        {
            string addr = (_fManual ?? "").Trim();
            if (addr.Length == 0) { _friendsMessage = "Enter host:port, for example 192.168.1.20:14244."; RebuildTab(); return; }
            var before = new HashSet<string>(_app.Peers.GetPeers().Select(p => p.Info.PeerId));
            _friendsMessage = "Looking for a ChartLink friend at " + addr + "...";
            RebuildTab();
            Task.Run(async () =>
            {
                string err = await _app.Peers.AddManualPeerAsync(addr).ConfigureAwait(false);
                _app.RunOnMain(() =>
                {
                    if (err != null) { _friendsMessage = err; _dirty = true; return; }
                    _fManual = "";
                    _friendsMessage = "Direct friend added.";
                    var added = _app.Peers.GetPeers().FirstOrDefault(p => p.Manual && !before.Contains(p.Info.PeerId))
                                ?? _app.Peers.GetPeers().FirstOrDefault(p => p.Manual);
                    if (added != null) { _peerSelectedId = added.Info.PeerId; _peerQuery = ""; _peerPage = 1; }
                    var s = _app.Settings.Clone();
                    s.ManualPeers = new List<string>(_app.Peers.Options.ManualPeers);
                    _app.Plugin.SaveSettings(s);
                    _dirty = true;
                });
            });
        }

        // ============================================================ Settings

        private void OnSettingsOpened()
        {
            SyncSettingsFields();
        }

        private void SyncSettingsFields()
        {
            var s = _app.Settings;
            _sName = s.DisplayName ?? ""; _sHotkey = s.Hotkey ?? "F7"; _sRelay = s.RelayUrl ?? ""; _sRoom = s.RoomCode ?? "";
            _sPort = s.DirectPort.ToString(); _sInstall = s.InstallFolderOverride ?? "";
            _sSharing = s.EnableSharing; _sRelayOn = s.EnableRelay; _sFallback = s.EnableRelayFallback; _sLan = s.EnableLanDiscovery; _sDirectOn = s.EnableDirectTransfers;
        }

        private void ToggleRow(Transform parent, string name, float x, float y, float w, string label, string note, bool value, Action<bool> setter)
        {
            Text(parent, name + "Lbl", label, x + 14, y, 230, 32, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Button(parent, name + "Btn", x + 252, y + 1, 64, 30, value ? "ON" : "OFF", value ? ColAccent : ColButton, value ? Color.white : ColButtonHover, ColButton,
                value ? ColDarkText : ColBody, 12, () =>
                {
                    setter(!value);
                    try { if (_eventSystem != null) _eventSystem.SetSelectedGameObject(null); } catch { }
                    RebuildTab();
                });
            Text(parent, name + "Note", note, x + 332, y, w - 346, 32, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
        }

        private void SaveSettingsClicked()
        {
            if (!string.IsNullOrWhiteSpace(_sHotkey) && !Enum.TryParse<UnityEngine.KeyCode>(_sHotkey.Trim(), true, out _))
            {
                _settingsMessage = "Hotkey is not a key name (try F7, F8, F9 or Insert).";
                RebuildTab();
                return;
            }
            if (!int.TryParse(_sPort?.Trim(), out int port) || port < 1024 || port > 65535)
            {
                _settingsMessage = "Direct port must be between 1024 and 65535.";
                RebuildTab();
                return;
            }
            if (!string.IsNullOrWhiteSpace(_sRelay) && !RelayClient.TryNormalizeUrl(_sRelay, out _))
            {
                _settingsMessage = "Relay URL must start with http:// or https:// (or leave it blank).";
                RebuildTab();
                return;
            }
            var s = new AppSettings
            {
                Hotkey = _sHotkey, DisplayName = _sName, RoomCode = _sRoom, RelayUrl = _sRelay, InstallFolderOverride = _sInstall, DirectPort = port,
                EnableSharing = _sSharing, EnableRelay = _sRelayOn, EnableRelayFallback = _sFallback, EnableLanDiscovery = _sLan, EnableDirectTransfers = _sDirectOn,
                ManualPeers = new List<string>(_app.Settings.ManualPeers ?? new List<string>()),
            };
            _app.Plugin.SaveSettings(s);
            SyncSettingsFields();
            _friendsFieldsInit = false;
            _peerSelectedId = null;
            _settingsMessage = "Saved and applied.";
            RebuildTab();
        }

        private void BuildSettingsTab()
        {
            float W = VW - 48;
            Text(_content, "SettingsTitle", "Settings", 0, 0, 130, 40, 22, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "SettingsPath", "Saved to BepInEx\\config\\io.github.lvmino97.chartlink.cfg", 140, 0, 600, 40, 14, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "SettingsMsg", _settingsMessage, 760, 0, 610, 40, 14, ColGood, TextAlignmentOptions.MidlineRight, FontStyles.Bold);
            Button(_content, "SaveTop", W - 160, 2, 160, 36, "Save & Apply", ColAccent, Color.white, Color.white, ColDarkText, 15, SaveSettingsClicked);

            // -------- left column
            float lx = 0, lw = 760;
            Rect(_content, "ProfileCard", lx, 50, lw, 128, ColCard, false);
            Text(_content, "ProfileHdr", "PROFILE", lx + 14, 58, 300, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "DNameLbl", "Display name", lx + 14, 82, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "DNameInput", lx + 132, 82, 280, 34, _sName, "name friends see", 32, v => _sName = v);
            Text(_content, "DNameNote", "Shown to friends in your room.", lx + 424, 82, 322, 34, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Text(_content, "HotkeyLbl", "Overlay hotkey", lx + 14, 124, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "HotkeyInput", lx + 132, 124, 120, 34, _sHotkey, "F7", 16, v => _sHotkey = v);
            Text(_content, "HotkeyNote", "Example: F7. In-game keyboard hotkeys are polled directly, so changes apply immediately.", lx + 264, 124, 482, 34, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Normal, true);

            Rect(_content, "SharingCard", lx, 190, lw, 392, ColCard, false);
            Text(_content, "SharingHdr", "FRIEND SHARING", lx + 14, 198, 300, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            ToggleRow(_content, "Sharing", lx, 222, lw, "Enable friend sharing", "Serve your catalog and songs to friends; files are sent only when requested.", _sSharing, v => _sSharing = v);
            ToggleRow(_content, "RelayOn", lx, 256, lw, "Use relay", "Find friends in the same room and tunnel transfers when direct fails.", _sRelayOn, v => _sRelayOn = v);
            ToggleRow(_content, "Fallback", lx, 290, lw, "Relay fallback", "Use the relay only when a direct transfer fails or direct is off.", _sFallback, v => _sFallback = v);
            ToggleRow(_content, "Lan", lx, 324, lw, "LAN discovery", "Meet friends on the same network without a relay (UDP broadcast 14245).", _sLan, v => _sLan = v);
            ToggleRow(_content, "DirectOn", lx, 358, lw, "Direct transfers", "Try direct TCP first. Turn off for relay-only mode.", _sDirectOn, v => _sDirectOn = v);
            Text(_content, "RelayUrlLbl", "Relay URL", lx + 14, 394, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "RelayInput", lx + 132, 394, 440, 34, _sRelay, "http://192.168.1.10:8765", 200, v => _sRelay = v);
            Text(_content, "RelayUrlNote", "Run relay\\relay.py on a reachable PC and use that URL. Blank = LAN/direct only.", lx + 14, 432, lw - 28, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Text(_content, "RoomLbl2", "Room code", lx + 14, 464, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "RoomInput2", lx + 132, 464, 200, 34, _sRoom, "friday-band", 32, v => _sRoom = v);
            Text(_content, "RoomNote", "Letters, digits, - and _  ·  everyone in the lobby uses the same code.", lx + 348, 464, 398, 34, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Text(_content, "PortLbl", "Direct port", lx + 14, 508, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            Input(_content, "PortInput", lx + 132, 508, 110, 34, _sPort, "14244", 5, v => _sPort = v);
            Text(_content, "PortNote", "TCP 14244 by default (14244–14253 tried). Allow Clone Hero through Windows Firewall for LAN direct sharing.", lx + 258, 504, 488, 40, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Normal, true);

            Rect(_content, "HowCard", lx, 590, lw, 160, ColCard, false);
            Text(_content, "HowHdr", "HOW IT WORKS", lx + 14, 596, 300, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "How1", "•  Discover searches Chorus Encore (enchor.us), installs .sng charts into your songs folder, then runs Scan Songs.", lx + 14, 618, lw - 28, 22, 12, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "How2", "•  Every player needs ChartLink. Open F7 in the lobby, join the same room, pick a friend and download missing songs.", lx + 14, 642, lw - 28, 22, 12, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "How3", "•  Direct transfer is tried first; the relay tunnels when it fails. Every file is SHA-256 verified before it appears.", lx + 14, 666, lw - 28, 22, 12, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "How4", "•  ChartLink stays closed while a song plays. Press the overlay hotkey in menus or the multiplayer lobby to toggle it.", lx + 14, 690, lw - 28, 22, 12, ColSub, TextAlignmentOptions.MidlineLeft);

            // -------- right column
            float rx = 776, rw = W - 776;
            Rect(_content, "LibraryCard", rx, 50, rw, 300, ColCard, false);
            Text(_content, "LibHdr", "SONG LIBRARY", rx + 14, 58, 300, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            Text(_content, "InstallLbl", "Install folder", rx + 14, 86, 116, 34, 15, ColBody, TextAlignmentOptions.MidlineLeft);
            var inst = Input(_content, "InstallInput", rx + 132, 86, 462, 34, _sInstall, "default: <songs folder>\\ChartLink", 260, v => _sInstall = v);
            _installInput = inst.input;
            Button(_content, "DefaultBtn", rx + 602, 86, 104, 34, "Use default", ColButton, ColButtonHover, ColButton, ColBody, 13, () =>
            {
                _sInstall = "";
                if (_installInput != null) _installInput.text = "";
                _settingsMessage = "Install folder reset to default — press Save & Apply.";
                RebuildTab();
            });
            Text(_content, "CurrentInstall", "Current install folder: " + _app.Folders.InstallDir, rx + 14, 126, rw - 28, 22, 13, ColSub, TextAlignmentOptions.MidlineLeft);
            Text(_content, "LibraryStatus", _app.LibraryStatus, rx + 14, 150, rw - 28, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft);
            Button(_content, "SaveBtn", rx + 14, 182, 150, 36, "Save & Apply", ColAccent, Color.white, Color.white, ColDarkText, 15, SaveSettingsClicked);
            Button(_content, "RebuildBtn", rx + 174, 182, 186, 36, "Rebuild library index", ColButton, ColButtonHover, ColButton, ColBody, 14, () =>
            {
                _app.RequestLibraryRebuild();
                _settingsMessage = "Rebuilding song library index...";
                RebuildTab();
            });
            Button(_content, "ResetBtn", rx + 370, 182, 126, 36, "Reset fields", ColButton, ColButtonHover, ColButton, ColBody, 14, () =>
            {
                SyncSettingsFields();
                _settingsMessage = "Fields reset to saved values.";
                RebuildTab();
            });
            Text(_content, "LibNote1", "Charts download into the install folder and ChartLink calls Clone Hero's Scan Songs automatically.", rx + 14, 230, rw - 28, 26, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Normal, true);
            Text(_content, "LibNote2", "Friend sharing indexes every .sng and unpacked song folder in your configured Clone Hero song paths.", rx + 14, 258, rw - 28, 26, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Normal, true);
            Text(_content, "LibStats", _app.Library.Count.ToString("N0") + " songs indexed  ·  revision " + _app.Library.Revision + "  ·  " + _app.Folders.LibraryRoots.Count + " song root(s)", rx + 14, 286, rw - 28, 22, 12, ColSub, TextAlignmentOptions.MidlineLeft);

            Rect(_content, "HelpCard", rx, 364, rw, 386, ColCard, false);
            Text(_content, "HelpHdr", "QUICK HELP", rx + 14, 372, 300, 20, 12, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
            string[] tips =
            {
                "1. Discover: press F7, search Chorus Encore and press Download .sng. The chart installs and Clone Hero is rescanned.",
                "2. Friend sharing: both players need ChartLink. Open F7 → Friends, enter the same room + relay URL, then Apply & Join.",
                "3. Pick a friend, keep Missing only on, press Download. Direct TCP is tried first; the relay tunnels it when direct fails.",
                "4. After a friend download, wait for Scan Songs. If the lobby still hides the song, re-open song select or rejoin the server.",
                "5. Relay host: python relay\\relay.py --host 0.0.0.0 --port 8765  →  Relay URL http://<host>:8765",
                "6. No relay? Same-LAN friends can use LAN discovery (UDP 14245) or add each other directly as host:port (TCP 14244).",
                "7. Privacy: the relay has no accounts or TLS. Use an unguessable room code on a private network. Files are served only on request.",
            };
            float ty = 404;
            foreach (var tip in tips)
            {
                Text(_content, "Tip", tip, rx + 14, ty, rw - 28, 22, 11.5f, ColSub, TextAlignmentOptions.MidlineLeft);
                ty += 45;
            }
        }
    }
}


