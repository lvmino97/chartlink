using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ChartLink.Core
{
    /// <summary>Reads metadata from Clone Hero's .sng container without decrypting the payload.</summary>
    public static class SngReader
    {
        private static readonly byte[] Magic = { (byte)'S', (byte)'N', (byte)'G', (byte)'P', (byte)'K', (byte)'G' };

        public static bool HasMagic(byte[] data)
        {
            if (data == null || data.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++) if (data[i] != Magic[i]) return false;
            return true;
        }

        public static bool HasMagicFile(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var buf = new byte[6];
                return fs.Read(buf, 0, 6) == 6 && HasMagic(buf);
            }
            catch { return false; }
        }

        /// <summary>Reads the SNG header from a file. Returns key/value metadata or null if not an SNG.</summary>
        public static Dictionary<string, string> ReadMetadataFile(string path)
        {
            using var fs = File.OpenRead(path);
            var prefix = new byte[Math.Min(Math.Max(256, 65536), Math.Max(64, fs.Length))];
            int n = 0;
            while (n < prefix.Length)
            {
                int r = fs.Read(prefix, n, prefix.Length - n);
                if (r <= 0) break;
                n += r;
            }
            if (n < prefix.Length) Array.Resize(ref prefix, n);
            if (TryReadMetadata(prefix, out var meta)) return meta;
            // Header larger than the prefix: read the header length and then enough bytes.
            fs.Position = 0;
            var head = new byte[6 + 4 + 16 + 8 + 8];
            if (fs.Read(head, 0, head.Length) < head.Length || !HasMagic(head)) return null;
            ulong metaLen = BitConverter.ToUInt64(head, 6 + 4 + 16);
            if (metaLen > 8 * 1024 * 1024) return null;
            int total = (int)Math.Min(fs.Length, 6 + 4 + 16 + (long)metaLen);
            var all = new byte[total];
            fs.Position = 0;
            int got = 0;
            while (got < total)
            {
                int r = fs.Read(all, got, total - got);
                if (r <= 0) break;
                got += r;
            }
            if (got < total) Array.Resize(ref all, got);
            return TryReadMetadata(all, out meta) ? meta : null;
        }

        /// <summary>Parses SNG metadata from a byte prefix that must contain the whole header.</summary>
        public static bool TryReadMetadata(byte[] data, out Dictionary<string, string> metadata)
        {
            metadata = null;
            try
            {
                if (data == null || data.Length < 6 + 4 + 16 + 16 || !HasMagic(data)) return false;
                int pos = 6;
                // version
                pos += 4;
                // XOR mask
                pos += 16;
                ulong metaLen = BitConverter.ToUInt64(data, pos); pos += 8;
                ulong count = BitConverter.ToUInt64(data, pos); pos += 8;
                if (metaLen > 8 * 1024 * 1024 || count > 4096) return false;
                if ((long)pos + (long)metaLen - 8 > data.Length) return false; // header truncated in prefix
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (ulong i = 0; i < count; i++)
                {
                    if (pos + 4 > data.Length) return false;
                    int klen = (int)BitConverter.ToUInt32(data, pos); pos += 4;
                    if (klen < 0 || klen > 1024 * 1024 || pos + klen > data.Length) return false;
                    string key = Encoding.UTF8.GetString(data, pos, klen); pos += klen;
                    if (pos + 4 > data.Length) return false;
                    int vlen = (int)BitConverter.ToUInt32(data, pos); pos += 4;
                    if (vlen < 0 || vlen > 1024 * 1024 || pos + vlen > data.Length) return false;
                    string val = Encoding.UTF8.GetString(data, pos, vlen); pos += vlen;
                    dict[key] = val;
                }
                metadata = dict;
                return true;
            }
            catch
            {
                metadata = null;
                return false;
            }
        }
    }

    public static class SongIdentity
    {
        public const int IdentityPrefixBytes = 65536;

        public static string ComputeSngId(byte[] prefix, int prefixLength, long fileSize)
        {
            using var sha = SHA256.Create();
            var len = BitConverter.GetBytes(fileSize);
            sha.TransformBlock(len, 0, len.Length, null, 0);
            if (prefixLength > 0) sha.TransformBlock(prefix, 0, prefixLength, null, 0);
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return "s-" + ToHex(sha.Hash, 16);
        }

        public static string ComputeFolderId(string folder)
        {
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            using var sha = SHA256.Create();
            foreach (var f in files)
            {
                string rel = Path.GetRelativePath(folder, f).Replace('\\', '/').ToLowerInvariant();
                var fi = new FileInfo(f);
                var bytes = Encoding.UTF8.GetBytes(rel + "|" + fi.Length + ";");
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return "d-" + ToHex(sha.Hash, 16);
        }

        public static string ToHex(byte[] hash, int bytes)
        {
            var sb = new StringBuilder(bytes * 2);
            for (int i = 0; i < bytes && i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public static string Sha256File(string path, Action<long> progress = null, System.Threading.CancellationToken ct = default)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            var buf = new byte[131072];
            long done = 0;
            int r;
            while ((r = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.TransformBlock(buf, 0, r, null, 0);
                done += r;
                progress?.Invoke(done);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return ToHex(sha.Hash, 32);
        }
    }
}
