using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CpaManager
{
    internal abstract class SoftwareTasksViewModel : ViewModelBase
    {
        protected readonly SoftwareTaskSession Session;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastDownloadLog = -1.5;
        private DownloadControl _download;
        private bool _pauseAllowed;
        private string _status;

        public readonly string PageKey;
        public readonly List<Dictionary<string, object>> Profiles;
        public readonly OperationLog Log;
        public RelayCommand PauseCommand { get; private set; }
        public RelayCommand CancelCommand { get; private set; }
        public event Action ControlsChanged;
        public event Action<string> RowChanged;
        public event Action<SoftwareJob, SoftwareTaskEvent, string> DownloadChanged;

        protected SoftwareTasksViewModel(string pageKey, SoftwareTaskSession session, List<Dictionary<string, object>> profiles,
            OperationLog log, string initialStatus)
        {
            PageKey = pageKey;
            Session = session;
            Profiles = profiles;
            Log = log;
            _status = initialStatus;
            PauseCommand = new RelayCommand(TogglePause, () => CanPause);
            CancelCommand = new RelayCommand(RequestStop, () => CanCancel);
        }

        public string Status
        {
            get { return _status; }
            set
            {
                string text = value ?? "";
                if (_status == text) return;
                _status = text;
                Notify("Status");
                OnStatusChanged();
            }
        }

        protected virtual void OnStatusChanged() { }

        public double Percent { get; private set; }
        public bool IsIndeterminate { get; private set; }
        public bool Checking { get { return Session.Queue.HasPage(PageKey, SoftwareJobKind.Check); } }
        public bool PendingDownloads { get { return Session.Queue.HasPage(PageKey, SoftwareJobKind.Download); } }
        public bool CanPause { get { return _pauseAllowed && _download != null && _download.CanPause; } }
        public bool IsPaused { get { return _download != null && _download.IsPaused; } }
        public string PauseLabel { get { return IsPaused ? "▶" : "⏸"; } }
        public virtual bool CanCancel { get { return Session.Queue.HasPage(PageKey); } }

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

        protected void RefreshControls()
        {
            Notify("CanPause");
            Notify("IsPaused");
            Notify("PauseLabel");
            Notify("CanCancel");
            PauseCommand.Refresh();
            CancelCommand.Refresh();
            if (ControlsChanged != null) ControlsChanged();
        }

        private void TogglePause()
        {
            if (IsPaused)
            {
                _download.Resume();
                Status = "正在继续下载…";
            }
            else
            {
                _download.Pause();
                if (IsPaused)
                {
                    SetProgress(Percent);
                    Status = "已暂停下载，点击 ▶ 继续。";
                }
            }
            RefreshControls();
        }

        public virtual void RequestStop()
        {
            Session.Queue.CancelPage(PageKey);
            RefreshControls();
        }

        protected void SetProgress(double? percent)
        {
            bool indeterminate = !percent.HasValue;
            if (IsIndeterminate != indeterminate)
            {
                IsIndeterminate = indeterminate;
                Notify("IsIndeterminate");
            }
            if (percent.HasValue && Percent != percent.Value)
            {
                Percent = percent.Value;
                Notify("Percent");
            }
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
                if (control == _download && _pauseAllowed)
                {
                    _pauseAllowed = false;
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
                if (job.Control == _download)
                {
                    _download = null;
                    _pauseAllowed = false;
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
                    _download = job.Control;
                    _pauseAllowed = PauseOnStart;
                    SetProgress(0);
                }
                Status = label + "：" + JobLabel(job);
                RefreshControls();
                if (RowChanged != null) RowChanged(job.RowId);
            }
            else if (message.Kind == SoftwareEventKind.Transfer && job.Control == _download)
            {
                _pauseAllowed = true;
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
