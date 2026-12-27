using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace ChartLink
{
    public sealed class AppSettings
    {
        public string Hotkey { get; set; } = "F7";
        public string DisplayName { get; set; } = "";
        public string RoomCode { get; set; } = "";
        public string RelayUrl { get; set; } = "";
        public string InstallFolderOverride { get; set; } = "";
        public int DirectPort { get; set; } = 14244;
        public bool EnableSharing { get; set; } = true;
        public bool EnableRelay { get; set; } = true;
        public bool EnableRelayFallback { get; set; } = true;
        public bool EnableLanDiscovery { get; set; } = true;
        public bool EnableDirectTransfers { get; set; } = true;
        public List<string> ManualPeers { get; set; } = new List<string>();

        public AppSettings Clone()
        {
            var c = (AppSettings)MemberwiseClone();
            c.ManualPeers = ManualPeers == null ? new List<string>() : new List<string>(ManualPeers);
            return c;
        }
    }

    [BepInPlugin(Guid, PluginName, Version)]
    public class ChartLinkPlugin : BasePlugin
    {
        public const string Guid = "io.github.lvmino97.chartlink";
        public const string PluginName = "ChartLink";
        public const string Version = "1.0.0";

        public static ChartLinkPlugin Instance;
        public static ChartLinkApp App;
        public static ManualLogSource Logger;

        private ConfigEntry<string> _hotkey, _displayName, _roomCode, _relayUrl, _installOverride, _manualPeers;
        private ConfigEntry<int> _directPort;
        private ConfigEntry<bool> _enableSharing, _enableRelay, _enableRelayFallback, _enableLan, _enableDirect;
        private Harmony _harmony;
        private bool _inputBlocked;

        public void TryInstallInputBlock()
        {
            if (_inputBlocked || _harmony == null) return;
            _inputBlocked = GameBridge.InstallInputBlock(_harmony, Log) > 0;
        }

        public override void Load()
        {
            Instance = this;
            Logger = Log;
            try
            {
                Log.LogInfo("ChartLink " + Version + " loading...");
                _hotkey = Config.Bind("General", "Hotkey", "F7", "Key that opens/closes the ChartLink overlay (for example F7).");
                _displayName = Config.Bind("General", "DisplayName", Environment.UserName, "Name friends see in the sharing room.");
                _roomCode = Config.Bind("Friends", "RoomCode", "", "Shared room code. Everyone in the Clone Hero lobby should enter the same code.");
                _relayUrl = Config.Bind("Friends", "RelayUrl", "", "ChartLink relay URL, for example http://192.168.1.10:8765. Leave blank for LAN/direct-only sharing.");
                _directPort = Config.Bind("Friends", "DirectPort", 14244, "TCP port for direct downloads from friends (14244-14253 are tried).");
                _enableSharing = Config.Bind("Friends", "EnableSharing", true, "Share your song catalog and serve songs to friends.");
                _enableRelay = Config.Bind("Friends", "EnableRelay", true, "Use the relay to find friends and transfer when direct fails.");
                _enableRelayFallback = Config.Bind("Friends", "RelayFallback", true, "Fall back to the relay when a direct transfer is not possible.");
                _enableLan = Config.Bind("Friends", "LanDiscovery", true, "Broadcast presence on the local network so friends in the same room can meet without a relay.");
                _enableDirect = Config.Bind("Friends", "DirectTransfers", true, "Allow direct LAN/internet transfers. Turn off for relay-only mode.");
                _installOverride = Config.Bind("General", "InstallFolderOverride", "", "Folder where ChartLink installs new charts. Blank = <Clone Hero songs folder>\\ChartLink.");
                _manualPeers = Config.Bind("Friends", "ManualPeers", "", "Comma-separated direct friend addresses (host:port) added with 'Add direct friend'.");

                var settings = ReadSettings();
                string peerId = LoadOrCreatePeerId();
                App = new ChartLinkApp(this, settings, peerId);
                AddComponent<ChartLinkBehaviour>();
                _harmony = new Harmony(Guid);
                TryInstallInputBlock();
                Log.LogInfo("Ready. Songs folder: " + App.Folders.DefaultSongsRoot + " | install: " + App.Folders.InstallDir + " | library roots: " + string.Join("; ", App.Folders.LibraryRoots));
            }
            catch (Exception ex)
            {
                Log.LogError("ChartLink failed to start: " + ex);
            }
        }

        public AppSettings ReadSettings()
        {
            return new AppSettings
            {
                Hotkey = _hotkey?.Value ?? "F7",
                DisplayName = _displayName?.Value ?? Environment.UserName,
                RoomCode = _roomCode?.Value ?? "",
                RelayUrl = _relayUrl?.Value ?? "",
                DirectPort = _directPort?.Value ?? 14244,
                EnableSharing = _enableSharing?.Value ?? true,
                EnableRelay = _enableRelay?.Value ?? true,
                EnableRelayFallback = _enableRelayFallback?.Value ?? true,
                EnableLanDiscovery = _enableLan?.Value ?? true,
                EnableDirectTransfers = _enableDirect?.Value ?? true,
                InstallFolderOverride = _installOverride?.Value ?? "",
                ManualPeers = (_manualPeers?.Value ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            };
        }

        /// <summary>Called from the overlay's Settings tab. Persists values and applies them live.</summary>
        public AppSettings SaveSettings(AppSettings s)
        {
            s = s?.Clone() ?? new AppSettings();
            s.Hotkey = string.IsNullOrWhiteSpace(s.Hotkey) ? "F7" : s.Hotkey.Trim();
            s.DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? "Player" : s.DisplayName.Trim();
            if (s.DisplayName.Length > 32) s.DisplayName = s.DisplayName.Substring(0, 32);
            s.RoomCode = ChartLink.Core.FormatUtil.SafeRoom(s.RoomCode);
            if (s.RoomCode.Length > 32) s.RoomCode = s.RoomCode.Substring(0, 32);
            s.RelayUrl = (s.RelayUrl ?? "").Trim();
            s.InstallFolderOverride = (s.InstallFolderOverride ?? "").Trim().Trim('"');
            s.ManualPeers = (s.ManualPeers ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList();
            if (s.DirectPort < 1024 || s.DirectPort > 65535) s.DirectPort = 14244;
            if (_hotkey != null)
            {
                _hotkey.Value = s.Hotkey;
                _displayName.Value = s.DisplayName;
                _roomCode.Value = s.RoomCode;
                _relayUrl.Value = s.RelayUrl;
                _directPort.Value = s.DirectPort;
                _enableSharing.Value = s.EnableSharing;
                _enableRelay.Value = s.EnableRelay;
                _enableRelayFallback.Value = s.EnableRelayFallback;
                _enableLan.Value = s.EnableLanDiscovery;
                _enableDirect.Value = s.EnableDirectTransfers;
                _installOverride.Value = s.InstallFolderOverride;
                _manualPeers.Value = string.Join(",", s.ManualPeers);
                try { Config.Save(); } catch { }
            }
            App?.OnSettingsChanged(s);
            return s;
        }

        private string LoadOrCreatePeerId()
        {
            try
            {
                string dir = Path.Combine(Paths.ConfigPath, "ChartLink");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "peer-id.txt");
                if (File.Exists(file))
                {
                    string id = File.ReadAllText(file).Trim();
                    if (id.Length >= 8 && id.Length <= 64) return id;
                }
                string created = System.Guid.NewGuid().ToString("N");
                File.WriteAllText(file, created);
                return created;
            }
            catch
            {
                return System.Guid.NewGuid().ToString("N");
            }
        }
    }

    /// <summary>Injected Unity component. IL2CPP calls Update/OnGUI/OnApplicationQuit on the managed instance.</summary>
    public class ChartLinkBehaviour : MonoBehaviour
    {
        public ChartLinkBehaviour(IntPtr ptr) : base(ptr) { }

        public void Update()
        {
            try { ChartLinkPlugin.App?.Tick(); }
            catch (Exception ex) { ChartLinkPlugin.Logger?.LogError("Tick: " + ex); }
        }

        private static bool _loggedOnGui;
        public void OnGUI()
        {
            try
            {
                if (!_loggedOnGui) { _loggedOnGui = true; ChartLinkPlugin.Logger?.LogInfo("OnGUI message received."); }
                ChartLinkPlugin.App?.DrawGui();
            }
            catch (Exception ex) { ChartLinkPlugin.Logger?.LogError("OnGUI: " + ex); }
        }

        public void OnApplicationQuit()
        {
            try { ChartLinkPlugin.App?.Shutdown(); }
            catch { }
        }
    }
}

