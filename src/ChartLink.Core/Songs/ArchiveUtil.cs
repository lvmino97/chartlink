using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace ChartLink.Core
{
    public static class ArchiveUtil
    {
        public static void CreateZipFromFolder(string sourceDir, string zipPath)
        {
            if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException(sourceDir);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(sourceDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }

        /// <summary>Extracts a zip into a new folder under installDir. Rejects entries that escape the target.</summary>
        public static string ExtractZipToNewFolder(string zipPath, string installDir, string desiredName)
        {
            Directory.CreateDirectory(installDir);
            string baseName = FormatUtil.SafeFileName(desiredName, 100);
            if (baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) baseName = baseName.Substring(0, baseName.Length - 4);
            if (baseName.Length == 0) baseName = "song";

            string staging = Path.Combine(installDir, ".chartlink-extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                using (var zip = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in zip.Entries)
                    {
                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrWhiteSpace(rel)) continue;
                        string dest = Path.GetFullPath(Path.Combine(staging, rel));
                        if (!FormatUtil.IsUnder(staging, dest) && !string.Equals(dest, staging, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Archive contains an unsafe path: " + entry.FullName);
                        if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                        {
                            Directory.CreateDirectory(dest);
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        entry.ExtractToFile(dest, true);
                    }
                }
                // Validate the extracted chart looks playable before publishing it into the library.
                bool hasChart = false, hasAudio = false, hasIni = false;
                foreach (var f in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    if (n == "notes.chart" || n == "notes.mid" || n == "notes.midi") hasChart = true;
                    else if (n.EndsWith(".ogg") || n.EndsWith(".opus") || n.EndsWith(".mp3") || n.EndsWith(".wav") || n.EndsWith(".flac")) hasAudio = true;
                    else if (n == "song.ini") hasIni = true;
                }
                if (!hasChart) throw new InvalidDataException("Shared folder has no notes.chart or notes.mid.");
                if (!hasAudio) throw new InvalidDataException("Shared folder has no audio file.");
                if (!hasIni) throw new InvalidDataException("Shared folder has no song.ini.");

                string target = Path.Combine(installDir, baseName);
                int suffix = 2;
                while (Directory.Exists(target) || File.Exists(target))
                {
                    target = Path.Combine(installDir, baseName + " (" + suffix + ")");
                    suffix++;
                }
                Directory.Move(staging, target);
                return target;
            }
            catch
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                throw;
            }
        }

        /// <summary>Moves a completed .part file into the library under a unique name.</summary>
        public static string PublishFile(string partPath, string installDir, string desiredFileName, string songId)
        {
            Directory.CreateDirectory(installDir);
            string baseName = FormatUtil.SafeFileName(Path.GetFileNameWithoutExtension(desiredFileName ?? "song"), 100);
            string ext = Path.GetExtension(desiredFileName ?? ".sng");
            if (string.IsNullOrEmpty(ext) || ext.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ext = ".sng";
            string candidate = Path.Combine(installDir, baseName + ext);
            if (File.Exists(candidate))
            {
                string shortId = string.IsNullOrEmpty(songId) ? Guid.NewGuid().ToString("N").Substring(0, 6) : songId.Replace("-", "").Substring(0, Math.Min(8, songId.Replace("-", "").Length));
                candidate = Path.Combine(installDir, baseName + " [" + shortId + "]" + ext);
                int n = 2;
                while (File.Exists(candidate))
                {
                    candidate = Path.Combine(installDir, baseName + " [" + shortId + "-" + n + "]" + ext);
                    n++;
                }
            }
            File.Move(partPath, candidate, true);
            return candidate;
        }

        public static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }
}
