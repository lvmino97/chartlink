using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ChartLink.Core
{
    /// <summary>Metadata for one shareable song. For .sng files it comes from the SNG header; for folders from song.ini.</summary>
    public sealed class SongItem
    {
        public string Id { get; set; }
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Charter { get; set; } = "";
        public string Album { get; set; } = "";
        public string Genre { get; set; } = "";
        public int DurationMs { get; set; }
        public long Size { get; set; }
        /// <summary>"sng" or "folder".</summary>
        public string Kind { get; set; } = "sng";
        /// <summary>Suggested file name for transfers (ends in .sng or .zip).</summary>
        public string FileName { get; set; } = "";

        [JsonIgnore] public string LocalPath { get; set; }
        [JsonIgnore] public long MtimeTicks { get; set; }
        [JsonIgnore] public string SourceRoot { get; set; }

        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                var a = (Artist ?? "").Trim();
                var t = (Title ?? "").Trim();
                if (a.Length == 0) return t.Length == 0 ? "(untitled)" : t;
                if (t.Length == 0) return a;
                return a + " - " + t;
            }
        }
    }

    public sealed class ChorusChart
    {
        public string Md5 { get; set; } = "";
        public string Name { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Charter { get; set; } = "";
        public string Album { get; set; } = "";
        public string Genre { get; set; } = "";
        public string Year { get; set; } = "";
        public int LengthMs { get; set; }
        public List<string> Instruments { get; set; } = new List<string>();
        public bool HasVideoBackground { get; set; }
        public bool Modchart { get; set; }
        public string PackName { get; set; } = "";
        public int DiffBand { get; set; }
        public int DiffGuitar { get; set; }
        public int DiffBass { get; set; }
        public int DiffDrums { get; set; }
        public int DiffKeys { get; set; }
        public int DiffVocals { get; set; }

        [JsonIgnore]
        public string DisplayName => ((Artist ?? "").Trim() + " - " + (Name ?? "").Trim()).Trim(' ', '-');
    }

    public sealed class ChorusSearchResult
    {
        public int Found { get; set; }
        public int OutOf { get; set; }
        public int Page { get; set; }
        public List<ChorusChart> Items { get; set; } = new List<ChorusChart>();
        public string Error { get; set; }
        public bool Ok => string.IsNullOrEmpty(Error);
    }

    public sealed class LibraryRefreshResult
    {
        public int Total { get; set; }
        public int Added { get; set; }
        public int Removed { get; set; }
        public int Skipped { get; set; }
        public double Seconds { get; set; }
    }
}
