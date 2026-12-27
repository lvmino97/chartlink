using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ChartLink.Core
{
    public static class JsonUtil
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions(Options) { WriteIndented = true };

        public static string ToJson(object value) => JsonSerializer.Serialize(value, Options);

        public static T FromJson<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    }

    public static class FormatUtil
    {
        public static string Duration(int ms)
        {
            if (ms <= 0) return "?:??";
            int total = ms / 1000;
            return (total / 60) + ":" + (total % 60).ToString("00");
        }

        public static string Bytes(long bytes)
        {
            if (bytes < 0) return "?";
            if (bytes < 1024) return bytes + " B";
            double v = bytes;
            string[] units = { "KB", "MB", "GB", "TB" };
            int u = -1;
            do { v /= 1024; u++; } while (v >= 1024 && u < units.Length - 1);
            return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " " + units[u];
        }

        public static string Speed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return "";
            return Bytes((long)bytesPerSecond) + "/s";
        }

        public static string SafeFileName(string name, int maxLen = 110)
        {
            if (string.IsNullOrWhiteSpace(name)) return "song";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c < 32 || invalid.Contains(c)) sb.Append(' ');
                else sb.Append(c);
            }
            string s = sb.ToString();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = s.Trim().TrimEnd('.');
            if (s.Length == 0) s = "song";
            if (s.Length > maxLen) s = s.Substring(0, maxLen).TrimEnd();
            return s;
        }

        public static string SafeRoom(string room)
        {
            if (string.IsNullOrWhiteSpace(room)) return "";
            var sb = new StringBuilder();
            foreach (char c in room.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Returns true if the path is a strict child of root (protects against zip-slip and traversal).</summary>
        public static bool IsUnder(string root, string path)
        {
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string p = Path.GetFullPath(path);
            return p.StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
    }
}
