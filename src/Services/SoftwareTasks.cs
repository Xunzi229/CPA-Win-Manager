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
        public string Kind; // "check" or "download"
        public Action<Action<string, object>, DownloadControl> Task;
        public Action<SoftwareJob, string, object> Callback;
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
            public string EventName;
            public object Value;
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

        public bool Submit(string page, string rowId, string kind, Action<Action<string, object>, DownloadControl> task, Action<SoftwareJob, string, object> callback)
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
            if (kind == "check") _waitingCheck.Enqueue(job);
            else _waitingDownload.Enqueue(job);
            callback(job, "queued", null);
            Start(kind);
            return true;
        }

        private void Start(string kind)
        {
            Queue<SoftwareJob> queue = kind == "check" ? _waitingCheck : _waitingDownload;
            int limit = kind == "check" ? _checkLimit : 1;
            while (queue.Count > 0 && (kind == "check" ? _activeCheck : _activeDownload) < limit)
            {
                SoftwareJob job = queue.Dequeue();
                if (job.Control.IsCancelled)
                {
                    _jobs.Remove(job.Key);
                    job.Control.Dispose();
                    continue;
                }
                job.Started = true;
                if (kind == "check") _activeCheck++;
                else _activeDownload++;
                job.Callback(job, "started", null);

                Thread t = new Thread(delegate()
                {
                    Action<string, object> emit = delegate(string ev, object val)
                    {
                        QueuedEvent qe = new QueuedEvent();
                        qe.Job = job;
                        qe.EventName = ev;
                        qe.Value = val;
                        _events.Enqueue(qe);
                    };
                    try
                    {
                        if (job.Kind == "download")
                            job.Control.TransferProgress = delegate(DownloadProgress progress) { emit("transfer_progress", progress); };
                        job.Task(emit, job.Control);
                    }
                    catch (DownloadCancelled dc)
                    {
                        emit("cancelled", dc.Message);
                    }
                    catch (Exception ex)
                    {
                        emit("error", ex.Message);
                    }
                    finally
                    {
                        job.Control.Finish();
                        emit("done", null);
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
                if (qe.EventName == "done")
                {
                    _jobs.Remove(qe.Job.Key);
                    if (qe.Job.Kind == "check") _activeCheck--;
                    else _activeDownload--;
                    try
                    {
                        qe.Job.Callback(qe.Job, qe.EventName, qe.Value);
                    }
                    finally
                    {
                        try { qe.Job.Control.Dispose(); } catch { }
                        Start(qe.Job.Kind);
                    }
                }
                else if (qe.EventName == "error" || qe.EventName == "cancelled" || qe.EventName == "downloaded" || qe.EventName == "installed" || !qe.Job.Control.IsCancelled)
                {
                    qe.Job.Callback(qe.Job, qe.EventName, qe.Value);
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
                    RemoveFromQueue(job.Kind == "check" ? _waitingCheck : _waitingDownload, job);
                    _jobs.Remove(job.Key);
                    job.Control.RequestCancel();
                    job.Control.Finish();
                    try
                    {
                        job.Callback(job, "cancelled", "排队任务已取消。");
                        job.Callback(job, "done", null);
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

        public bool HasPage(string page, string kind)
        {
            foreach (SoftwareJob job in _jobs.Values)
            {
                if (job.Page == page && (kind == null || job.Kind == kind)) return true;
            }
            return false;
        }
    }
}
