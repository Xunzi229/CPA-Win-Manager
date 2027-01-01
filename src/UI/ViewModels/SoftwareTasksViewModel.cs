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
        public Func<bool> RetryReady { get; set; }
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

        protected abstract bool Retry(SoftwareProfile profile, bool downloadOnly, string directory);

        // Retain identifiers, not the job, network route, release catalogue or callback.
        private Func<bool> CreateRetry(SoftwareProfile profile, bool downloadOnly, string directory)
        {
            string id = profile.Id, repository = profile.Repository;
            string version = profile.SelectedVersion, asset = profile.SelectedAsset;
            Guid session = Session.ReleaseSessionId;
            return delegate
            {
                if (RowPending(id) || (RetryReady != null && !RetryReady())) return false;
                var row = SoftwareProfiles.FindById(Profiles, id, repository);
                if (row == null || session != Session.ReleaseSessionId) return false;
                var current = new SoftwareProfile(row);
                if (version != current.SelectedVersion || asset != current.SelectedAsset) return false;
                return Retry(current, downloadOnly, directory);
            };
        }

        private void Track(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile)
        {
            if (message.Kind == SoftwareEventKind.Queued && profile != null)
            {
                bool check = job.Kind == SoftwareJobKind.Check;
                string action = check ? "检查更新" : job.DownloadOnly ? "下载" : PageKey == "custom" ? "安装 / 更新" : "准备安装包";
                Center.Begin(this, job.Control, job.RowId, string.IsNullOrEmpty(profile.Name) ? profile.Repository : profile.Name,
                    action, delegate { Session.Queue.Cancel(job); RefreshControls(); },
                    check || job.DownloadOnly ? CreateRetry(profile, job.DownloadOnly, job.DownloadDirectory) : null);
                return;
            }
            var item = Center.Find(job.Control);
            if (item == null) return;
            switch (message.Kind)
            {
                case SoftwareEventKind.Started:
                    item.Update(job.Kind == SoftwareJobKind.Check ? "检查中" : "准备中", "");
                    break;
                case SoftwareEventKind.Transfer:
                    item.Update("下载中", "");
                    break;
                case SoftwareEventKind.TransferProgress:
                    item.Transferring = message.Bytes != null;
                    if (message.Bytes != null && !job.Control.IsPaused)
                        item.Update("下载中", DownloadEngine.SizeText(message.Bytes.Received) +
                            (message.Bytes.Indeterminate ? "" : " / " + DownloadEngine.SizeText(message.Bytes.Total) + "  " + message.Bytes.Label));
                    break;
                case SoftwareEventKind.Progress:
                    if (!item.Transferring && !job.Control.IsPaused) item.Update("进行中", message.Text);
                    break;
                case SoftwareEventKind.Committing:
                    item.Update("写入中", "正在写入文件，请等待完成。");
                    item.Refresh();
                    break;
                case SoftwareEventKind.Catalog:
                    item.Completion = "检查完成：" + JsonUtil.GetString(message.Catalog.Latest, "tag", "");
                    break;
                case SoftwareEventKind.InstallerRefresh:
                    if (job.Kind == SoftwareJobKind.Check)
                        item.Completion = "检查完成：" + message.Refresh.Selection.Tag;
                    else if (job.DownloadOnly && profile != null)
                        item.Retry = CreateRetry(profile, true, job.DownloadDirectory);
                    break;
                case SoftwareEventKind.SkipInstalled:
                    item.SkipReason = "本地版本已是最新。";
                    break;
                case SoftwareEventKind.StaleRelease:
                case SoftwareEventKind.Skipped:
                    item.SkipReason = message.Text;
                    item.Retry = null;
                    break;
                case SoftwareEventKind.Downloaded: item.Completion = "安装包已就绪。"; break;
                case SoftwareEventKind.Installed: item.Completion = "安装完成。"; break;
                case SoftwareEventKind.Cancelled:
                case SoftwareEventKind.Error: item.Failure = message.Failure; break;
                case SoftwareEventKind.Done:
                    Center.Finish(job.Control);
                    break;
            }
        }

        internal void Handle(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile)
        {
            ApplyEvent(job, message, profile);
            if (Center != null) Track(job, message, profile);
        }

        private void ApplyEvent(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile)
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
            else if (message.Kind == SoftwareEventKind.Committing && job.Control == ActiveControl)
            {
                PauseAllowed = false;
                RefreshControls();
            }
            else if (message.Failure != null)
            {
                Status = Log.Report(label, message.Failure);
                return;
            }
            if (job.Kind == SoftwareJobKind.Check && message.IsReleaseResult)
            {
                string repository = (message.Catalog ?? message.Refresh.Catalog).Repository;
                if (!string.Equals(RepositoryUtil.Normalize(profile.Repository), repository, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info("已更新 GitHub 地址：" + profile.Repository + " → " + repository);
                    profile.Data["repository"] = repository;
                }
            }
            ApplyResult(job, message, profile, label);
        }
    }
}
