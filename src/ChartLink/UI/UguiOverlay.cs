using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ChartLink.Core;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.Events;

namespace ChartLink
{
    public enum OverlayTab { Discover, Downloads, Friends, Settings }

    /// <summary>Retained-mode uGUI overlay (Clone Hero does not use IMGUI, so OnGUI messages are stripped from the IL2CPP build).</summary>
    public sealed partial class UguiOverlay
    {
        private const float VW = 1600f, VH = 900f;
        private const int ChorusPerPage = 7;
        private const int PeerPageSize = 6;
        private const int TaskPageSize = 6;

        private static readonly Color ColPanel = new Color32(14, 20, 32, 250);
        private static readonly Color ColHeader = new Color32(9, 14, 24, 255);
        private static readonly Color ColCard = new Color32(25, 34, 51, 255);
        private static readonly Color ColCardAlt = new Color32(21, 29, 44, 255);
        private static readonly Color ColCardSel = new Color32(28, 58, 76, 255);
        private static readonly Color ColButton = new Color32(39, 53, 79, 255);
        private static readonly Color ColButtonHover = new Color32(54, 75, 112, 255);
        private static readonly Color ColButtonDisabled = new Color32(31, 39, 54, 255);
        private static readonly Color ColAccent = new Color32(45, 214, 123, 255);
        private static readonly Color ColAccentDim = new Color32(25, 92, 62, 255);
        private static readonly Color ColCyan = new Color32(76, 201, 240, 255);
        private static readonly Color ColDanger = new Color32(198, 62, 86, 255);
        private static readonly Color ColInput = new Color32(11, 18, 30, 255);
        private static readonly Color ColProgress = new Color32(8, 12, 20, 255);
        private static readonly Color ColChip = new Color32(35, 49, 73, 255);
        private static readonly Color ColPillGrey = new Color32(44, 55, 74, 255);
        private static readonly Color ColPillAmber = new Color32(104, 76, 24, 255);
        private static readonly Color ColText = new Color32(244, 248, 255, 255);
        private static readonly Color ColBody = new Color32(220, 230, 245, 255);
        private static readonly Color ColSub = new Color32(157, 174, 198, 255);
        private static readonly Color ColSmall = new Color32(133, 149, 172, 255);
        private static readonly Color ColGood = new Color32(76, 224, 138, 255);
        private static readonly Color ColWarn = new Color32(255, 200, 87, 255);
        private static readonly Color ColBad = new Color32(255, 123, 138, 255);
        private static readonly Color ColDarkText = new Color32(7, 21, 14, 255);

        private readonly ChartLinkApp _app;
        private Canvas _canvas;
        private RectTransform _root, _content, _pillRect;
        private TextMeshProUGUI _pillText, _footerLeftText, _footerRightText;
        private readonly Dictionary<OverlayTab, (Image bg, TextMeshProUGUI text)> _tabButtons = new Dictionary<OverlayTab, (Image, TextMeshProUGUI)>();
        private TMP_FontAsset _font;
        private EventSystem _eventSystem;
        private readonly List<EventSystem> _disabledEventSystems = new List<EventSystem>();
        private bool _built;
        private bool _dirty = true;
        private string _lastSignature;
        private OverlayTab _tab = OverlayTab.Discover;

        // persistent UI state
        private string _searchText = "";
        private ChorusSearchResult _searchResult;
        private bool _searching;
        private bool _autoSearched;
        private int _searchSeq;
        private string _discoverMessage = "";
        private int _discoverPage = 1;

        private List<TransferSnapshot> _tasksCache = new List<TransferSnapshot>();
        private long _tasksCacheMs;
        private int _taskPage = 1;

        public UguiOverlay(ChartLinkApp app)
        {
            _app = app;
        }

        public bool IsOpen => _built && _canvas != null && _canvas.gameObject.activeSelf;

        // ============================================================ lifecycle

        public void OnOpened()
        {
            try
            {
                if (!_built) Build();
                if (_canvas == null) return;
                DisableGameEventSystems();
                _canvas.gameObject.SetActive(true);
                if (_eventSystem != null)
                {
                    _eventSystem.gameObject.SetActive(true);
                    _eventSystem.enabled = true;
                }
                SyncFriendsFieldsFromSettings();
                _friendsFieldsInit = true;
                if (!_autoSearched && _searchResult == null && !_searching)
                {
                    _autoSearched = true;
                    StartSearch("", 1);
                }
                _dirty = true;
                RebuildTab();
                RefreshHeader();
            }
            catch (Exception ex) { ChartLinkPlugin.Logger?.LogError("UguiOverlay.OnOpened: " + ex); }
        }

        public void OnClosed()
        {
            try
            {
                if (_canvas != null) _canvas.gameObject.SetActive(false);
                if (_eventSystem != null) _eventSystem.gameObject.SetActive(false);
                RestoreGameEventSystems();
            }
            catch (Exception ex) { ChartLinkPlugin.Logger?.LogWarning("UguiOverlay.OnClosed: " + ex.Message); }
        }

        public void OnDownloadFinished(TransferKind kind)
        {
            _tasksCacheMs = 0;
            _dirty = true;
        }

        /// <summary>Called every frame from App.Tick while the overlay is open.</summary>
        public void Tick()
        {
            if (!IsOpen) return;
            try
            {
                DisableGameEventSystems();
                RefreshHeader();
                RefreshTasksCache();
                bool editing = IsInputFocused();
                string sig = BuildSignature(_tab);
                if ((_dirty || sig != _lastSignature) && !editing)
                {
                    RebuildTab();
                }
                // Clear stale sorted tab badge if needed by updating labels.
                RefreshHeader();
            }
            catch (Exception ex) { ChartLinkPlugin.Logger?.LogError("UguiOverlay.Tick: " + ex); }
        }

        private bool IsInputFocused()
        {
            try
            {
                var sel = _eventSystem != null ? _eventSystem.currentSelectedGameObject : null;
                if (sel == null) return false;
                var tmp = sel.GetComponent<TMP_InputField>();
                return tmp != null;
            }
            catch { return false; }
        }

        private string BuildSignature(OverlayTab tab)
        {
            switch (tab)
            {
                case OverlayTab.Discover:
                    return "d|" + (_searching ? 1 : 0) + "|" + (_searchResult != null ? _searchResult.Page + ":" + _searchResult.Found + ":" + _searchResult.Items.Count : -1) + "|" + _discoverMessage + "|" + _app.Library.Count + "|" + string.Join(",", _app.Transfers.GetTasks().Where(t => t.Kind == TransferKind.ChorusDownload && !t.IsFinished).Select(t => t.ChorusMd5 + ":" + (int)(t.Fraction * 20)));
                case OverlayTab.Downloads:
                {
                    var tasks = _tasksCache;
                    var sb = new System.Text.StringBuilder("t|");
                    sb.Append(_taskPage).Append('|').Append(tasks.Count).Append('|');
                    int from = Math.Max(0, (_taskPage - 1) * TaskPageSize);
                    foreach (var t in tasks.Skip(from).Take(TaskPageSize))
                        sb.Append(t.Id).Append(t.State).Append((int)(t.Fraction * 100)).Append((int)(t.BytesDone / 65536)).Append(';');
                    return sb.ToString();
                }
                case OverlayTab.Friends:
                {
                    var sb = new System.Text.StringBuilder("f|");
                    sb.Append(_app.Peers.RelayStatus).Append('|').Append(_app.Peers.RelayOnline).Append('|').Append(_app.GameOnline).Append('|')
                      .Append(_peerSelectedId).Append('|').Append(_peerPage).Append('|').Append(_peerMissingOnly).Append('|')
                      .Append(_friendsMessage).Append('|').Append(_app.Library.Count).Append('|').Append(_app.Peers.DirectPort).Append('|');
                    var peers = _app.Peers.GetPeers();
                    foreach (var p in peers)
                    {
                        sb.Append(p.Info.PeerId).Append(':').Append(p.Info.Name).Append(':').Append(p.Info.Count).Append(':')
                          .Append(p.Library != null ? p.Library.Items.Count : -1).Append(':').Append(p.LibraryError ?? "").Append(':')
                          .Append(p.SourceLabel(DateTime.UtcNow)).Append(';');
                    }
                    var sel = peers.FirstOrDefault(p => p.Info.PeerId == _peerSelectedId);
                    if (sel?.Library != null)
                    {
                        var fl = sel.Library.Filter(_peerQuery, _peerMissingOnly, _app.Library);
                        sb.Append("|sel:").Append(sel.Library.Revision).Append(':').Append(fl.Count).Append(':').Append(string.Join(",", fl.Take(40).Select(s => s.Id)));
                    }
                    return sb.ToString();
                }
                default:
                    return "s|" + _settingsMessage + "|" + _app.Folders.InstallDir + "|" + _app.LibraryStatus + "|" + _app.Settings.Hotkey;
            }
        }

        // ============================================================ window shell

        private void Build()
        {
            _built = true;
            try
            {
                // Find a font from the game's loaded TMP assets (done on first open, when the menu is loaded).
                try
                {
                    _font = TMP_Settings.defaultFontAsset;
                    if (_font == null)
                    {
                        var any = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
                        if (any != null) foreach (var t in any) if (t != null && t.font != null) { _font = t.font; break; }
                    }
                    ChartLinkPlugin.Logger?.LogInfo("uGUI overlay building (font=" + (_font != null ? _font.name : "null") + ", screen " + Screen.width + "x" + Screen.height + ").");
                }
                catch (Exception ex) { ChartLinkPlugin.Logger?.LogWarning("Font lookup failed: " + ex.Message); }

                var rootGo = new GameObject("ChartLinkCanvas");
                UnityEngine.Object.DontDestroyOnLoad(rootGo);
                _canvas = rootGo.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 32000;
                var scaler = rootGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(VW, VH);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;
                rootGo.AddComponent<GraphicRaycaster>();
                _root = rootGo.GetComponent<RectTransform>();
                _root.anchorMin = Vector2.zero; _root.anchorMax = Vector2.one; _root.offsetMin = Vector2.zero; _root.offsetMax = Vector2.zero;

                var esGo = new GameObject("ChartLinkEventSystem");
                UnityEngine.Object.DontDestroyOnLoad(esGo);
                esGo.SetActive(false);
                _eventSystem = esGo.AddComponent<EventSystem>();
                var sim = esGo.AddComponent<StandaloneInputModule>();
                sim.horizontalAxis = "Horizontal"; sim.verticalAxis = "Vertical"; sim.submitButton = "Submit"; sim.cancelButton = "Cancel";

                // Backdrop catches every click so nothing reaches the game menu below.
                Rect(_root, "Backdrop", 0, 0, VW, VH, new Color(0, 0, 0, 190f / 255f), true);
                Rect(_root, "Panel", 0, 0, VW, VH, ColPanel, true);
                Rect(_root, "AccentLine", 0, 0, VW, 4, ColAccent, false);
                Rect(_root, "Header", 0, 4, VW, 82, ColHeader, true);
                Rect(_root, "HeaderLine", 0, 86, VW, 1, ColButton, false);
                Text(_root, "Title", "CHARTLINK", 26, 11, 320, 42, 34, ColText, TextAlignmentOptions.MidlineLeft, FontStyles.Bold);
                Text(_root, "Subtitle", "Chorus Encore downloads  ·  friend-to-friend sharing", 29, 50, 420, 24, 13, ColSub, TextAlignmentOptions.MidlineLeft);

                string[] names = { "Discover", "Downloads", "Friends", "Settings" };
                for (int i = 0; i < names.Length; i++)
                {
                    var tab = (OverlayTab)i;
                    float x = 446 + i * 124;
                    var btn = Button(_root, "Tab" + names[i], x, 25, 118, 40, names[i], ColButtonDisabled, ColButtonHover, ColButton, ColBody, 15, () => SetTab(tab));
                    _tabButtons[tab] = btn;
                }

                _pillRect = Rect(_root, "OnlinePill", 1140, 29, 200, 32, ColPillGrey, false);
                _pillText = Text(_pillRect, "Text", "CLONE HERO · MENU", 0, 0, 200, 32, 12, ColText, TextAlignmentOptions.Center, FontStyles.Bold);

                Button(_root, "Close", VW - 54, 26, 36, 38, "X", ColButton, ColDanger, ColDanger, ColText, 17, () => _app.CloseOverlay());

                _content = Rect(_root, "Content", 24, 98, VW - 48, VH - 140, new Color(0, 0, 0, 0), false);

                Rect(_root, "Footer", 0, VH - 38, VW, 38, ColHeader, false);
                Rect(_root, "FooterLine", 0, VH - 38, VW, 1, ColButton, false);
                _footerLeftText = Text(_root, "FooterLeft", "", 24, VH - 34, 930, 28, 13, ColSub, TextAlignmentOptions.MidlineLeft);
                _footerRightText = Text(_root, "FooterRight", "", VW - 720, VH - 34, 696, 28, 13, ColSub, TextAlignmentOptions.MidlineRight);

                SetLayerRecursive(_canvas.gameObject, 5);
                _canvas.gameObject.SetActive(false);
            }
            catch (Exception ex)
            {
                ChartLinkPlugin.Logger?.LogError("UguiOverlay.Build failed: " + ex);
                _built = false;
            }
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            var t = go.transform;
            for (int i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i).gameObject, layer);
        }

        private void DisableGameEventSystems()
        {
            try
            {
                var all = UnityEngine.Object.FindObjectsOfType<EventSystem>();
                if (all == null) return;
                foreach (var es in all)
                {
                    if (es == null || es == _eventSystem) continue;
                    if (es.enabled)
                    {
                        es.enabled = false;
                        if (!_disabledEventSystems.Contains(es)) _disabledEventSystems.Add(es);
                    }
                }
            }
            catch { }
        }

        private void RestoreGameEventSystems()
        {
            foreach (var es in _disabledEventSystems) { try { if (es != null) es.enabled = true; } catch { } }
            _disabledEventSystems.Clear();
        }

        private void RefreshHeader()
        {
            if (_pillText == null) return;
            bool online = _app.GameOnline;
            _pillRect.GetComponent<Image>().color = online ? ColAccentDim : ColPillGrey;
            _pillText.text = online ? "CLONE HERO · ONLINE MP" : "CLONE HERO · MENU";
            int activeDownloads = 0;
            foreach (var t in _app.Transfers.GetTasks()) if (!t.IsFinished) activeDownloads++;
            foreach (var kv in _tabButtons)
            {
                bool active = kv.Key == _tab;
                kv.Value.bg.color = active ? ColAccent : ColButtonDisabled;
                kv.Value.text.color = active ? ColDarkText : ColBody;
                string label = kv.Key == OverlayTab.Downloads && activeDownloads > 0 ? "Downloads (" + activeDownloads + ")" : kv.Key.ToString();
                kv.Value.text.text = label;
            }
            _footerLeftText.text = _app.StatusMessage ?? "";
            string right = "Library " + _app.Library.Count.ToString("N0") + " songs";
            if (!string.IsNullOrEmpty(_app.Peers.RoomActive)) right += "  ·  room \"" + _app.Peers.RoomActive + "\"  ·  " + _app.Peers.RelayStatus;
            else right += "  ·  " + _app.Peers.RelayStatus;
            _footerRightText.text = right;
        }

        private void SetTab(OverlayTab tab)
        {
            if (_tab == tab) { _dirty = true; return; }
            _tab = tab;
            if (tab == OverlayTab.Friends) OnFriendsOpened();
            if (tab == OverlayTab.Settings) OnSettingsOpened();
            if (tab == OverlayTab.Downloads) _tasksCacheMs = 0;
            _dirty = true;
            RebuildTab();
        }

        private void MarkDirty() => _dirty = true;

        private void RebuildTab()
        {
            if (!IsOpen || _content == null) return;
            try
            {
                ClearChildren(_content);
                RefreshTasksCache();
                switch (_tab)
                {
                    case OverlayTab.Discover: BuildDiscoverTab(); break;
                    case OverlayTab.Downloads: BuildDownloadsTab(); break;
                    case OverlayTab.Friends: BuildFriendsTab(); break;
                    case OverlayTab.Settings: BuildSettingsTab(); break;
                }
                _lastSignature = BuildSignature(_tab);
                _dirty = false;
            }
            catch (Exception ex)
            {
                ChartLinkPlugin.Logger?.LogError("RebuildTab(" + _tab + "): " + ex);
            }
        }

        private void ClearChildren(Transform t)
        {
            for (int i = t.childCount - 1; i >= 0; i--)
            {
                var c = t.GetChild(i).gameObject;
                c.SetActive(false);
                UnityEngine.Object.Destroy(c);
            }
        }

        private void RefreshTasksCache(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && _tasksCacheMs != 0 && now - _tasksCacheMs < 250) return;
            _tasksCacheMs = now;
            try { _tasksCache = _app.Transfers.GetTasks(); } catch { _tasksCache = new List<TransferSnapshot>(); }
        }

        // ============================================================ uGUI factory helpers

        private static RectTransform Rect(Transform parent, string name, float x, float y, float w, float h, Color color, bool raycast)
        {
            var go = new GameObject(name);
            go.layer = 5;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1); rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            if (color.a > 0f || raycast)
            {
                var img = go.AddComponent<Image>();
                img.color = color;
                img.raycastTarget = raycast;
            }
            return rt;
        }

        private static RectTransform Group(Transform parent, string name, float x, float y, float w, float h)
        {
            return Rect(parent, name, x, y, w, h, new Color(0, 0, 0, 0), false);
        }

        private TextMeshProUGUI Text(Transform parent, string name, string text, float x, float y, float w, float h, float size, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.TopLeft, FontStyles style = FontStyles.Normal, bool wrap = false)
        {
            var go = new GameObject(name);
            go.layer = 5;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1); rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            var t = go.AddComponent<TextMeshProUGUI>();
            if (_font != null) t.font = _font;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.fontStyle = style;
            t.richText = false;
            t.enableWordWrapping = wrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            t.text = text ?? "";
            return t;
        }

        private (Image bg, TextMeshProUGUI text) Button(Transform parent, string name, float x, float y, float w, float h, string label,
            Color normal, Color hover, Color pressed, Color textColor, float fontSize, Action onClick)
        {
            var rt = Rect(parent, name, x, y, w, h, normal, true);
            var img = rt.GetComponent<Image>();
            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            var cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = Multiply(hover, normal);
            cb.pressedColor = Multiply(pressed, normal);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(0.65f, 0.65f, 0.65f, 0.6f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.05f;
            btn.colors = cb;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onClick != null) btn.onClick.AddListener((UnityAction)(() => { try { onClick(); } catch (Exception ex) { ChartLinkPlugin.Logger?.LogError("Button '" + name + "': " + ex); } }));
            var txt = Text(rt, "Label", label, 0, 0, w, h, fontSize, textColor, TextAlignmentOptions.Center, FontStyles.Bold);
            return (img, txt);
        }

        private static Color Multiply(Color a, Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, 1f);

        private (TMP_InputField input, Image bg) Input(Transform parent, string name, float x, float y, float w, float h, string initial,
            string placeholder, int characterLimit, Action<string> onChanged)
        {
            var rt = Rect(parent, name, x, y, w, h, ColInput, true);
            var bg = rt.GetComponent<Image>();
            var input = rt.gameObject.AddComponent<TMP_InputField>();
            var viewport = Rect(rt, "Viewport", 0, 0, w, h, new Color(0, 0, 0, 0), false);
            viewport.offsetMin = new Vector2(10, 5); viewport.offsetMax = new Vector2(-10, -5);
            viewport.anchorMin = Vector2.zero; viewport.anchorMax = Vector2.one; viewport.pivot = new Vector2(0.5f, 0.5f);
            viewport.anchoredPosition = Vector2.zero; viewport.sizeDelta = new Vector2(-20, -10);
            var mask = viewport.gameObject.AddComponent<RectMask2D>();
            mask.padding = Vector4.zero;

            var textT = Text(viewport, "Text", "", 0, 0, w - 20, h - 10, 15, ColText, TextAlignmentOptions.MidlineLeft);
            textT.enableWordWrapping = false;
            var phT = Text(viewport, "Placeholder", placeholder ?? "", 0, 0, w - 20, h - 10, 15, ColSmall, TextAlignmentOptions.MidlineLeft, FontStyles.Italic);
            input.textViewport = viewport;
            input.textComponent = textT;
            input.placeholder = phT;
            input.targetGraphic = bg;
            input.fontAsset = _font;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.contentType = TMP_InputField.ContentType.Standard;
            input.characterLimit = characterLimit;
            input.richText = false;
            input.restoreOriginalTextOnEscape = false;
            input.text = initial ?? "";
            if (onChanged != null) input.onValueChanged.AddListener((UnityAction<string>)(v => { try { onChanged(v ?? ""); } catch { } }));
            return (input, bg);
        }

        private static void Progress(Transform parent, float x, float y, float w, float h, float fraction, Color fill)
        {
            Rect(parent, "ProgressBg", x, y, w, h, ColProgress, false);
            float fw = Mathf.Max(2f, w * Mathf.Clamp01(fraction));
            if (fraction > 0f) Rect(parent, "ProgressFill", x, y, fw, h, fill, false);
        }

        private static void Chip(Transform parent, string text, float x, float y, float w, float h, float fontSize = 11)
        {
            Rect(parent, "Chip", x, y, w, h, ColChip, false);
            // Label is added by caller because it needs the overlay font; this helper is unused for now.
        }
    }
}

