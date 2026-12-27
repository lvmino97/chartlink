using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    /// <summary>Client for the public Chorus Encore chart database (api.enchor.us / files.enchor.us).</summary>
    public sealed class ChorusClient
    {
        public const string DefaultApiBase = "https://api.enchor.us";
        public const string DefaultFilesBase = "https://files.enchor.us";
        public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartLink/1.0";
        public const int DefaultPerPage = 15;

        private readonly HttpClient _http;
        private readonly string _apiBase;
        private readonly string _filesBase;

        public ChorusClient(string apiBase = DefaultApiBase, string filesBase = DefaultFilesBase)
        {
            _apiBase = (apiBase ?? DefaultApiBase).TrimEnd('/');
            _filesBase = (filesBase ?? DefaultFilesBase).TrimEnd('/');
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true,
            };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        public static string BuildFileName(ChorusChart chart)
        {
            string display = ((chart.Artist ?? "").Trim() + " - " + (chart.Name ?? "").Trim()).Trim(' ', '-');
            if (!string.IsNullOrWhiteSpace(chart.Charter)) display += " [" + FormatUtil.SafeFileName(chart.Charter, 32) + "]";
            return FormatUtil.SafeFileName(display, 100) + ".sng";
        }

        public async Task<ChorusSearchResult> SearchAsync(string query, int page, int perPage = DefaultPerPage, CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            perPage = Math.Clamp(perPage, 1, 50);
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["search"] = query ?? "",
                ["page"] = page,
                ["per_page"] = perPage,
                ["source"] = "api",
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, _apiBase + "/search");
                req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return new ChorusSearchResult { Error = "Chorus search failed (HTTP " + (int)resp.StatusCode + ")." };
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var result = new ChorusSearchResult { Page = page };
                result.Found = GetInt(root, "found");
                result.OutOf = GetInt(root, "out_of");
                if (root.TryGetProperty("page", out var pageEl) && pageEl.TryGetInt32(out int rp)) result.Page = rp;
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in data.EnumerateArray())
                    {
                        var c = ParseChart(el);
                        if (c != null && !string.IsNullOrEmpty(c.Md5)) result.Items.Add(c);
                    }
                }
                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ChorusSearchResult { Error = "Chorus search timed out. Check your connection and try again." };
            }
            catch (Exception ex)
            {
                return new ChorusSearchResult { Error = "Chorus search failed: " + Friendly(ex) };
            }
        }

        private static ChorusChart ParseChart(JsonElement el)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            var c = new ChorusChart
            {
                Md5 = (GetString(el, "md5") ?? "").Trim().ToLowerInvariant(),
                Name = GetString(el, "name") ?? "",
                Artist = GetString(el, "artist") ?? "",
                Charter = GetString(el, "charter") ?? "",
                Album = GetString(el, "album") ?? "",
                Genre = GetString(el, "genre") ?? "",
                Year = GetString(el, "year") ?? "",
                LengthMs = GetInt(el, "song_length"),
                HasVideoBackground = GetBool(el, "hasVideoBackground"),
                Modchart = GetBool(el, "modchart"),
                PackName = GetString(el, "packName") ?? "",
                DiffBand = GetInt(el, "diff_band"),
                DiffGuitar = GetInt(el, "diff_guitar"),
                DiffBass = GetInt(el, "diff_bass"),
                DiffDrums = GetInt(el, "diff_drums"),
                DiffKeys = GetInt(el, "diff_keys"),
                DiffVocals = GetInt(el, "diff_vocals"),
            };
            if (el.TryGetProperty("notesData", out var nd) && nd.ValueKind == JsonValueKind.Object
                && nd.TryGetProperty("instruments", out var ins) && ins.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in ins.EnumerateArray())
                {
                    if (i.ValueKind == JsonValueKind.String)
                    {
                        string s = i.GetString();
                        if (!string.IsNullOrWhiteSpace(s) && !c.Instruments.Contains(s)) c.Instruments.Add(s);
                    }
                }
            }
            if (c.Instruments.Count == 0)
            {
                if (c.DiffGuitar >= 0) c.Instruments.Add("guitar");
                if (c.DiffBass >= 0) c.Instruments.Add("bass");
                if (c.DiffDrums >= 0) c.Instruments.Add("drums");
                if (c.DiffKeys >= 0) c.Instruments.Add("keys");
                if (c.DiffVocals >= 0) c.Instruments.Add("vocals");
            }
            // Stable order: guitar, bass, rhythm, drums, keys, vocals, then anything else.
            string[] order = { "guitar", "bass", "rhythm", "drums", "keys", "vocals" };
            c.Instruments = c.Instruments.OrderBy(x => Array.IndexOf(order, x.ToLowerInvariant()) is int idx && idx >= 0 ? idx : 99).ThenBy(x => x).ToList();
            return c;
        }

        /// <summary>Downloads a chart .sng to a temporary file and validates it. The caller publishes the file.</summary>
        public async Task<string> DownloadToTempAsync(string md5, string tempPath, IProgress<(long done, long total)> progress, CancellationToken ct = default)
        {
            md5 = (md5 ?? "").Trim().ToLowerInvariant();
            if (md5.Length != 32 || md5.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Invalid chart id.");
            string url = _filesBase + "/" + md5 + ".sng";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Referrer = new Uri("https://enchor.us/");
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    if (resp.StatusCode == HttpStatusCode.NotFound)
                        throw new InvalidOperationException("This chart's .sng file is no longer available on Chorus Encore (404).");
                    throw new InvalidOperationException("Chart download failed (HTTP " + (int)resp.StatusCode + ").");
                }
                long total = resp.Content.Headers.ContentLength ?? -1;
                Directory.CreateDirectory(Path.GetDirectoryName(tempPath));
                long done = 0;
                var buf = new byte[131072];
                using (var input = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                {
                    int r;
                    while ((r = await input.ReadAsync(buf, 0, buf.Length, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buf, 0, r, timeout.Token).ConfigureAwait(false);
                        done += r;
                        progress?.Report((done, total));
                    }
                }
                if (done < 64 || !SngReader.HasMagicFile(tempPath))
                    throw new InvalidDataException("The downloaded file is not a valid .sng chart.");
                progress?.Report((done, done));
                return tempPath;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Chart download timed out.");
            }
        }

        private static string GetString(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.String) return v.GetString();
            if (v.ValueKind == JsonValueKind.Null) return null;
            return v.ToString();
        }

        private static int GetInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) return i;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int j)) return j;
            return 0;
        }

        private static bool GetBool(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var v)) return false;
            return v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase));
        }

        private static string Friendly(Exception ex)
        {
            var inner = ex;
            while (inner.InnerException != null) inner = inner.InnerException;
            return inner.Message;
        }
    }
}
