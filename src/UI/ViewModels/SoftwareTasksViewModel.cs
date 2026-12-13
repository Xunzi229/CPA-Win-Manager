using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CpaManager
{
    internal abstract class SoftwareTasksViewModel : TaskProgressViewModel
    {
        protected readonly SoftwareTaskSession Session;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastDownloadLog = -1.5;

        public readonly List<Dictionary<string, object>> Profiles;
        public event Action<string> RowChanged;
        public event Action<SoftwareJob, SoftwareTaskEvent, string> DownloadChanged;

        protected SoftwareTasksViewModel(string pageKey, SoftwareTaskSession session, List<Dictionary<string, object>> profiles,
            OperationLog log, string initialStatus)
            : base(pageKey, log, initialStatus)
        {
            Session = session;
            Profiles = profiles;
        }

        public bool Checking { get { return Session.Queue.HasPage(PageKey, SoftwareJobKind.Check); } }
        public bool PendingDownloads { get { return Session.Queue.HasPage(PageKey, SoftwareJobKind.Download); } }
        public override bool CanCancel { get { return Session.Queue.HasPage(PageKey); } }

        public bool RowPending(string rowId) { return Session.Queue.Contains(PageKey, rowId); }

        public string ActionLabel(string rowId, string action)
        {
            SoftwareJob job = Session.Queue.GetJob(PageKey, rowId);
            if (job == null || action != (job.Kind == SoftwareJobKind.Check ? "check" : "install")) return null;
            return JobLabel(job);
        }

        private static string JobLabel(SoftwareJob job)
        {
            return job.Kind == SoftwareJobKind.Check ? "检查中" : (job.Started ? "下载中" : "排队中");
        }

        protected SoftwareTaskBatch CreateBatch(bool allRows) { return Session.CreateBatch(PageKey, Profiles, allRows); }

        public override void RequestStop()
        {
            Session.Queue.CancelPage(PageKey);
            RefreshControls();
        }

        public void ResetProgress()
        {
            if (!PendingDownloads) SetProgress(0);
        }

        protected void Report(DownloadControl control, double? percent, string message)
        {
            if (control.IsPaused || control.IsCancelled) return;
            Status = message;
            SetProgress(percent);
            if (control.Phase == "committing" || percent >= 75.0)
            {
                if (control == ActiveControl && PauseAllowed)
                {
                    PauseAllowed = false;
                    RefreshControls();
                }
            }
            else if (message.Contains("正在下载") || message.Contains("下载："))
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (now - _lastDownloadLog < 1.5) return;
                _lastDownloadLog = now;
            }
            Log.Info(message);
        }

        protected abstract bool PauseOnStart { get; }
        protected virtual string Label(SoftwareProfile profile) { return profile.Name; }
        protected abstract void ApplyResult(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile, string label);

        internal void Handle(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile)
        {
            string label = profile == null ? job.RowId : Label(profile);
            if (job.Kind == SoftwareJobKind.Download && DownloadChanged != null) DownloadChanged(job, message, label);
            if (message.Kind == SoftwareEventKind.StaleRelease)
            {
                Status = message.Text;
                return;
            }
            if (message.Kind == SoftwareEventKind.Done)
            {
                if (job.Control == ActiveControl)
                {
                    ActiveControl = null;
                    PauseAllowed = false;
                    SetProgress(Percent);
                }
                RefreshControls();
                if (RowChanged != null) RowChanged(job.RowId);
                return;
            }
            if (profile == null) return;
            if (message.Kind == SoftwareEventKind.Queued || message.Kind == SoftwareEventKind.Started)
            {
                if (message.Kind == SoftwareEventKind.Started && job.Kind == SoftwareJobKind.Download)
                {
                    ActiveControl = job.Control;
                    PauseAllowed = PauseOnStart;
                    SetProgress(0);
                }
                Status = label + "：" + JobLabel(job);
                RefreshControls();
                if (RowChanged != null) RowChanged(job.RowId);
            }
            else if (message.Kind == SoftwareEventKind.Transfer && job.Control == ActiveControl)
            {
                PauseAllowed = true;
                RefreshControls();
            }
            else if (message.Failure != null)
            {
                Status = Log.Report(label, message.Failure);
                return;
            }
            ApplyResult(job, message, profile, label);
        }
    }
}
