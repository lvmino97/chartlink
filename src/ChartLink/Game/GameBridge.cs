using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ChartLink.Diagnostics;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ChartLink
{
    /// <summary>Names of obfuscated game members as they exist in the shipped binary (stable across interop renames).</summary>
    public static class RealNames
    {
        // CHNetManager online-match getter (Cool Mod's Real.EnLinea, verified against v1.1.0.6161).
        public const string IsOnline = "\u02b5\u02b5\u02b8\u02bf\u02b9\u02b7\u02b9\u02b8\u02ba\u02b7\u02b9";
        // SongScan prepare/start (Cool Mod's Real.PrepararEscaneo / Real.Escanear, verified against v1.1.0.6161).
        public const string ScanPrepare = "\u02bb\u02b7\u02bc\u02c0\u02bc\u02b8\u02bb\u02b5\u02c1\u02b3\u02be";
        public const string ScanStart = "\u02ba\u02b9\u02c0\u02c1\u02bf\u02bb\u02b3\u02b9\u02bb\u02b5\u02b3";
        // BaseMenu.DoInput(CHPlayer).
        public const string MenuDoInput = "\u02b3\u02ba\u02bf\u02bb\u02be\u02be\u02b4\u02b7\u02ba\u02bb\u02b6";
    }

    /// <summary>Harmony prefix that stops the underlying Clone Hero menu from reacting to keys while ChartLink is open.</summary>
    public static class InputBlocker
    {
        public static bool Prefix() => !(ChartLinkPlugin.App?.OverlayOpen ?? false);
    }

    public static class GameBridge
    {
        private static MethodInfo _onlineGetter;
        private static bool _onlineGetterSearched;
        private static IntPtr _scanPreparePtr, _scanStartPtr;
        private static bool _scanMethodsSearched;
        private static bool _loggedScanMissing;

        public const string GameplayScene = "Gameplay";

        public static bool IsGameplayScene()
        {
            try { return string.Equals(SceneManager.GetActiveScene().name, GameplayScene, StringComparison.Ordinal); }
            catch { return false; }
        }

        public static string ActiveSceneName()
        {
            try { return SceneManager.GetActiveScene().name; }
            catch { return "?"; }
        }

        public static bool IsGameOnline()
        {
            try
            {
                var net = CHNetManager.instance;
                if (net == null) return false;
                if (!_onlineGetterSearched)
                {
                    _onlineGetterSearched = true;
                    _onlineGetter = NativeMap.MapMethods(typeof(CHNetManager), RealNames.IsOnline)
                        .FirstOrDefault(m => !m.IsStatic && m.GetParameters().Length == 0 && m.ReturnType == typeof(bool));
                }
                if (_onlineGetter == null) return false;
                object val = _onlineGetter.Invoke(net, null);
                return val is bool b && b;
            }
            catch { return false; }
        }

        /// <summary>Starts the game's own Settings > Scan Songs routine. Must be called on the Unity main thread.</summary>
        public static bool TryStartScan(out string message)
        {
            message = null;
            if (!_scanMethodsSearched)
            {
                try
                {
                    // Resolve native MethodInfo* pointers and invoke them directly through il2cpp_runtime_invoke.
                    // This avoids Il2CppInterop managed stubs for methods whose IL could not be unstripped.
                    _scanPreparePtr = NativeMap.FindNativeMethodPointer(typeof(SongScan), RealNames.ScanPrepare, 0);
                    _scanStartPtr = NativeMap.FindNativeMethodPointer(typeof(SongScan), RealNames.ScanStart, 1, typeof(bool));
                    if (_scanPreparePtr != IntPtr.Zero && _scanStartPtr != IntPtr.Zero) _scanMethodsSearched = true;
                }
                catch (Exception ex)
                {
                    ChartLinkPlugin.Logger?.LogWarning("Scan method lookup failed: " + ex.Message);
                }
            }
            if (_scanPreparePtr == IntPtr.Zero || _scanStartPtr == IntPtr.Zero)
            {
                if (!_loggedScanMissing)
                {
                    _loggedScanMissing = true;
                    ChartLinkPlugin.Logger?.LogWarning("SongScan lookup not ready yet; will retry on the next scan tick.");
                    ChartLinkPlugin.Logger?.LogWarning("Scan debug prepare: " + NativeMap.DebugMapping(typeof(SongScan), RealNames.ScanPrepare));
                    ChartLinkPlugin.Logger?.LogWarning("Scan debug start: " + NativeMap.DebugMapping(typeof(SongScan), RealNames.ScanStart));
                }
                message = "Waiting for the song scanner...";
                return false;
            }
            try
            {
                var scan = UnityEngine.Object.FindObjectOfType<SongScan>();
                if (scan == null)
                {
                    // Some builds keep the scanner on an inactive object in the menu scene; use the non-generic
                    // FindObjectOfType(Type, includeInactive) overload (the generic Resources/FindObjectsOfType
                    // generic methods are stripped from this IL2CPP build).
                    var found = UnityEngine.Object.FindObjectOfType(Il2CppType.From(typeof(SongScan)), true);
                    if (found != null) scan = found.TryCast<SongScan>();
                    if (scan != null)
                    {
                        ChartLinkPlugin.Logger?.LogInfo("SongScan found (inactive menu object), active=" + scan.gameObject.activeInHierarchy);
                        if (!scan.gameObject.activeInHierarchy)
                        {
                            try
                            {
                                for (var t = scan.transform; t != null; t = t.parent) { if (!t.gameObject.activeSelf) t.gameObject.SetActive(true); }
                            }
                            catch (Exception ex) { ChartLinkPlugin.Logger?.LogWarning("Could not activate SongScan: " + ex.Message); }
                        }
                    }
                }
                if (scan == null) { message = "Song scanner not found yet — waiting..."; return false; }
                if (scan.isScanning) { message = "Song scan already running..."; return false; }
                unsafe
                {
                    IntPtr scanPtr = IL2CPP.Il2CppObjectBaseToPtr((Il2CppObjectBase)(object)scan);
                    IntPtr exc = IntPtr.Zero;
                    try
                    {
                        IL2CPP.il2cpp_runtime_invoke(_scanPreparePtr, scanPtr, null, ref exc);
                        Il2CppException.RaiseExceptionIfNecessary(exc);
                        bool trueArg = true;
                        IntPtr* args = stackalloc IntPtr[1];
                        args[0] = (IntPtr)(&trueArg);
                        exc = IntPtr.Zero;
                        IL2CPP.il2cpp_runtime_invoke(_scanStartPtr, scanPtr, (void**)args, ref exc);
                        Il2CppException.RaiseExceptionIfNecessary(exc);
                    }
                    catch (Exception ex)
                    {
                        ChartLinkPlugin.Logger?.LogWarning("Scan invoke error: " + ex);
                        message = "Automatic rescan failed: " + (ex.InnerException?.Message ?? ex.Message);
                        return false;
                    }
                }
                message = "Song scan started.";
                return true;
            }
            catch (Exception ex)
            {
                ChartLinkPlugin.Logger?.LogWarning("Scan error: " + ex);
                message = "Automatic rescan failed: " + (ex.InnerException?.Message ?? ex.Message);
                return false;
            }
        }

        public static int InstallInputBlock(Harmony harmony, BepInEx.Logging.ManualLogSource log)
        {
            int patched = 0;
            try
            {
                var methods = NativeMap.MapMethods(typeof(BaseMenu), RealNames.MenuDoInput);
                var prefix = new HarmonyMethod(typeof(InputBlocker).GetMethod(nameof(InputBlocker.Prefix), BindingFlags.Public | BindingFlags.Static));
                foreach (var m in methods)
                {
                    if (m.IsStatic || m.GetParameters().Length != 1) continue;
                    try { harmony.Patch(m, prefix, null); patched++; }
                    catch (Exception ex) { log.LogWarning("Input patch failed for " + m.Name + ": " + ex.Message); }
                }
                if (patched > 0) log.LogInfo("Menu input blocker patched on " + patched + " method(s).");
            }
            catch (Exception ex)
            {
                log.LogWarning("Menu input blocker not installed yet: " + ex.Message);
            }
            return patched;
        }
    }
}
