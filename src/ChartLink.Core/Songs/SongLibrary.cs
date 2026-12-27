using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    /// <summary>
    /// Indexes .sng files and unpacked song folders from all configured song roots.
    /// Results are cached by path + mtime + size so later refreshes are fast even
    /// for libraries with tens of thousands of charts.
    /// </summary>
    public sealed class SongLibrary
    {
        private sealed class CacheEntry
        {
            public string Path { get; set; }
            public long MtimeTicks { get; set; }
            public SongItem Item { get; set; }
        }

        private sealed class CacheFile
        {
            public int Version { get; set; } = 2;
            public List<CacheEntry> Entries { get; set; } = new List<CacheEntry>();
        }

        private readonly object _sync = new object();
        private List<SongItem> _items = new List<SongItem>();
        private Dictionary<string, SongItem> _byId = new Dictionary<string, SongItem>(StringComparer.Ordinal);
        private string _revision = "empty";
        private readonly string _cachePath;
        private int _refreshing;

        public SongLibrary(string cachePath)
        {
            _cachePath = cachePath;
            LoadCache();
        }

        public string Revision { get { lock (_sync) return _revision; } }
        public int Count { get { lock (_sync) return _items.Count; } }
        public bool IsRefreshing => Volatile.Read(ref _refreshing) != 0;

        public IReadOnlyList<SongItem> Snapshot()
        {
            lock (_sync) return _items;
        }

        public SongItem FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (_sync) return _byId.TryGetValue(id, out var item) ? item : null;
        }

        public bool ContainsId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (_sync) return _byId.ContainsKey(id);
        }

        private void LoadCache()
        {
            try
            {
                if (!File.Exists(_cachePath)) return;
                var cache = JsonUtil.FromJson<CacheFile>(File.ReadAllText(_cachePath));
                if (cache?.Entries == null) return;
                var list = new List<SongItem>();
                foreach (var e in cache.Entries)
                {
                    if (e?.Item == null || string.IsNullOrEmpty(e.Path) || string.IsNullOrEmpty(e.Item.Id)) continue;
                    e.Item.LocalPath = e.Path;
                    e.Item.MtimeTicks = e.MtimeTicks;
                    if (e.Item.Kind == null) e.Item.Kind = "sng";
                    list.Add(e.Item);
                }
                SetItems(list);
            }
            catch
            {
                // A corrupt cache is harmless: the next refresh rebuilds it.
            }
        }

        private void SaveCache(List<SongItem> items)
        {
            try
            {
                var dir = Path.GetDirectoryName(_cachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _cachePath + ".tmp";
                var entries = items.Select(i => new CacheEntry { Path = i.LocalPath, MtimeTicks = i.MtimeTicks, Item = i }).ToList();
                File.WriteAllText(tmp, JsonSerializer.Serialize(new CacheFile { Entries = entries }, JsonUtil.Options));
                File.Move(tmp, _cachePath, true);
            }
            catch
            {
                // Cache is an optimization only.
            }
        }

        private void SetItems(List<SongItem> items)
        {
            items.Sort((a, b) =>
            {
                int c = string.Compare(a.Artist, b.Artist, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                c = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(a.Id, b.Id, StringComparison.Ordinal);
            });
            var byId = new Dictionary<string, SongItem>(items.Count, StringComparer.Ordinal);
            foreach (var i in items) byId[i.Id] = i;
            string revision = ComputeRevision(items);
            lock (_sync)
            {
                _items = items;
                _byId = byId;
                _revision = revision;
            }
        }

        public static string ComputeRevision(IEnumerable<SongItem> items)
        {
            var arr = items.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
            if (arr.Count == 0) return "empty";
            using var sha = SHA256.Create();
            foreach (var i in arr)
            {
                var b = Encoding.UTF8.GetBytes(i.Id + ":" + i.Size + ";");
                sha.TransformBlock(b, 0, b.Length, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return SongIdentity.ToHex(sha.Hash, 16);
        }

        /// <summary>Rebuilds the index from disk. Safe to call from any thread; concurrent refreshes share one run.</summary>
        public async Task<LibraryRefreshResult> RefreshAsync(IEnumerable<string> roots, Action<int, int> progress = null)
        {
            if (Interlocked.Exchange(ref _refreshing, 1) != 0)
            {
                // Another refresh is already running. Wait for it to finish and return current state.
                while (Volatile.Read(ref _refreshing) != 0) await Task.Delay(100).ConfigureAwait(false);
                return new LibraryRefreshResult { Total = Count };
            }
            try
            {
                return await Task.Run(() => RefreshCore(roots, progress)).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        }

        private LibraryRefreshResult RefreshCore(IEnumerable<string> roots, Action<int, int> progress)
        {
            var sw = Stopwatch.StartNew();
            var distinctRoots = (roots ?? Array.Empty<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(Directory.Exists)
                .ToList();

            var old = Snapshot().ToDictionary(i => i.LocalPath ?? "", i => i, StringComparer.OrdinalIgnoreCase);
            var candidates = new List<(string Path, string Kind, string Root)>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in distinctRoots)
            {
                foreach (var file in SafeEnumerate(root, "*.sng"))
                {
                    string full = Path.GetFullPath(file);
                    if (seenPaths.Add(full)) candidates.Add((full, "sng", root));
                }
                foreach (var ini in SafeEnumerate(root, "song.ini"))
                {
                    string dir = Path.GetFullPath(Path.GetDirectoryName(ini));
                    if (seenPaths.Add(dir)) candidates.Add((dir, "folder", root));
                }
            }

            var results = new ConcurrentBag<SongItem>();
            int skipped = 0, done = 0, total = candidates.Count;
            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = 8 }, c =>
            {
                try
                {
                    SongItem item = c.Kind == "sng" ? ReadSngItem(c.Path, c.Root, old) : ReadFolderItem(c.Path, c.Root, old);
                    if (item != null) results.Add(item);
                    else Interlocked.Increment(ref skipped);
                }
                catch
                {
                    Interlocked.Increment(ref skipped);
                }
                int d = Interlocked.Increment(ref done);
                if ((d & 63) == 0 || d == total) progress?.Invoke(d, total);
            });

            var newItems = results.ToList();
            var newPaths = new HashSet<string>(newItems.Select(i => i.LocalPath), StringComparer.OrdinalIgnoreCase);
            int removed = old.Keys.Count(k => !newPaths.Contains(k));
            int added = newItems.Count(i => !old.ContainsKey(i.LocalPath ?? ""));
            SetItems(newItems);
            SaveCache(newItems);
            sw.Stop();
            return new LibraryRefreshResult { Total = newItems.Count, Added = added, Removed = removed, Skipped = skipped, Seconds = sw.Elapsed.TotalSeconds };
        }

        private static IEnumerable<string> SafeEnumerate(string root, string pattern)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                string[] files;
                try { files = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
                catch { files = Array.Empty<string>(); }
                foreach (var f in files) yield return f;
                string[] subs;
                try { subs = Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly); }
                catch { subs = Array.Empty<string>(); }
                foreach (var s in subs)
                {
                    string name = Path.GetFileName(s);
                    if (name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                    stack.Push(s);
                }
            }
        }

        private static SongItem ReadSngItem(string path, string root, Dictionary<string, SongItem> old)
        {
            var fi = new FileInfo(path);
            if (fi.Length < 64) return null;
            long mtime = fi.LastWriteTimeUtc.Ticks;
            if (old.TryGetValue(path, out var cached) && cached.MtimeTicks == mtime && cached.Size == fi.Length && cached.Kind == "sng")
            {
                cached.LocalPath = path;
                cached.SourceRoot = root;
                return cached;
            }

            int prefixLen = (int)Math.Min(SongIdentity.IdentityPrefixBytes, fi.Length);
            var prefix = new byte[prefixLen];
            int read = 0;
            using (var fs = File.OpenRead(path))
            {
                while (read < prefixLen)
                {
                    int r = fs.Read(prefix, read, prefixLen - read);
                    if (r <= 0) break;
                    read += r;
                }
            }
            if (read < 64 || !SngReader.HasMagic(prefix)) return null;
            Dictionary<string, string> meta;
            if (!SngReader.TryReadMetadata(prefix, out meta) && !TryReadFullHeader(path, out meta)) return null;

            var item = new SongItem
            {
                Id = SongIdentity.ComputeSngId(prefix, read, fi.Length),
                Title = Get(meta, "name", Path.GetFileNameWithoutExtension(path)),
                Artist = Get(meta, "artist", ""),
                Charter = Get(meta, "charter", ""),
                Album = Get(meta, "album", ""),
                Genre = Get(meta, "genre", ""),
                DurationMs = ParseInt(Get(meta, "song_length", "0")),
                Size = fi.Length,
                Kind = "sng",
                LocalPath = path,
                MtimeTicks = mtime,
                SourceRoot = root,
                FileName = FormatUtil.SafeFileName(Get(meta, "artist", "") + " - " + Get(meta, "name", Path.GetFileNameWithoutExtension(path))) + ".sng",
            };
            return item;
        }

        private static bool TryReadFullHeader(string path, out Dictionary<string, string> meta)
        {
            // Headers bigger than the identity prefix are rare; SngReader handles them from disk.
            meta = SngReader.ReadMetadataFile(path);
            return meta != null;
        }

        private static SongItem ReadFolderItem(string dir, string root, Dictionary<string, SongItem> old)
        {
            string ini = Path.Combine(dir, "song.ini");
            if (!File.Exists(ini)) return null;
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            long size = 0;
            long mtime = 0;
            foreach (var f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    size += fi.Length;
                    if (fi.LastWriteTimeUtc.Ticks > mtime) mtime = fi.LastWriteTimeUtc.Ticks;
                }
                catch { }
            }
            if (old.TryGetValue(dir, out var cached) && cached.MtimeTicks == mtime && cached.Size == size && cached.Kind == "folder")
            {
                cached.LocalPath = dir;
                cached.SourceRoot = root;
                return cached;
            }
            var iniValues = ParseIni(ini);
            string title = Get(iniValues, "name", Get(iniValues, "title", Path.GetFileName(dir)));
            string artist = Get(iniValues, "artist", "");
            var item = new SongItem
            {
                Id = SongIdentity.ComputeFolderId(dir),
                Title = title,
                Artist = artist,
                Charter = Get(iniValues, "charter", ""),
                Album = Get(iniValues, "album", ""),
                Genre = Get(iniValues, "genre", ""),
                DurationMs = ParseInt(Get(iniValues, "song_length", "0")),
                Size = size,
                Kind = "folder",
                LocalPath = dir,
                MtimeTicks = mtime,
                SourceRoot = root,
                FileName = FormatUtil.SafeFileName(artist + " - " + title) + ".zip",
            };
            return item;
        }

        private static Dictionary<string, string> ParseIni(string path)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var raw in File.ReadLines(path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("[") || line.StartsWith("//")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim().Trim('"');
                    d[k] = v;
                }
            }
            catch { }
            return d;
        }

        private static string Get(Dictionary<string, string> d, string key, string fallback)
        {
            if (d != null && d.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            return fallback ?? "";
        }

        private static int ParseInt(string s)
        {
            if (int.TryParse(s, out int v)) return v;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dv)) return (int)dv;
            return 0;
        }
    }
}
