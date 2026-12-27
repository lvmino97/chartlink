using System;
using System.IO;
using System.Linq;
using ChartLink.Core;
using UnityEngine;

namespace ChartLink
{
    public sealed partial class UguiOverlay
    {
        internal void TestSetTab(OverlayTab tab)
        {
            SetTab(tab);
        }

        internal void TestSearch(string query)
        {
            _searchText = query ?? "";
            if (!IsOpen) return;
            SetTab(OverlayTab.Discover);
            StartSearch(_searchText, 1);
            _dirty = true;
        }

        internal bool TestDownloadFirstChorus()
        {
            var chart = _searchResult?.Items?.FirstOrDefault();
            if (chart == null) return false;
            _app.StartChorusDownload(chart);
            _discoverMessage = "";
            _dirty = true;
            return true;
        }

        internal void TestJoinRoom(string relayUrl, string room, string name)
        {
            var s = _app.Settings.Clone();
            if (!string.IsNullOrWhiteSpace(relayUrl)) { s.RelayUrl = relayUrl; s.EnableRelay = true; }
            if (!string.IsNullOrWhiteSpace(room)) s.RoomCode = room;
            if (!string.IsNullOrWhiteSpace(name)) s.DisplayName = name;
            s.EnableSharing = true;
            s.EnableRelayFallback = true;
            s.EnableLanDiscovery = true;
            s.EnableDirectTransfers = true;
            _app.Plugin.SaveSettings(s);
            SyncFriendsFieldsFromSettings();
            _friendsFieldsInit = true;
            _peerSelectedId = null;
            _peerQuery = "";
            _peerMissingOnly = true;
            _friendsMessage = "";
            _dirty = true;
        }

        internal bool TestSelectPeer(string namePart)
        {
            var peers = _app.Peers.GetPeers();
            var p = peers.FirstOrDefault(x => (x.Info.Name ?? "").IndexOf(namePart ?? "", StringComparison.OrdinalIgnoreCase) >= 0 || (x.Info.PeerId ?? "").IndexOf(namePart ?? "", StringComparison.OrdinalIgnoreCase) >= 0);
            if (p == null) return false;
            _peerSelectedId = p.Info.PeerId;
            _peerQuery = "";
            _peerPage = 1;
            _peerMissingOnly = true;
            _dirty = true;
            return true;
        }

        internal void TestPeerSearch(string query)
        {
            _peerQuery = query ?? "";
            _peerPage = 1;
            _dirty = true;
        }

        internal void TestSetMissing(bool missingOnly)
        {
            _peerMissingOnly = missingOnly;
            _peerPage = 1;
            _dirty = true;
        }

        /// <summary>Test-only: renders the active uGUI canvas through a camera into a PNG (works headless when ScreenCapture is black).</summary>
        internal bool TestCaptureToPng(string path, int width = 1600, int height = 900)
        {
            if (!IsOpen || _canvas == null) return false;
            GameObject camGo = null;
            RenderTexture rt = null;
            Texture2D tex = null;
            var prevMode = _canvas.renderMode;
            var prevCam = _canvas.worldCamera;
            var prevPlane = _canvas.planeDistance;
            var prevOrder = _canvas.sortingOrder;
            try
            {
                camGo = new GameObject("ChartLinkCaptureCam");
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.04f, 0.06f, 0.10f, 1f);
                cam.cullingMask = 1 << 5;
                cam.orthographic = true;
                cam.orthographicSize = height / 2f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.transform.position = new Vector3(0, 0, -10f);
                camGo.transform.position = new Vector3(0, 0, -10f);
                rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cam.targetTexture = rt;

                _canvas.renderMode = RenderMode.ScreenSpaceCamera;
                _canvas.worldCamera = cam;
                _canvas.planeDistance = 10f;
                _canvas.sortingOrder = 32000;
                Canvas.ForceUpdateCanvases();
                cam.Render();

                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                var png = ImageConversion.EncodeToPNG(tex);
                if (png == null || png.Length == 0) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, png);
                return true;
            }
            catch (Exception ex)
            {
                ChartLinkPlugin.Logger?.LogWarning("TestCaptureToPng failed: " + ex);
                return false;
            }
            finally
            {
                try
                {
                    _canvas.renderMode = prevMode;
                    _canvas.worldCamera = prevCam;
                    _canvas.planeDistance = prevPlane;
                    _canvas.sortingOrder = prevOrder;
                    RenderTexture.active = null;
                    if (tex != null) UnityEngine.Object.Destroy(tex);
                    if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                    if (camGo != null) UnityEngine.Object.Destroy(camGo);
                }
                catch { }
            }
        }

        internal bool TestDownloadFirstPeerSong()
        {
            var peers = _app.Peers.GetPeers();
            var peer = peers.FirstOrDefault(p => p.Info.PeerId == _peerSelectedId);
            if (peer?.Library == null) return false;
            _peerFiltered = peer.Library.Filter(_peerQuery, _peerMissingOnly, _app.Library);
            var song = _peerFiltered.FirstOrDefault(s => !_app.Library.ContainsId(s.Id) && !_app.IsFriendDownloading(s.Id, out _));
            if (song == null) return false;
            _app.StartFriendDownload(peer, song);
            _friendsMessage = "Downloading \"" + song.DisplayName + "\" from " + peer.Info.Name + "...";
            _dirty = true;
            return true;
        }
    }
}
