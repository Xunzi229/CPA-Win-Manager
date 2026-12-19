using System;
using System.Collections.Generic;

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
        internal bool DownloadOnly;
        internal string DownloadDirectory;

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
        private readonly TaskEventQueue<QueuedEvent> _events;

        public SoftwareTasks(int checkWorkers) : this(checkWorkers, null) { }

        internal SoftwareTasks(int checkWorkers, Action<Action> post)
        {
            _checkLimit = Math.Max(1, checkWorkers);
            _events = new TaskEventQueue<QueuedEvent>(post, Receive);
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
                    CancelWaiting(job);
                    continue;
                }
                job.Started = true;
                if (check) _activeCheck++;
                else _activeDownload++;
                job.Callback(job, SoftwareTaskEvent.Started);

                Action<SoftwareTaskEvent> emit = message => _events.Enqueue(new QueuedEvent { Job = job, Event = message });
                WorkScheduler.Operations.Run(delegate
                {
                    job.Control.CheckCancel();
                    if (job.Kind == SoftwareJobKind.Download)
                    {
                        job.Control.TransferProgress = progress => emit(SoftwareTaskEvent.TransferProgress(progress));
                        job.Control.CommitStarted = () => emit(SoftwareTaskEvent.Committing);
                    }
                    job.Task(emit, job.Control);
                }, failure => emit(SoftwareTaskEvent.Failed(failure)), delegate
                {
                    job.Control.Finish();
                    emit(SoftwareTaskEvent.Done);
                });
            }
        }

        public void Drain()
        {
            _events.Drain();
        }

        private void Receive(QueuedEvent queued)
        {
            SoftwareJob job = queued.Job;
            if (!ReferenceEquals(GetJob(job.Page, job.RowId), job)) return;
            if (queued.Event.Kind == SoftwareEventKind.Done)
            {
                _jobs.Remove(job.Key);
                if (job.Kind == SoftwareJobKind.Check) _activeCheck--;
                else _activeDownload--;
                try { job.Callback(job, queued.Event); }
                finally
                {
                    job.Control.Dispose();
                    Start(job.Kind);
                }
            }
            else if (queued.Event.DeliverAfterCancellation || !job.Control.IsCancelled)
            {
                job.Callback(job, queued.Event);
            }
        }

        internal bool Cancel(SoftwareJob job)
        {
            if (!ReferenceEquals(GetJob(job.Page, job.RowId), job) || !job.Control.CanCancel) return false;
            return CancelMatching(item => item == job);
        }

        public bool CancelPage(string page)
        {
            return CancelMatching(item => item.Page == page);
        }

        private bool CancelMatching(Predicate<SoftwareJob> match)
        {
            bool accepted = true;
            var waiting = new List<SoftwareJob>();
            Extract(_waitingCheck, match, waiting);
            Extract(_waitingDownload, match, waiting);
            foreach (SoftwareJob job in _jobs.Values)
            {
                if (!match(job)) continue;
                job.CancelRequested = true;
                if (!job.Control.RequestCancel()) accepted = false;
            }
            foreach (SoftwareJob job in waiting) CancelWaiting(job);
            return accepted;
        }

        private void CancelWaiting(SoftwareJob job)
        {
            _jobs.Remove(job.Key);
            job.Control.Finish();
            try { job.Callback(job, SoftwareTaskEvent.Cancelled("排队任务已取消。")); }
            finally
            {
                try { job.Callback(job, SoftwareTaskEvent.Done); }
                finally { job.Control.Dispose(); }
            }
        }

        private static void Extract(Queue<SoftwareJob> queue, Predicate<SoftwareJob> match, List<SoftwareJob> waiting)
        {
            int count = queue.Count;
            for (int i = 0; i < count; i++)
            {
                SoftwareJob item = queue.Dequeue();
                if (match(item)) waiting.Add(item);
                else queue.Enqueue(item);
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
