using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ChartLink.Core
{
    /// <summary>Remembers which Chorus Encore charts (by md5) were installed through ChartLink and where.</summary>
    public sealed class InstalledChartStore
    {
        public sealed class Entry
        {
            public string Path { get; set; }
            public string Title { get; set; }
            public string InstalledUtc { get; set; }
        }

        private sealed class FileModel
        {
            public int Version { get; set; } = 1;
            public Dictionary<string, Entry> Charts { get; set; } = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly object _sync = new object();
        private readonly string _path;
        private Dictionary<string, Entry> _charts = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public InstalledChartStore(string path)
        {
            _path = path;
            try
            {
                if (File.Exists(path))
                {
                    var m = JsonUtil.FromJson<FileModel>(File.ReadAllText(path));
                    if (m?.Charts != null) _charts = new Dictionary<string, Entry>(m.Charts, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
        }

        public bool IsInstalled(string md5, out string path)
        {
            path = null;
            if (string.IsNullOrWhiteSpace(md5)) return false;
            lock (_sync)
            {
                if (_charts.TryGetValue(md5, out var e) && !string.IsNullOrEmpty(e.Path) && File.Exists(e.Path))
                {
                    path = e.Path;
                    return true;
                }
                return false;
            }
        }

        public void Record(string md5, string title, string path)
        {
            if (string.IsNullOrWhiteSpace(md5)) return;
            lock (_sync)
            {
                _charts[md5] = new Entry { Path = path, Title = title ?? "", InstalledUtc = DateTime.UtcNow.ToString("o") };
                SaveLocked();
            }
        }

        public void Prune()
        {
            lock (_sync)
            {
                var dead = _charts.Where(kv => string.IsNullOrEmpty(kv.Value.Path) || !File.Exists(kv.Value.Path)).Select(kv => kv.Key).ToList();
                if (dead.Count == 0) return;
                foreach (var k in dead) _charts.Remove(k);
                SaveLocked();
            }
        }

        private void SaveLocked()
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new FileModel { Charts = _charts }, JsonUtil.Options));
                File.Move(tmp, _path, true);
            }
            catch { }
        }
    }
}
