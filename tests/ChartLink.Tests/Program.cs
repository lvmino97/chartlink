using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChartLink.Core;

namespace ChartLink.Tests
{
    internal static class Program
    {
        private static int _failed;
        private static int _passed;

        private static async Task<int> Main(string[] args)
        {
            string root = Path.Combine(Path.GetTempPath(), "chartlink-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            try
            {
                string only = args.Length > 0 ? args[0].ToLowerInvariant() : "all";
                if (only == "all" || only == "unit") await RunUnitTests(root).ConfigureAwait(false);
                if ((only == "all" || only == "chorus") && Environment.GetEnvironmentVariable("CHARTLINK_SKIP_NET") != "1") await RunChorusTests(root).ConfigureAwait(false);
                if (only == "all" || only == "sharing")
                {
                    string relay = Environment.GetEnvironmentVariable("CHARTLINK_TEST_RELAY");
                    if (string.IsNullOrEmpty(relay)) Console.WriteLine("SKIP sharing tests: CHARTLINK_TEST_RELAY is not set");
                    else await RunSharingTests(root, relay).ConfigureAwait(false);
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            Console.WriteLine();
            Console.WriteLine($"RESULT passed={_passed} failed={_failed}");
            return _failed == 0 ? 0 : 1;
        }

        private static void Check(bool cond, string name)
        {
            if (cond) { _passed++; Console.WriteLine("PASS " + name); }
            else { _failed++; Console.WriteLine("FAIL " + name); }
        }

        private static void Section(string name) => Console.WriteLine("\n== " + name + " ==");

        // ------------------------------------------------------------ synthetic song helpers

        public static byte[] BuildSng(string name, string artist, string charter, int songLengthMs, int payloadBytes, int seed = 1)
        {
            var meta = new (string k, string v)[]
            {
                ("name", name), ("artist", artist), ("charter", charter), ("album", "Test Album"),
                ("genre", "Test"), ("year", "2026"), ("song_length", songLengthMs.ToString()), ("diff_guitar", "3"),
            };
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(Encoding.ASCII.GetBytes("SNGPKG"));
            bw.Write((uint)1);
            bw.Write(new byte[16]);
            using var metaMs = new MemoryStream();
            using (var mbw = new BinaryWriter(metaMs, Encoding.UTF8, leaveOpen: true))
            {
                mbw.Write((ulong)meta.Length);
                foreach (var (k, v) in meta)
                {
                    var kb = Encoding.UTF8.GetBytes(k); mbw.Write((uint)kb.Length); mbw.Write(kb);
                    var vb = Encoding.UTF8.GetBytes(v); mbw.Write((uint)vb.Length); mbw.Write(vb);
                }
            }
            var metaBytes = metaMs.ToArray();
            bw.Write((ulong)metaBytes.Length);
            bw.Write(metaBytes);
            // Empty index, empty data block, then synthetic opaque payload (not read by the header parser).
            bw.Write((ulong)8);
            bw.Write((ulong)0);
            bw.Write((ulong)payloadBytes);
            bw.Flush();
            var header = ms.ToArray();
            var rnd = new Random(seed);
            var payload = new byte[payloadBytes];
            rnd.NextBytes(payload);
            var all = new byte[header.Length + payload.Length];
            Buffer.BlockCopy(header, 0, all, 0, header.Length);
            Buffer.BlockCopy(payload, 0, all, header.Length, payload.Length);
            return all;
        }

        public static string MakeSng(string dir, string fileName, string name, string artist, string charter, int payloadBytes, int seed)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, BuildSng(name, artist, charter, 180000 + seed * 1000, payloadBytes, seed));
            return path;
        }

        public static string MakeFolderSong(string parent, string folderName, string name, string artist)
        {
            string dir = Path.Combine(parent, folderName);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "song.ini"), $"[song]\nname = {name}\nartist = {artist}\ncharter = FolderCharter\nsong_length = 123000\n");
            File.WriteAllText(Path.Combine(dir, "notes.chart"), "// synthetic chart\n");
            var audio = new byte[20000];
            new Random(42).NextBytes(audio);
            File.WriteAllBytes(Path.Combine(dir, "song.ogg"), audio);
            return dir;
        }

        private static async Task WaitUntil(Func<bool> condition, int timeoutMs, string what)
        {
            var start = DateTime.UtcNow;
            while (!condition())
            {
                if ((DateTime.UtcNow - start).TotalMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        // ------------------------------------------------------------ tests

        private static Task RunUnitTests(string root)
        {
            Section("unit: SNG + library indexing");
            string songsA = Path.Combine(root, "unit", "songsA");
            Directory.CreateDirectory(songsA);
            MakeSng(songsA, "alpha.sng", "Alpha", "Band One", "CharterA", 50000, 1);
            MakeSng(songsA, "beta.sng", "Beta", "Band Two", "CharterB", 90000, 2);
            MakeFolderSong(songsA, "Folder Song", "Folder Hit", "Folder Band");
            File.WriteAllText(Path.Combine(songsA, "not-a-song.sng"), "junk");

            var lib = new SongLibrary(Path.Combine(root, "unit", "cache.json"));
            var res = lib.RefreshAsync(new[] { songsA }).GetAwaiter().GetResult();
            Check(res.Total == 3, "library indexes 2 SNG + 1 folder, skips junk");
            Check(lib.Count == 3 && lib.Snapshot().Any(s => s.Title == "Alpha" && s.Artist == "Band One" && s.DurationMs == 181000), "SNG metadata parsed");
            Check(lib.Snapshot().Any(s => s.Kind == "folder" && s.Title == "Folder Hit" && s.Artist == "Folder Band"), "folder metadata parsed from song.ini");
            Check(lib.Snapshot().All(s => s.Id.StartsWith("s-") || s.Id.StartsWith("d-")), "stable ids assigned");
            string rev1 = lib.Revision;
            var res2 = lib.RefreshAsync(new[] { songsA }).GetAwaiter().GetResult();
            Check(res2.Added == 0 && res2.Removed == 0 && lib.Revision == rev1, "cached refresh is stable");
            Check(res2.Seconds < 1.0, "cached refresh is fast (" + res2.Seconds.ToString("0.000") + "s)");

            // Cache reload should reproduce the same revision, and refreshing from a reloaded cache must not fail.
            var libReload = new SongLibrary(Path.Combine(root, "unit", "cache.json"));
            Check(libReload.Count == 3 && libReload.Revision == rev1, "cache reload reproduces index");
            bool reloadRefreshOk = false;
            try
            {
                var res3 = libReload.RefreshAsync(new[] { songsA }).GetAwaiter().GetResult();
                reloadRefreshOk = res3.Total == 3 && res3.Added == 0 && res3.Removed == 0 && libReload.Revision == rev1;
            }
            catch (Exception ex) { Console.WriteLine("  reload refresh error: " + ex.Message); }
            Check(reloadRefreshOk, "refresh after cache reload reuses cached songs");

            // Same SNG content in another folder must yield the same file id.
            string songsB = Path.Combine(root, "unit", "songsB");
            Directory.CreateDirectory(songsB);
            File.Copy(Path.Combine(songsA, "alpha.sng"), Path.Combine(songsB, "renamed.sng"));
            var libB = new SongLibrary(Path.Combine(root, "unit", "cacheB.json"));
            libB.RefreshAsync(new[] { songsB }).GetAwaiter().GetResult();
            string idA = lib.Snapshot().First(s => s.Title == "Alpha").Id;
            string idB = libB.Snapshot().First(s => s.Title == "Alpha").Id;
            Check(idA == idB, "identical SNG files have the same id regardless of file name");

            Section("unit: archive safety + folder packaging");
            string zipDir = Path.Combine(root, "unit", "zips");
            var folderItem = lib.Snapshot().First(s => s.Kind == "folder");
            string zipPath = Path.Combine(zipDir, "pack.zip");
            Directory.CreateDirectory(zipDir);
            ArchiveUtil.CreateZipFromFolder(folderItem.LocalPath, zipPath);
            string installDir = Path.Combine(root, "unit", "install");
            string extracted = ArchiveUtil.ExtractZipToNewFolder(zipPath, installDir, "Folder Hit.zip");
            Check(Directory.Exists(extracted) && File.Exists(Path.Combine(extracted, "notes.chart")) && File.Exists(Path.Combine(extracted, "song.ini")), "folder zip extracts into install dir");
            // Zip-slip attempt.
            string evilZip = Path.Combine(zipDir, "evil.zip");
            using (var fs = File.Create(evilZip))
            using (var za = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var sw = new StreamWriter(za.CreateEntry("../escape.txt").Open())) sw.Write("nope");
                using (var sw2 = new StreamWriter(za.CreateEntry("notes.chart").Open())) sw2.Write("x");
                using (var sw3 = new StreamWriter(za.CreateEntry("song.ini").Open())) sw3.Write("name = evil");
                using (var sw4 = new StreamWriter(za.CreateEntry("song.ogg").Open())) sw4.Write("audio");
            }
            bool rejected = false;
            try { ArchiveUtil.ExtractZipToNewFolder(evilZip, installDir, "Evil"); } catch (InvalidDataException) { rejected = true; }
            Check(rejected && !File.Exists(Path.Combine(installDir, "..", "escape.txt")), "zip-slip path is rejected");
            Check(FormatUtil.SafeFileName("AC/DC: Back? <Live>") == "AC DC Back Live", "filename sanitizer strips invalid characters");

            Section("unit: game folder detection");
            string fakeRoot = Path.Combine(root, "fakegame");
            string fakeData = Path.Combine(fakeRoot, "PlayerData");
            Directory.CreateDirectory(Path.Combine(fakeData, "Songs"));
            File.WriteAllText(Path.Combine(fakeData, "settings.ini"), "[directories]\npath0 = " + Path.Combine(root, "extra", "Metal") + "\npath1 = \n");
            var gf = GameFolders.Resolve(fakeRoot);
            Check(gf.DataRoot.Equals(fakeData, StringComparison.OrdinalIgnoreCase), "portable PlayerData detected");
            Check(gf.InstallDir.EndsWith(Path.Combine("Songs", "ChartLink"), StringComparison.OrdinalIgnoreCase), "install dir under portable Songs");
            Check(gf.LibraryRoots.Any(r => r.EndsWith("Metal", StringComparison.OrdinalIgnoreCase)), "custom [directories] path read");
            return Task.CompletedTask;
        }

        private static async Task RunChorusTests(string root)
        {
            Section("chorus: search + download");
            var chorus = new ChorusClient();
            var r = await chorus.SearchAsync("linkin park in the end", 1, 5).ConfigureAwait(false);
            Check(r.Ok && r.Items.Count > 0 && r.Found > 0, "chorus search returns results (found=" + r.Found + ")");
            if (!r.Ok) { Console.WriteLine("  error: " + r.Error); return; }
            var first = r.Items.OrderByDescending(c => c.Instruments.Count).First();
            Check(first.Md5.Length == 32 && first.Instruments.Count > 0, "chart metadata includes md5 + instruments: " + string.Join(",", first.Instruments));
            string dir = Path.Combine(root, "chorus", "install");
            string part = Path.Combine(dir, ".chartlink-incoming", "test.part");
            var last = (done: 0L, total: -1L);
            var progress = new Progress<(long done, long total)>(p => last = p);
            await chorus.DownloadToTempAsync(first.Md5, part, progress).ConfigureAwait(false);
            var fi = new FileInfo(part);
            Check(fi.Length > 100000 && SngReader.HasMagicFile(part), "downloaded .sng from files.enchor.us (" + FormatUtil.Bytes(fi.Length) + ")");
            var meta = SngReader.ReadMetadataFile(part);
            Check(meta != null && meta.ContainsKey("name"), "downloaded .sng has parseable metadata: " + (meta != null && meta.TryGetValue("name", out var n) ? n : "?"));
            string final = ArchiveUtil.PublishFile(part, dir, ChorusClient.BuildFileName(first), "chorus-" + first.Md5);
            Check(File.Exists(final), "downloaded .sng published as " + Path.GetFileName(final));
            var lib = new SongLibrary(Path.Combine(dir, "cache.json"));
            await lib.RefreshAsync(new[] { dir }).ConfigureAwait(false);
            Check(lib.Count == 1 && lib.Snapshot().First().Kind == "sng", "library indexes the downloaded chart");
        }

        private static async Task RunSharingTests(string root, string relayUrl)
        {
            Section("sharing: relay + direct + fallback");
            string baseDir = Path.Combine(root, "sharing");
            string songsA = Path.Combine(baseDir, "A", "songs");
            string installB = Path.Combine(baseDir, "B", "songs", "ChartLink");
            Directory.CreateDirectory(songsA);
            Directory.CreateDirectory(installB);
            MakeSng(songsA, "one.sng", "Direct Song", "Peer A", "Tester", 300000, 11);
            MakeSng(songsA, "two.sng", "Relay Song", "Peer A", "Tester", 250000, 12);
            MakeFolderSong(songsA, "Packed Folder Song", "Packed Song", "Peer A");

            var libA = new SongLibrary(Path.Combine(baseDir, "A", "cache.json"));
            await libA.RefreshAsync(new[] { songsA }).ConfigureAwait(false);
            var libB = new SongLibrary(Path.Combine(baseDir, "B", "cache.json"));
            await libB.RefreshAsync(new[] { Path.Combine(baseDir, "B", "songs") }).ConfigureAwait(false);
            Check(libA.Count == 3 && libB.Count == 0, "peer libraries prepared");

            var relayHealthClient = new RelayClient(relayUrl);
            var health = await relayHealthClient.HealthAsync().ConfigureAwait(false);
            Check(health.Ok && health.Service == "chartlink-relay", "relay health endpoint responds");

            string room = "test-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            using var svcA = new PeerService(libA);
            using var svcB = new PeerService(libB);
            var optA = new PeerOptions
            {
                RelayUrl = relayUrl, Room = room, PeerId = "peer-a-" + room, DisplayName = "Alice", DirectPort = 15444,
                EnableSharing = true, EnableRelay = true, EnableRelayFallback = true, EnableLanDiscovery = false, EnableDirectTransfers = true, Version = "test",
            };
            var optB = new PeerOptions
            {
                RelayUrl = relayUrl, Room = room, PeerId = "peer-b-" + room, DisplayName = "Bob", DirectPort = 15445,
                EnableSharing = true, EnableRelay = true, EnableRelayFallback = true, EnableLanDiscovery = false, EnableDirectTransfers = true, Version = "test",
            };
            svcA.ApplyOptions(optA);
            await WaitUntil(() => svcA.DirectServerRunning, 5000, "A direct server").ConfigureAwait(false);
            svcB.ApplyOptions(optB);
            await WaitUntil(() => svcB.DirectServerRunning, 5000, "B direct server").ConfigureAwait(false);
            await WaitUntil(() => svcA.RelayOnline && svcB.RelayOnline, 10000, "relay registration").ConfigureAwait(false);

            PeerView peerAonB = null;
            await WaitUntil(() => (peerAonB = svcB.GetPeer(optA.PeerId)) != null && peerAonB.Library != null && peerAonB.Library.Items.Count == 3, 15000, "B sees A's catalog").ConfigureAwait(false);
            Check(peerAonB.Library.Revision == libA.Revision, "friend catalog revision matches");
            Check(peerAonB.Library.GetMissing(libB).Count == 3, "missing-song calculation sees all 3 songs");

            var directSong = peerAonB.Library.Items.First(i => i.Title == "Direct Song");
            var progressB = new Progress<(long done, long total)>();
            var direct = await svcB.DownloadSongAsync(peerAonB, directSong, installB, progressB).ConfigureAwait(false);
            Check(direct.Kind == "sng" && File.Exists(direct.LocalPath) && new FileInfo(direct.LocalPath).Length == directSong.Size, "direct SNG download saved (" + FormatUtil.Bytes(directSong.Size) + ")");
            var originalBytes = File.ReadAllBytes(Path.Combine(songsA, "one.sng"));
            Check(File.ReadAllBytes(direct.LocalPath).SequenceEqual(originalBytes), "direct SNG bytes are identical");

            var folderSong = peerAonB.Library.Items.First(i => i.Kind == "folder");
            var folderDl = await svcB.DownloadSongAsync(peerAonB, folderSong, installB, progressB).ConfigureAwait(false);
            Check(folderDl.Kind == "folder" && Directory.Exists(folderDl.LocalPath) && File.Exists(Path.Combine(folderDl.LocalPath, "notes.chart")) && File.Exists(Path.Combine(folderDl.LocalPath, "song.ogg")), "folder song zipped, transferred and extracted");

            // Force the relay tunnel: peer B disables direct transfers and fetches B's view again.
            await libB.RefreshAsync(new[] { Path.Combine(baseDir, "B", "songs") }).ConfigureAwait(false);
            Check(libB.Count == 2, "B's library sees the two direct-downloaded songs");
            var optB2 = svcB.Options;
            optB2.EnableDirectTransfers = false;
            svcB.ApplyOptions(optB2);
            await WaitUntil(() => svcB.RelayOnline, 10000, "B re-registration").ConfigureAwait(false);
            await WaitUntil(() => (peerAonB = svcB.GetPeer(optA.PeerId)) != null && peerAonB.Library != null && peerAonB.Library.Items.Count == 3, 15000, "B sees A's catalog again").ConfigureAwait(false);
            var relaySong = peerAonB.Library.Items.First(i => i.Title == "Relay Song");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var relayDl = await svcB.DownloadSongAsync(peerAonB, relaySong, installB, progressB).ConfigureAwait(false);
            sw.Stop();
            Check(relayDl.Kind == "sng" && File.Exists(relayDl.LocalPath), "relay fallback download succeeded in " + sw.ElapsedMilliseconds + " ms");
            Check(File.ReadAllBytes(relayDl.LocalPath).SequenceEqual(File.ReadAllBytes(Path.Combine(songsA, "two.sng"))), "relay fallback bytes are identical");

            // Manual direct friend (no room) path: a fresh service with no relay adds Alice explicitly.
            using var svcC = new PeerService(libB);
            svcC.ApplyOptions(new PeerOptions { PeerId = "peer-c-" + room, DisplayName = "Carol", EnableSharing = false, EnableRelay = false, EnableDirectTransfers = true, DirectPort = 15446 });
            string addErr = await svcC.AddManualPeerAsync("127.0.0.1:" + optA.DirectPort).ConfigureAwait(false);
            Check(addErr == null, "manual direct friend added without relay" + (addErr == null ? "" : " (" + addErr + ")"));
            PeerView manualPeer = null;
            await WaitUntil(() => (manualPeer = svcC.GetPeer(optA.PeerId)) != null && manualPeer.Library != null, 10000, "manual peer catalog").ConfigureAwait(false);
            Check(manualPeer.Manual && manualPeer.Library.Items.Count == 3, "manual peer catalog downloaded");
            var manualDl = await svcC.DownloadSongAsync(manualPeer, manualPeer.Library.Items.First(i => i.Title == "Relay Song"), installB, progressB).ConfigureAwait(false);
            Check(manualDl.Kind == "sng" && File.Exists(manualDl.LocalPath), "manual peer download succeeded (saved as " + Path.GetFileName(manualDl.LocalPath) + ")");

            // Canceled/unknown transfer should produce a clean error, not hang.
            bool badFailed = false;
            try { await svcA.DownloadSongAsync(manualPeer, new SongItem { Id = "s-missing", Title = "Nope", FileName = "nope.sng" }, installB, progressB).ConfigureAwait(false); }
            catch (Exception) { badFailed = true; }
            Check(badFailed, "unknown song download fails cleanly");
        }
    }
}
