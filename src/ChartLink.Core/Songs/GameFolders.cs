using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ChartLink.Core
{
    /// <summary>Works out where Clone Hero stores its data and songs, in portable and normal installs.</summary>
    public sealed class GameFolders
    {
        public string GameRoot { get; private set; }
        public string DataRoot { get; private set; }
        public string SettingsPath { get; private set; }
        public string DefaultSongsRoot { get; private set; }
        public string InstallDir { get; private set; }
        public List<string> LibraryRoots { get; private set; } = new List<string>();

        public static GameFolders Resolve(string gameRoot, string installOverride = null)
        {
            var gf = new GameFolders { GameRoot = gameRoot };
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(gameRoot))
            {
                candidates.Add(Path.Combine(gameRoot, "PlayerData"));
                // A non-portable copy can still have a stale/empty PlayerData folder next to the exe.
            }
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrEmpty(docs)) candidates.Add(Path.Combine(docs, "Clone Hero"));
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile))
                {
                    candidates.Add(Path.Combine(profile, "OneDrive", "Documents", "Clone Hero"));
                    candidates.Add(Path.Combine(profile, "OneDrive", "Documentos", "Clone Hero"));
                    candidates.Add(Path.Combine(profile, "Documents", "Clone Hero"));
                }
            }
            catch { }

            string chosen = null;
            // Portable PlayerData wins only when it really contains a settings file.
            if (candidates.Count > 0 && File.Exists(Path.Combine(candidates[0], "settings.ini"))) chosen = candidates[0];
            if (chosen == null)
            {
                foreach (var c in candidates)
                {
                    if (File.Exists(Path.Combine(c, "settings.ini")) || Directory.Exists(Path.Combine(c, "Songs"))) { chosen = c; break; }
                }
            }
            if (chosen == null)
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                chosen = Path.Combine(string.IsNullOrEmpty(docs) ? (gameRoot ?? ".") : docs, "Clone Hero");
            }
            gf.DataRoot = Path.GetFullPath(chosen);
            gf.SettingsPath = Path.Combine(gf.DataRoot, "settings.ini");
            gf.DefaultSongsRoot = Path.Combine(gf.DataRoot, "Songs");
            gf.InstallDir = !string.IsNullOrWhiteSpace(installOverride)
                ? Path.GetFullPath(installOverride.Trim())
                : Path.Combine(gf.DefaultSongsRoot, "ChartLink");

            var roots = new List<string> { gf.DefaultSongsRoot };
            roots.AddRange(ReadSongDirectories(gf.SettingsPath));
            if (!string.IsNullOrWhiteSpace(installOverride)) roots.Add(gf.InstallDir);

            // Normalize, dedupe, and drop roots nested inside another root (their files are already covered).
            var full = roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r =>
            {
                try { return Path.GetFullPath(r); } catch { return null; }
            }).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var filtered = new List<string>();
            foreach (var r in full)
            {
                bool nested = full.Any(other => !string.Equals(other, r, StringComparison.OrdinalIgnoreCase) && FormatUtil.IsUnder(other, r));
                if (!nested && !filtered.Contains(r, StringComparer.OrdinalIgnoreCase)) filtered.Add(r);
            }
            gf.LibraryRoots = filtered;
            return gf;
        }

        public static List<string> ReadSongDirectories(string settingsPath)
        {
            var result = new List<string>();
            try
            {
                if (!File.Exists(settingsPath)) return result;
                bool inSection = false;
                foreach (var raw in File.ReadLines(settingsPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        inSection = string.Equals(line, "[directories]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inSection) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key.StartsWith("path", StringComparison.OrdinalIgnoreCase) && val.Length > 0 && !val.Contains("%")) result.Add(val);
                }
            }
            catch { }
            return result;
        }
    }
}
