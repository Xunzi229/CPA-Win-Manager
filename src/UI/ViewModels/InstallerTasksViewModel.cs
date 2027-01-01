using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CpaManager
{
    internal sealed class InstallerTasksViewModel : SoftwareTasksViewModel
    {
        private List<InstalledRecord> _records = new List<InstalledRecord>();
        private InstalledSoftware.InstalledIndex _index;
        private string _signature;
        public event Action<SoftwareProfile> Refreshed;
        public Func<SoftwareProfile, bool> SaveHistory { get; set; }
        public Func<string> CurrentDirectory { get; set; }
        public event Action<string, string> LaunchRequested;

        public InstallerTasksViewModel(SoftwareTaskSession session, List<Dictionary<string, object>> profiles, OperationLog log)
            : base("installers", session, profiles, log.ForSource("安装向导软件"), "填写 GitHub 地址添加软件，或选择一行检查、安装、更新。")
        {
            _index = InstalledSoftware.BuildIndex(_records);
        }

        protected override bool PauseOnStart { get { return false; } }
        public ReleaseCatalog Catalog(SoftwareProfile profile) { return Session.InstallerCatalog(profile); }
        public bool Scanned { get { return _signature != null; } }
        public List<InstalledRecord> InstalledSnapshot() { return new List<InstalledRecord>(_records); }

        public InstalledRecord MatchInstalled(Dictionary<string, object> profile)
        {
            return InstalledSoftware.MatchInstalled(profile, _index);
        }

        public bool ApplyInstalled(List<InstalledRecord> records, bool silent)
        {
            _records = records ?? new List<InstalledRecord>();
            _index = InstalledSoftware.BuildIndex(_records);
            var signature = new StringBuilder();
            foreach (var record in _records)
                signature.Append(record.Id).Append('|').Append(record.Version).Append('|').Append(record.Name).Append('\n');
            string current = signature.ToString();
            if (!silent || current != _signature)
                Log.Info(string.Format(CultureInfo.InvariantCulture, "Windows 已安装软件扫描完成，已加载 {0} 条记录。", _records.Count));
            _signature = current;

            bool changed = false;
            foreach (var row in Profiles)
            {
                InstalledRecord matched = MatchInstalled(row);
                if (matched == null || !string.IsNullOrEmpty(JsonUtil.GetString(row, "installed_id", ""))) continue;
                row["installed_id"] = matched.Id;
                changed = true;
            }
            return changed;
        }

        private string SkipMessage(SoftwareProfile profile, string latest)
        {
            InstalledRecord installed = MatchInstalled(profile.Data);
            return string.Format(CultureInfo.InvariantCulture, "{0}：当前本地安装版本 ({1}) 大于等于最新版本 ({2})，跳过安装。",
                profile.Name, installed == null ? "" : installed.Version, latest);
        }

        protected override bool Retry(SoftwareProfile profile, bool downloadOnly, string directory)
        {
            if (downloadOnly && CurrentDirectory != null &&
                !string.Equals(directory, CurrentDirectory(), StringComparison.OrdinalIgnoreCase)) return false;
            return CreateBatch(false).RunInstaller(profile, downloadOnly ? InstallerAction.Download : InstallerAction.Check,
                directory, InstalledSnapshot(), Handle, downloadOnly);
        }

        public void Run(InstallerAction action, bool allRows, Dictionary<string, object> selected, string directory, bool prereleaseOnce = false)
        {
            if (Profiles.Count == 0 || (!allRows && selected == null))
            {
                Status = "请先添加软件或选择一行。";
                return;
            }
            var rows = allRows ? new List<Dictionary<string, object>>(Profiles) : new List<Dictionary<string, object>> { selected };
            if (allRows && action == InstallerAction.Download)
            {
                rows.RemoveAll(delegate(Dictionary<string, object> row)
                {
                    if (!InstalledSoftware.IsProfileUpToDate(row, _records)) return false;
                    var profile = new SoftwareProfile(row);
                    if (Center != null && !RowPending(profile.Id)) Center.Skip(this, profile, "下载", "本地版本已是最新。");
                    Log.Info(SkipMessage(profile, JsonUtil.GetString(profile.Release, "tag", "")));
                    return true;
                });
                if (rows.Count == 0)
                {
                    Status = "所有软件当前本地安装版本均已大于等于最新版本，跳过安装。";
                    Log.Info(Status);
                    return;
                }
            }
            if (allRows)
            {
                string actionDesc = action == InstallerAction.Check ? "检查" : (action == InstallerAction.Download ? "下载" : "安装/更新");
                Log.Info(string.Format(CultureInfo.InvariantCulture, "开始批量{0}共 {1} 款安装向导软件…", actionDesc, rows.Count));
            }
            SoftwareTaskBatch batch = CreateBatch(allRows);
            List<InstalledRecord> snapshot = InstalledSnapshot();
            foreach (var row in rows)
                batch.RunInstaller(new SoftwareProfile(row), action, directory, snapshot, Handle, prereleaseOnce: prereleaseOnce);
        }

        protected override void ApplyResult(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile profile, string label)
        {
            switch (message.Kind)
            {
                case SoftwareEventKind.Started:
                    Log.Info(label + (job.Kind == SoftwareJobKind.Check || profile.Release == null ? "：开始检查更新…" : "：正在准备安装包…"));
                    break;
                case SoftwareEventKind.SkipInstalled:
                    Status = SkipMessage(message.SkippedProfile, message.SkippedProfile.SelectedVersion);
                    Log.Info(Status);
                    break;
                case SoftwareEventKind.Skipped:
                    Status = label + "：" + message.Text;
                    Log.Info(Status);
                    break;
                case SoftwareEventKind.InstallerRefresh:
                    if (!Session.ApplyInstaller(profile, message.Refresh))
                    {
                        var failure = new OperationFailure(FailureKind.Validation, "版本目录无效，请重新检查。");
                        var item = Center == null ? null : Center.Find(job.Control);
                        if (item != null) item.Failure = failure;
                        Status = Log.Report(label, failure);
                        break;
                    }
                    if (Refreshed != null) Refreshed(profile);
                    if (job.Kind == SoftwareJobKind.Check)
                    {
                        Status = label + "：检查完成。";
                        Log.Info(Status);
                    }
                    break;
                case SoftwareEventKind.Downloaded:
                    InstallerDownloadResult result = message.Download;
                    profile.History = result.History;
                    Log.Info(label + "：安装包已就绪。");
                    bool saved = SaveHistory != null && SaveHistory(profile);
                    var download = Center == null ? null : Center.Find(job.Control);
                    if (SaveHistory != null && !saved && download != null)
                    {
                        download.Failure = new OperationFailure(FailureKind.Storage, "安装包已就绪，但下载记录保存失败。");
                        download.Retry = null;
                    }
                    if (saved && result.Launch && !job.Control.IsCancelled &&
                        !job.CancelRequested && !string.IsNullOrEmpty(result.Path) && LaunchRequested != null)
                        LaunchRequested(label, result.Path);
                    break;
                case SoftwareEventKind.Transfer:
                    if (profile.Release == null) Log.Info(label + "：开始下载安装包…");
                    break;
                case SoftwareEventKind.Progress:
                    Report(job.Control, message.Percent, message.Text);
                    break;
                case SoftwareEventKind.Log:
                    Log.Info(message.Text);
                    break;
            }
        }
    }
}
