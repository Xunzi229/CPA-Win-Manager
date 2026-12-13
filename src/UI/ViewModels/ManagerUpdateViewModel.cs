using System;

namespace CpaManager
{
    internal interface IManagerUpdateHost
    {
        bool IsClosing { get; }
        bool SavePendingSettings();
        bool ConfirmUpdate(string tag);
        string PrepareForRestart();
        void CloseForUpdate();
        void ScheduleCheck(TimeSpan? delay);
    }

    internal sealed class ManagerUpdateViewModel : ViewModelBase, IDisposable
    {
        private const double CheckIntervalSeconds = 5 * 3600.0;
        private readonly ManagerSettings _settings;
        private readonly IManagerUpdateHost _host;
        private readonly IManagerUpdater _updater;
        private readonly OperationLog _log;
        private readonly TaskEventQueue<Action> _events;
        private readonly string _version;
        private DownloadControl _active;
        private bool _installing;
        private double? _progress;
        private string _status;

        public ManagerUpdateViewModel(ManagerSettings settings, string version, OperationLog log, IManagerUpdateHost host,
            IManagerUpdater updater, Action<Action> post)
        {
            _settings = settings;
            _settings.PreferencesChanged += ResetPreference;
            _version = version;
            _host = host;
            _updater = updater;
            _log = log;
            _events = new TaskEventQueue<Action>(post, apply => apply());
            _status = VersionStatus();
            CheckCommand = new RelayCommand(delegate { if (_host.SavePendingSettings()) Check(); }, () => CanStart);
            InstallCommand = new RelayCommand(Install, () => CanStart && Available);
        }

        public RelayCommand CheckCommand { get; private set; }
        public RelayCommand InstallCommand { get; private set; }
        public bool Busy { get { return _active != null; } }
        public bool IsIndeterminate { get { return Busy && !_progress.HasValue; } }
        public double Percent { get { return _progress ?? 0; } }
        public string InstallLabel { get { return Busy ? "正在更新…" : "更新管理器"; } }
        public string ReleaseUrl { get { return ManagerUpdateBackend.Repository + (_settings.IncludePrerelease ? "/releases" : "/releases/latest"); } }
        public string Status
        {
            get { return _status; }
            set { _status = value ?? ""; Notify("Status"); }
        }

        private bool CanStart { get { return !Busy && !_host.IsClosing; } }
        private ManagerReleaseInfo Release { get { return _settings.Releases.ManagerRelease; } }
        private bool Available { get { return Release != null && VersionUtil.HasUpdate(_version, Release.Tag); } }

        private string VersionStatus()
        {
            return "管理器版本：v" + _version + (Available ? "  可更新至 " + Release.Tag : "");
        }

        private static double UnixNow()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private double RemainingSeconds()
        {
            double? last = _settings.Releases.ManagerLastCheck;
            if (!last.HasValue) return 0;
            double elapsed = UnixNow() - last.Value;
            return elapsed < -86400 ? 0 : Math.Max(0, CheckIntervalSeconds - elapsed);
        }

        public void ScheduleNext()
        {
            if (!CanStart) return;
            double remaining = RemainingSeconds();
            _host.ScheduleCheck(TimeSpan.FromSeconds(remaining == 0 ? 2 : Math.Min(300, Math.Max(1, remaining))));
        }

        public void ResumeAfterCloseCancelled()
        {
            Refresh();
            ScheduleNext();
        }

        public void AutoCheck()
        {
            if (RemainingSeconds() == 0) Check();
            else ScheduleNext();
        }

        private void Progress(double? percent)
        {
            _progress = percent;
            Notify("IsIndeterminate");
            Notify("Percent");
        }

        private void Refresh()
        {
            Notify("Busy");
            Notify("InstallLabel");
            CheckCommand.Refresh();
            InstallCommand.Refresh();
        }

        private DownloadControl Begin(bool installing)
        {
            _host.ScheduleCheck(null);
            _installing = installing;
            _active = new DownloadControl();
            Progress(null);
            Refresh();
            return _active;
        }

        private void Finish()
        {
            _active = null;
            _installing = false;
            Progress(0);
            Refresh();
            ScheduleNext();
        }

        private void ResetPreference(bool prereleaseChanged)
        {
            if (!prereleaseChanged || _installing) return;
            if (_active != null) _active.RequestCancel();
            Status = VersionStatus();
            Finish();
        }

        private void RecordCheck(string context)
        {
            _settings.Releases.ManagerLastCheck = UnixNow();
            try { _settings.Save(); }
            catch (Exception error) { _log.Report(context, error); }
        }

        private void Check()
        {
            if (!CanStart) return;
            NetworkRoute route = _settings.BuildNetworkRoute();
            bool prerelease = _settings.IncludePrerelease;
            DownloadControl control = Begin(false);
            Status = "管理器 v" + _version + "：正在检查更新…";
            WorkScheduler.Operations.Run(delegate
            {
                ManagerReleaseInfo release = _updater.Check(route.WithControl(control), prerelease);
                control.CheckCancel();
                _events.Enqueue(delegate
                {
                    if (control != _active) return;
                    _settings.Releases.ManagerRelease = release;
                    Status = VersionStatus();
                    RecordCheck("管理器版本信息保存失败");
                    Finish();
                });
            }, error => Failed(control, error), control.Dispose);
        }

        private void Failed(DownloadControl control, OperationFailure failure)
        {
            _events.Enqueue(delegate
            {
                if (control != _active) return;
                Status = _log.Report(failure.IsCancelled ? "管理器更新已取消" : "管理器更新失败", failure);
                if (!failure.IsCancelled) RecordCheck("管理器检查时间保存失败");
                Finish();
            });
        }

        private void Install()
        {
            ManagerReleaseInfo release = Release;
            if (!_host.SavePendingSettings() || !CanStart || release != Release) return;
            if (!_host.ConfirmUpdate(release.Tag) || !CanStart || release != Release) return;
            NetworkRoute route = _settings.BuildNetworkRoute();
            int workers = _settings.DownloadWorkers;
            DownloadControl control = Begin(true);
            WorkScheduler.Operations.Run(delegate
            {
                string stage = _updater.Prepare(release, route, delegate(double? percent, string text)
                {
                    _events.Enqueue(delegate
                    {
                        if (control != _active) return;
                        Progress(percent);
                        Status = text;
                    });
                }, workers, control);
                _events.Enqueue(() => Restart(control, stage));
            }, error => Failed(control, error), control.Dispose);
        }

        private void Restart(DownloadControl control, string stage)
        {
            if (control != _active) return;
            try
            {
                Progress(100);
                string blocked = _host.PrepareForRestart();
                if (blocked != null)
                {
                    Status = blocked;
                    return;
                }
                _updater.Launch(stage);
                _host.CloseForUpdate();
            }
            catch (Exception error) { Status = _log.Report("管理器更新失败", error); }
            finally { if (_active == control) Finish(); }
        }

        public void RequestStop()
        {
            if (_active != null) _active.RequestCancel();
            Status = "正在停止下载；文件写入完成后自动退出…";
            Refresh();
        }

        public void Dispose()
        {
            if (_active != null) _active.RequestCancel();
            _active = null;
            _settings.PreferencesChanged -= ResetPreference;
            _events.Dispose();
        }
    }
}
