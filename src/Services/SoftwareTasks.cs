using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace CpaManager
{
    public sealed class SoftwareJob
    {
        public string Page;
        public string RowId;
        public SoftwareJobKind Kind;
        internal Action<Action<SoftwareTaskEvent>, DownloadControl> Task;
        internal Action<SoftwareJob, SoftwareTaskEvent> Callback;
        public DownloadControl Control = new DownloadControl();
        public bool Started;
        public bool CancelRequested;

        public string Key
        {
            get { return Page + "\0" + RowId; }
        }
    }

    public sealed class SoftwareTasks
    {
        private sealed class QueuedEvent
        {
            public SoftwareJob Job;
            public SoftwareTaskEvent Event;
        }

        private readonly Dictionary<string, SoftwareJob> _jobs = new Dictionary<string, SoftwareJob>(StringComparer.Ordinal);
        private readonly Queue<SoftwareJob> _waitingCheck = new Queue<SoftwareJob>();
        private readonly Queue<SoftwareJob> _waitingDownload = new Queue<SoftwareJob>();
        private int _activeCheck = 0;
        private int _activeDownload = 0;
        private readonly int _checkLimit;
        private readonly ConcurrentQueue<QueuedEvent> _events = new ConcurrentQueue<QueuedEvent>();

        public SoftwareTasks(int checkWorkers)
        {
            _checkLimit = Math.Max(1, checkWorkers);
        }

        public SoftwareJob GetJob(string page, string rowId)
        {
            SoftwareJob job;
            return _jobs.TryGetValue(page + "\0" + rowId, out job) ? job : null;
        }

        public bool Contains(string page, string rowId)
        {
            return _jobs.ContainsKey(page + "\0" + rowId);
        }

        internal bool Submit(string page, string rowId, SoftwareJobKind kind, Action<Action<SoftwareTaskEvent>, DownloadControl> task,
            Action<SoftwareJob, SoftwareTaskEvent> callback)
        {
            string key = page + "\0" + rowId;
            if (_jobs.ContainsKey(key)) return false;
            SoftwareJob job = new SoftwareJob();
            job.Page = page;
            job.RowId = rowId;
            job.Kind = kind;
            job.Task = task;
            job.Callback = callback;
            _jobs[key] = job;
            if (kind == SoftwareJobKind.Check) _waitingCheck.Enqueue(job);
            else _waitingDownload.Enqueue(job);
            callback(job, SoftwareTaskEvent.Queued);
            Start(kind);
            return true;
        }

        private void Start(SoftwareJobKind kind)
        {
            bool check = kind == SoftwareJobKind.Check;
            Queue<SoftwareJob> queue = check ? _waitingCheck : _waitingDownload;
            int limit = check ? _checkLimit : 1;
            while (queue.Count > 0 && (check ? _activeCheck : _activeDownload) < limit)
            {
                SoftwareJob job = queue.Dequeue();
                if (job.Control.IsCancelled)
                {
                    _jobs.Remove(job.Key);
                    job.Control.Dispose();
                    continue;
                }
                job.Started = true;
                if (check) _activeCheck++;
                else _activeDownload++;
                job.Callback(job, SoftwareTaskEvent.Started);

                Thread t = new Thread(delegate()
                {
                    Action<SoftwareTaskEvent> emit = message => _events.Enqueue(new QueuedEvent { Job = job, Event = message });
                    try
                    {
                        if (job.Kind == SoftwareJobKind.Download)
                            job.Control.TransferProgress = progress => emit(SoftwareTaskEvent.TransferProgress(progress));
                        job.Task(emit, job.Control);
                    }
                    catch (DownloadCancelled dc)
                    {
                        emit(SoftwareTaskEvent.Cancelled(dc.Message));
                    }
                    catch (Exception ex)
                    {
                        emit(SoftwareTaskEvent.Error(ex.Message));
                    }
                    finally
                    {
                        job.Control.Finish();
                        emit(SoftwareTaskEvent.Done);
                    }
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        public void Drain()
        {
            QueuedEvent qe;
            while (_events.TryDequeue(out qe))
            {
                SoftwareJob current;
                if (!_jobs.TryGetValue(qe.Job.Key, out current) || !ReferenceEquals(current, qe.Job))
                {
                    continue;
                }
                if (qe.Event.Kind == SoftwareEventKind.Done)
                {
                    _jobs.Remove(qe.Job.Key);
                    if (qe.Job.Kind == SoftwareJobKind.Check) _activeCheck--;
                    else _activeDownload--;
                    try
                    {
                        qe.Job.Callback(qe.Job, qe.Event);
                    }
                    finally
                    {
                        try { qe.Job.Control.Dispose(); } catch { }
                        Start(qe.Job.Kind);
                    }
                }
                else if (qe.Event.DeliverAfterCancellation || !qe.Job.Control.IsCancelled)
                {
                    qe.Job.Callback(qe.Job, qe.Event);
                }
            }
        }

        public bool CancelPage(string page)
        {
            bool accepted = true;
            List<SoftwareJob> snapshot = new List<SoftwareJob>(_jobs.Values);
            for (int i = 0; i < snapshot.Count; i++)
            {
                SoftwareJob job = snapshot[i];
                if (job.Page != page) continue;
                job.CancelRequested = true;
                if (!job.Started)
                {
                    RemoveFromQueue(job.Kind == SoftwareJobKind.Check ? _waitingCheck : _waitingDownload, job);
                    _jobs.Remove(job.Key);
                    job.Control.RequestCancel();
                    job.Control.Finish();
                    try
                    {
                        job.Callback(job, SoftwareTaskEvent.Cancelled("排队任务已取消。"));
                        job.Callback(job, SoftwareTaskEvent.Done);
                    }
                    finally
                    {
                        try { job.Control.Dispose(); } catch { }
                    }
                }
                else if (!job.Control.RequestCancel())
                {
                    accepted = false;
                }
            }
            return accepted;
        }

        private static void RemoveFromQueue(Queue<SoftwareJob> queue, SoftwareJob target)
        {
            int count = queue.Count;
            for (int i = 0; i < count; i++)
            {
                SoftwareJob item = queue.Dequeue();
                if (!ReferenceEquals(item, target)) queue.Enqueue(item);
            }
        }

        public bool HasPage(string page, SoftwareJobKind? kind = null)
        {
            foreach (SoftwareJob job in _jobs.Values)
            {
                if (job.Page == page && (kind == null || job.Kind == kind)) return true;
            }
            return false;
        }
    }
}
