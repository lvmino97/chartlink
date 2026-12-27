using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChartLink.Core;

namespace ChartLink.TestPeer
{
    /// <summary>Headless ChartLink peer used to test the Friend Sharing UI with a real Clone Hero client.</summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            var opt = ParseArgs(args);
            string relay = Get(opt, "relay", "http://127.0.0.1:8765");
            string room = Get(opt, "room", "");
            string peerId = Get(opt, "peer-id", "test-peer-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string name = Get(opt, "name", "Test Friend");
            string songsDir = Get(opt, "songs", Path.Combine(Path.GetTempPath(), "chartlink-testpeer-songs"));
            int port = int.Parse(Get(opt, "port", "15600"));
            int seconds = int.Parse(Get(opt, "seconds", "3600"));
            bool relayOnlyRegister = opt.ContainsKey("relay-only-register");
            bool relayOnlyTransfers = opt.ContainsKey("relay-only");
            Directory.CreateDirectory(songsDir);
            if (!Directory.Exists(songsDir) || !Directory.EnumerateFiles(songsDir, "*", SearchOption.AllDirectories).Any())
            {
                Console.Error.WriteLine("Songs dir is empty: " + songsDir);
                return 2;
            }
            var lib = new SongLibrary(Path.Combine(Path.GetTempPath(), "chartlink-testpeer-cache-" + peerId + ".json"));
            var res = await lib.RefreshAsync(new[] { songsDir }).ConfigureAwait(false);
            Console.WriteLine($"Test peer '{name}' id={peerId} indexed {res.Total} songs (revision {lib.Revision})");
            if (opt.ContainsKey("index-only"))
            {
                Console.WriteLine($"added={res.Added} removed={res.Removed} skipped={res.Skipped} seconds={res.Seconds:F2}");
                foreach (var s in lib.Snapshot().Take(5)) Console.WriteLine($"  {s.Id}  {s.DisplayName}  [{s.Charter}]  {FormatUtil.Duration(s.DurationMs)}  {FormatUtil.Bytes(s.Size)}  {s.Kind}");
                Console.WriteLine("kinds: " + string.Join(", ", lib.Snapshot().GroupBy(s => s.Kind).Select(g => g.Key + "=" + g.Count())));
                return 0;
            }
            using var svc = new PeerService(lib);
            svc.UploadStarted += (item, total) => Console.WriteLine($"  serving: {item.DisplayName} ({FormatUtil.Bytes(total)})");
            svc.UploadFinished += (item, ex) => Console.WriteLine(ex == null ? $"  served:  {item.DisplayName}" : $"  serve failed: {item.DisplayName}: {ex.Message}");
            svc.ApplyOptions(new PeerOptions
            {
                RelayUrl = relay, Room = room, PeerId = peerId, DisplayName = name, DirectPort = port,
                EnableSharing = true, EnableRelay = true, EnableRelayFallback = true, EnableLanDiscovery = true,
                EnableDirectTransfers = !relayOnlyTransfers, Version = "1.0.0-test",
            });
            Console.WriteLine($"Registered room='{room}' relay='{relay}' directPort={svc.DirectPort}. Ctrl+C to stop.");
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                await Task.Delay(10000).ConfigureAwait(false);
                var peers = svc.GetPeers();
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] relay={svc.RelayStatus} | peers={string.Join(", ", peers.Select(p => p.Info.Name + "(" + (p.Library?.Items.Count ?? -1) + ")"))}");
            }
            return 0;
        }

        private static Dictionary<string, string> ParseArgs(string[] args)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) continue;
                string key = args[i].Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { d[key] = args[++i]; }
                else d[key] = "1";
            }
            return d;
        }

        private static string Get(Dictionary<string, string> d, string key, string fallback) => d.TryGetValue(key, out var v) ? v : fallback;
    }
}
