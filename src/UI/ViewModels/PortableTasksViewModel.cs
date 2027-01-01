using System;
using System.Collections.Generic;
using System.Globalization;

namespace CpaManager
{
    internal sealed class PortableTasksViewModel : SoftwareTasksViewModel
    {
        private DownloadControl _cleanup;
        public event Action<SoftwareProfile, ReleaseCatalog> CatalogReady;
        public event Action<SoftwareProfile> Installed;

        public PortableTasksViewModel(SoftwareTaskSession session, List<Dictionary<string, object>> profiles, OperationLog log)
            : base("custom", session, profiles, log.ForSource("免安装软件"), "添加软件，填写 GitHub 地址后获取发布附件。") { }

        public ReleaseCatalog Catalog(string repository) { return Session.PortableCatalog(repository); }

        protected override bool PauseOnStart { get { return true; } }
        public bool Cleaning { get { return _cleanup != null; } }
        public override bool CanCancel { get { return Cleaning || base.CanCancel; } }
        public bool ShowRestartAdmin
        {
            get
            {
                return (Status.Contains("无法结束占用安装目录的进程") && Status.Contains("请以相同权限运行管理器")) ||
                    (Status.Contains("无法停止占用安装目录的服务") && Status.Contains("请以管理员身份运行管理器"));
            }
        }

        protected override void OnStatusChanged() { Notify("ShowRestartAdmin"); }

        protected override string Label(SoftwareProfile profile)
        {
            return string.IsNullOrEmpty(profile.Directory) ? profile.Name : profile.Directory;
        }

        public DownloadControl BeginCleanup()
        {
            if (Cleaning || PendingDownloads) throw new InvalidOperationException("请等待当前操作完成。");
            _cleanup = new DownloadControl();
            RefreshControls();
            return _cleanup;
        }

        public void ReportCleanup(double? percent, string text)
        {
            if (Cleaning) Report(_cleanup, percent, text);
        }

        public void EndCleanup()
        {
            if (!Cleaning) return;
            _cleanup.Dispose();
            _cleanup = null;
            SetProgress(Percent);
            RefreshControls();
        }

        public bool CancelCleanup() { return !Cleaning || _cleanup.RequestCancel(); }

        public override void RequestStop()
        {
            base.RequestStop();
            if (Cleaning) Status = CancelCleanup() ? "正在取消任务，保留下载缓存…" : "正在写入安装文件，完成后即可退出。";
        }

        protected override bool Retry(SoftwareProfile profile, bool downloadOnly, string directory)
        {
            return !Cleaning && !downloadOnly && CreateBatch(false).CheckPortable(profile, Handle);
        }

        public void Check(bool allRows, Dictionary<string, object> selected, bool prereleaseOnce = false)
        {
            if (Profiles.Count == 0 || (!allRows && selected == null))
            {
                Status = "请先添加软件。";
                return;
            }
            SoftwareTaskBatch batch = CreateBatch(allRows);
            var rows = allRows ? new List<Dictionary<string, object>>(Profiles) : new List<Dictionary<string, object>> { selected };
            int pending = 0, success = 0, failed = 0, skipped = 0, cancelled = 0;
            SoftwareTaskHandler handle = delegate(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile current)
            {
                Handle(job, message, current);
                switch (message.Kind)
                {
                    case SoftwareEventKind.Catalog: success++; break;
                    case SoftwareEventKind.StaleRelease: skipped++; break;
                    case SoftwareEventKind.Error: failed++; break;
                    case SoftwareEventKind.Cancelled: cancelled++; break;
                    case SoftwareEventKind.Done:
                        pending--;
                        if (allRows && pending == 0)
                        {
                            string text = string.Format(CultureInfo.InvariantCulture, "全部检查完成：成功 {0}，失败 {1}，跳过 {2}。", success, failed, skipped);
                            if (cancelled > 0) text += string.Format(CultureInfo.InvariantCulture, "已取消 {0} 项。", cancelled);
                            Status = text;
                            Log.Info(text);
                        }
                        break;
                }
            };
            foreach (var row in rows)
            {
                var profile = new SoftwareProfile(row);
                try { RepositoryUtil.Normalize(profile.Repository); }
                catch (ArgumentException)
                {
                    skipped++;
                    Status = "请先填写有效的 GitHub 地址。";
                    if (Center != null) Center.Skip(this, profile, "检查更新", Status);
                    continue;
                }
                if (batch.CheckPortable(profile, handle, prereleaseOnce)) pending++;
                else skipped++;
            }
        }

        public void Install(SoftwareProfile profile, Dictionary<string, object> release, Dictionary<string, object> asset,
            string target, string preserve)
        {
            CreateBatch(false).InstallPortable(profile, release, asset, target, preserve, Handle);
        }

        protected override void ApplyResult(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile, string label)
        {
            switch (message.Kind)
            {
                case SoftwareEventKind.Catalog:
                    Session.SavePortableCatalog(profile, message.Catalog);
                    if (CatalogReady != null) CatalogReady(profile, message.Catalog);
                    Status = label + "：检查完成。";
                    Log.Info(Status);
                    break;
                case SoftwareEventKind.Progress:
                    Report(job.Control, message.Percent, label + "：" + message.Text);
                    break;
                case SoftwareEventKind.Installed:
                    if (Installed != null) Installed(profile);
                    Status = label + "：安装完成。";
                    break;
                case SoftwareEventKind.Log:
                    Log.Info(label + "：" + message.Text);
                    break;
            }
        }
    }
}
