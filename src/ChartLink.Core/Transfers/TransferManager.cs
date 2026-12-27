using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ChartLink.Core
{
    public enum TransferKind { ChorusDownload, FriendDownload, FriendUpload }

    public enum TransferState { Queued, Running, Completed, Failed, Canceled }

    public sealed class TransferSnapshot
    {
        public string Id { get; set; }
        public TransferKind Kind { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public TransferState State { get; set; }
        public long BytesDone { get; set; }
        public long BytesTotal { get; set; }
        public double SpeedBps { get; set; }
        public string Error { get; set; }
        public string LocalPath { get; set; }
        public string PeerId { get; set; }
        public string SongId { get; set; }
        public string ChorusMd5 { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime? FinishedUtc { get; set; }

        public double Fraction => BytesTotal > 0 ? Math.Max(0, Math.Min(1, (double)BytesDone / BytesTotal)) : (State == TransferState.Completed ? 1 : 0);
        public bool IsFinished => State == TransferState.Completed || State == TransferState.Failed || State == TransferState.Canceled;
    }

    public sealed class TransferTask
    {
        private readonly object _sync = new object();
        private readonly TransferSnapshot _s;
        private long _lastDone;
        private DateTime _lastSampleUtc;

        public TransferTask(TransferKind kind, string title, string subtitle)
        {
            _s = new TransferSnapshot
            {
                Id = Guid.NewGuid().ToString("N"), Kind = kind, Title = title ?? "", Subtitle = subtitle ?? "",
                State = TransferState.Queued, StartedUtc = DateTime.UtcNow, BytesTotal = -1,
            };
            _lastSampleUtc = DateTime.UtcNow;
        }

        public string Id { get { lock (_sync) return _s.Id; } }
        public CancellationTokenSource Cts { get; } = new CancellationTokenSource();

        public void SetRunning(long total = -1)
        {
            lock (_sync)
            {
                if (_s.IsFinished) return;
                _s.State = TransferState.Running;
                if (total >= 0) _s.BytesTotal = total;
                _lastSampleUtc = DateTime.UtcNow;
                _lastDone = _s.BytesDone;
            }
        }

        public void SetMeta(string peerId, string songId, string chorusMd5)
        {
            lock (_sync) { _s.PeerId = peerId; _s.SongId = songId; _s.ChorusMd5 = chorusMd5; }
        }

        public void SetTotal(long total)
        {
            lock (_sync) _s.BytesTotal = total;
        }

        public void Update(long done, long total)
        {
            lock (_sync)
            {
                if (_s.IsFinished) return;
                _s.State = TransferState.Running;
                _s.BytesDone = Math.Max(0, done);
                if (total > 0) _s.BytesTotal = total;
                var now = DateTime.UtcNow;
                double dt = (now - _lastSampleUtc).TotalSeconds;
                if (dt >= 0.2)
                {
                    double instant = Math.Max(0, (done - _lastDone) / dt);
                    _s.SpeedBps = _s.SpeedBps <= 0 ? instant : _s.SpeedBps * 0.65 + instant * 0.35;
                    _lastSampleUtc = now;
                    _lastDone = done;
                }
            }
        }

        public void Complete(string localPath, string message = null)
        {
            lock (_sync)
            {
                if (_s.IsFinished) return;
                _s.State = TransferState.Completed;
                _s.LocalPath = localPath;
                _s.SpeedBps = 0;
                _s.FinishedUtc = DateTime.UtcNow;
                if (_s.BytesTotal > 0) _s.BytesDone = _s.BytesTotal;
                if (!string.IsNullOrEmpty(message)) _s.Subtitle = message;
            }
        }

        public void Fail(string error)
        {
            lock (_sync)
            {
                if (_s.IsFinished) return;
                _s.State = TransferState.Failed;
                _s.Error = error ?? "Unknown error";
                _s.SpeedBps = 0;
                _s.FinishedUtc = DateTime.UtcNow;
            }
        }

        public void Canceled()
        {
            lock (_sync)
            {
                if (_s.IsFinished) return;
                _s.State = TransferState.Canceled;
                _s.SpeedBps = 0;
                _s.FinishedUtc = DateTime.UtcNow;
            }
        }

        public TransferSnapshot Snapshot()
        {
            lock (_sync)
            {
                return new TransferSnapshot
                {
                    Id = _s.Id, Kind = _s.Kind, Title = _s.Title, Subtitle = _s.Subtitle, State = _s.State,
                    BytesDone = _s.BytesDone, BytesTotal = _s.BytesTotal, SpeedBps = _s.SpeedBps, Error = _s.Error,
                    LocalPath = _s.LocalPath, PeerId = _s.PeerId, SongId = _s.SongId, ChorusMd5 = _s.ChorusMd5,
                    StartedUtc = _s.StartedUtc, FinishedUtc = _s.FinishedUtc,
                };
            }
        }
    }

    /// <summary>Owns all background downloads/uploads, tracks progress, and raises Completed for rescans.</summary>
    public sealed class TransferManager : IDisposable
    {
        private readonly object _sync = new object();
        private readonly List<TransferTask> _tasks = new List<TransferTask>();
        private readonly Dictionary<string, TransferTask> _byId = new Dictionary<string, TransferTask>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ConcurrentQueue<TransferTask>> _activeUploads = new ConcurrentDictionary<string, ConcurrentQueue<TransferTask>>();
        private readonly SemaphoreSlim _downloadSlots = new SemaphoreSlim(3);
        private readonly ChorusClient _chorus;
        private readonly PeerService _peers;
        private readonly InstalledChartStore _installed;

        /// <summary>Raised after any download finishes successfully (local path, kind).</summary>
        public event Action<string, TransferKind> DownloadCompleted;

        public TransferManager(ChorusClient chorus, PeerService peers, InstalledChartStore installed, string defaultInstallDir)
        {
            _chorus = chorus;
            _peers = peers;
            _installed = installed;
            DefaultInstallDir = defaultInstallDir;
            _peers.UploadStarted += OnUploadStarted;
            _peers.UploadProgress += OnUploadProgress;
            _peers.UploadFinished += OnUploadFinished;
        }

        public string DefaultInstallDir { get; set; }

        public List<TransferSnapshot> GetTasks()
        {
            lock (_sync) return _tasks.Select(t => t.Snapshot()).OrderByDescending(t => t.StartedUtc).ToList();
        }

        public int ActiveCount
        {
            get { lock (_sync) return _tasks.Count(t => !t.Snapshot().IsFinished); }
        }

        public TransferTask StartChorusDownload(ChorusChart chart, string installDir = null)
        {
            var task = new TransferTask(TransferKind.ChorusDownload, chart.DisplayName,
                "Chorus Encore · " + FormatUtil.Duration(chart.LengthMs) + (string.IsNullOrWhiteSpace(chart.Charter) ? "" : " · " + chart.Charter));
            task.SetMeta(null, null, chart.Md5);
            Add(task);
            string dir = string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir;
            _ = Task.Run(() => RunChorusAsync(task, chart, dir));
            return task;
        }

        private async Task RunChorusAsync(TransferTask task, ChorusChart chart, string installDir)
        {
            string part = null;
            bool acquired = false;
            try
            {
                await _downloadSlots.WaitAsync(task.Cts.Token).ConfigureAwait(false);
                acquired = true;
                task.SetRunning(-1);
                Directory.CreateDirectory(installDir);
                string incoming = Path.Combine(installDir, ".chartlink-incoming");
                Directory.CreateDirectory(incoming);
                part = Path.Combine(incoming, Guid.NewGuid().ToString("N") + ".part");
                var progress = new Progress<(long done, long total)>(p => { if (p.total > 0) task.Update(p.done, p.total); else task.Update(p.done, -1); });
                await _chorus.DownloadToTempAsync(chart.Md5, part, progress, task.Cts.Token).ConfigureAwait(false);
                string fileName = ChorusClient.BuildFileName(chart);
                string final = ArchiveUtil.PublishFile(part, installDir, fileName, "chorus-" + chart.Md5);
                part = null;
                _installed.Record(chart.Md5, chart.DisplayName, final);
                task.Complete(final);
                try { DownloadCompleted?.Invoke(final, TransferKind.ChorusDownload); } catch { }
            }
            catch (OperationCanceledException) { task.Canceled(); }
            catch (Exception ex) { task.Fail(Friendly(ex)); }
            finally
            {
                if (part != null) ArchiveUtil.TryDelete(part);
                if (acquired) _downloadSlots.Release();
            }
        }

        public TransferTask StartFriendDownload(PeerView peer, SongItem song, string installDir = null)
        {
            string peerName = peer?.Info?.Name ?? "friend";
            var task = new TransferTask(TransferKind.FriendDownload, song.DisplayName, "from " + peerName);
            task.SetMeta(peer?.Info?.PeerId, song.Id, null);
            Add(task);
            string dir = string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir;
            _ = Task.Run(() => RunFriendAsync(task, peer, song, dir));
            return task;
        }

        private async Task RunFriendAsync(TransferTask task, PeerView peer, SongItem song, string installDir)
        {
            bool acquired = false;
            try
            {
                await _downloadSlots.WaitAsync(task.Cts.Token).ConfigureAwait(false);
                acquired = true;
                task.SetRunning(song.Size > 0 ? song.Size : -1);
                var progress = new Progress<(long done, long total)>(p => task.Update(p.done, p.total));
                var result = await _peers.DownloadSongAsync(peer, song, installDir, progress, task.Cts.Token).ConfigureAwait(false);
                task.Complete(result.LocalPath, "from " + (peer.Info?.Name ?? "friend") + " · saved");
                try { DownloadCompleted?.Invoke(result.LocalPath, TransferKind.FriendDownload); } catch { }
            }
            catch (OperationCanceledException) { task.Canceled(); }
            catch (Exception ex) { task.Fail(Friendly(ex)); }
            finally
            {
                if (acquired) _downloadSlots.Release();
            }
        }

        private void OnUploadStarted(SongItem item, long total)
        {
            var task = new TransferTask(TransferKind.FriendUpload, item.DisplayName, "Sharing with a friend");
            task.SetMeta(null, item.Id, null);
            task.SetRunning(total);
            Add(task);
            var q = _activeUploads.GetOrAdd(item.Id ?? "", _ => new ConcurrentQueue<TransferTask>());
            q.Enqueue(task);
        }

        private void OnUploadProgress(SongItem item, long done, long total)
        {
            if (item?.Id == null) return;
            if (_activeUploads.TryGetValue(item.Id, out var q) && q.TryPeek(out var task)) task.Update(done, total);
        }

        private void OnUploadFinished(SongItem item, Exception error)
        {
            if (item?.Id == null) return;
            if (_activeUploads.TryGetValue(item.Id, out var q) && q.TryDequeue(out var task))
            {
                if (error == null)
                {
                    task.Complete(item.LocalPath, "Shared successfully");
                    try { DownloadCompleted?.Invoke(item.LocalPath, TransferKind.FriendUpload); } catch { }
                }
                else if (error is OperationCanceledException) task.Canceled();
                else task.Fail(Friendly(error));
            }
        }

        private void Add(TransferTask task)
        {
            lock (_sync)
            {
                _tasks.Insert(0, task);
                _byId[task.Id] = task;
                // Keep history bounded.
                if (_tasks.Count > 120)
                {
                    for (int i = _tasks.Count - 1; i >= 0 && _tasks.Count > 100; i--)
                    {
                        if (_tasks[i].Snapshot().IsFinished)
                        {
                            _byId.Remove(_tasks[i].Id);
                            _tasks.RemoveAt(i);
                        }
                    }
                }
            }
        }

        public void Cancel(string id)
        {
            TransferTask task;
            lock (_sync) _byId.TryGetValue(id ?? "", out task);
            if (task == null) return;
            var snap = task.Snapshot();
            if (!snap.IsFinished) { try { task.Cts.Cancel(); } catch { } }
        }

        public void ClearFinished()
        {
            lock (_sync)
            {
                for (int i = _tasks.Count - 1; i >= 0; i--)
                {
                    if (_tasks[i].Snapshot().IsFinished)
                    {
                        _byId.Remove(_tasks[i].Id);
                        _tasks.RemoveAt(i);
                    }
                }
            }
        }

        private static string Friendly(Exception ex)
        {
            var e = ex;
            while (e is AggregateException ae && ae.InnerException != null) e = ae.InnerException;
            while (e.InnerException != null && (e is IOException || e is System.Net.Http.HttpRequestException)) e = e.InnerException;
            return string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
        }

        public void Dispose()
        {
            _peers.UploadStarted -= OnUploadStarted;
            _peers.UploadProgress -= OnUploadProgress;
            _peers.UploadFinished -= OnUploadFinished;
            lock (_sync)
            {
                foreach (var t in _tasks) { try { if (!t.Snapshot().IsFinished) t.Cts.Cancel(); } catch { } }
            }
        }
    }
}

