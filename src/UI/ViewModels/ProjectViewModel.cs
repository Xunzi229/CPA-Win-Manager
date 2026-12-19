using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace CpaManager
{
    internal sealed class ProjectViewModel : TaskProgressViewModel, IDisposable
    {
        private readonly ManagerSettings _settings;
        private readonly Dictionary<string, object> _profile;
        private readonly ProjectBackendConfig _backend;
        private readonly IProjectOperations _operations;
        private readonly TaskEventQueue<Action> _events;
        private readonly Func<bool> _closing;
        private readonly HashSet<string> _staleRefreshAttempts = new HashSet<string>(StringComparer.Ordinal);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastDownloadLog = -2;
        private int _generation;
        private string _lastSnapshotError;
        private string _localVersion;
        private string _remoteVersion;
        private bool _remoteCached;
        private bool _cancellable;
        private bool _showProgress;

        public event Action StateChanged;
        public event Action Persisting;
        public event Action DashboardRequested;
        public RelayCommand CheckCommand { get; private set; }
        public RelayCommand InstallCommand { get; private set; }
        public RelayCommand StartCommand { get; private set; }
        public RelayCommand StopCommand { get; private set; }
        public RelayCommand RestartCommand { get; private set; }
        public bool Smoke { get; private set; }
        public string Repository { get { return _backend.Repo; } }
        public bool Busy { get { return ActiveControl != null; } }
        public bool Checking { get; private set; }
        public override bool CanCancel { get { return Busy && _cancellable; } }
        public override bool ShowProgress { get { return _showProgress; } }
        public bool CanEdit { get { return !Busy && !_closing(); } }
        public bool Installed { get; private set; }
        public bool? Running { get; private set; }
        public string Folder { get; private set; }
        public string Target { get; private set; }
        public string Service { get; private set; }
        public string Versions { get; private set; }
        public string AdminKey { get; private set; }
        public string KeyError { get; private set; }
        public string BackupLabel { get; private set; }
        public string SaveNotice { get; private set; }
        public string InstallLabel { get { return Installed ? "升级" : "安装最新版"; } }
        public string StartLabel { get { return Running == true ? "打开后台" : "启动"; } }
        public bool HasUpdate { get { return VersionUtil.HasUpdate(_localVersion, _remoteVersion); } }
        private string TargetKey { get { return Target.ToLowerInvariant(); } }

        public ProjectViewModel(string key, ManagerSettings settings, OperationLog log, Action<Action> post, Func<bool> closing,
            bool smoke, IProjectOperations operations = null)
            : base(key, log.ForSource(ProjectBackends.ForKey(key).DisplayName), "可检查版本，或在解压目录安装最新版。")
        {
            _settings = settings;
            _profile = settings.ProjectProfiles[key];
            _backend = ProjectBackends.ForKey(key);
            _operations = operations ?? new ProjectOperations(_backend);
            _events = new TaskEventQueue<Action>(post, apply => apply());
            _closing = closing;
            Smoke = smoke;
            CheckCommand = new RelayCommand(() => Run(ProjectAction.Check), () => CanEdit);
            InstallCommand = new RelayCommand(() => Run(ProjectAction.Install), () => CanEdit && (!Installed || HasUpdate));
            StartCommand = new RelayCommand(delegate
            {
                if (Running != true) Run(ProjectAction.Start);
                else if (DashboardRequested != null) DashboardRequested();
            }, () => CanEdit && (Running == true || (Installed && Running == false)));
            StopCommand = new RelayCommand(() => Run(ProjectAction.Stop), () => CanEdit && Running == true);
            RestartCommand = new RelayCommand(() => Run(ProjectAction.Restart), () => CanEdit && Running == true);
            _settings.PreferencesChanged += ResetRemoteVersion;
            SaveNotice = "解压目录自动保存";
            LoadFolder(JsonUtil.GetString(_profile, "directory", Path.Combine(settings.Root, _backend.DisplayName)));
        }

        private void LoadFolder(string folder)
        {
            Folder = folder;
            string raw = folder.Trim();
            if (string.IsNullOrEmpty(raw)) raw = _backend.DisplayName;
            Target = Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(_settings.Root, raw));
            Installed = File.Exists(Path.Combine(Target, _backend.Executable));
            Running = null;
            _localVersion = null;
            AdminKey = "";
            KeyError = "";
            BackupLabel = "清空安装备份";
            _remoteVersion = JsonUtil.GetString(JsonUtil.GetDict(_profile, "latest"), TargetKey, null);
            _remoteCached = true;
            Versions = "本地版本：正在检测…  " + RemoteLabel();
            Service = "正在检测…";
        }

        public void ChangeFolder(string folder)
        {
            if (!CanEdit) return;
            LoadFolder(folder);
            _generation++;
            SaveNotice = "正在等待自动保存…";
            PublishState();
            Scan();
            Log.Info("解压目录变更：" + Target);
        }

        private string RemoteLabel()
        {
            string label = !string.IsNullOrEmpty(_remoteVersion) && _remoteCached ? "最新版本（缓存）" : "最新版本";
            return label + "：" + (!string.IsNullOrEmpty(_remoteVersion) ? _remoteVersion : "尚未检查");
        }

        public void PublishState()
        {
            Notify("Busy");
            Notify("Service");
            Notify("Versions");
            Notify("AdminKey");
            Notify("KeyError");
            Notify("BackupLabel");
            Notify("SaveNotice");
            Notify("StartLabel");
            Notify("InstallLabel");
            Notify("HasUpdate");
            Notify("CanEdit");
            StartCommand.Refresh();
            StopCommand.Refresh();
            RestartCommand.Refresh();
            CheckCommand.Refresh();
            InstallCommand.Refresh();
            if (StateChanged != null) StateChanged();
        }

        public bool Persist(bool quiet)
        {
            if (Persisting != null) Persisting();
            _profile["directory"] = Folder;
            try
            {
                _settings.Save();
                SaveNotice = "解压目录已自动保存";
                return true;
            }
            catch (Exception error)
            {
                SaveNotice = Log.Report("解压目录保存失败", error, !quiet);
                return false;
            }
            finally { Notify("SaveNotice"); }
        }

        private void ResetRemoteVersion(bool prereleaseChanged)
        {
            if (!prereleaseChanged) return;
            _remoteVersion = null;
            _remoteCached = false;
            _staleRefreshAttempts.Clear();
            Versions = "本地版本：" + (_localVersion ?? "未安装或无法识别") + "  " + RemoteLabel();
            PublishState();
        }

        private void RefreshStaleCache()
        {
            if (!CanEdit || Smoke || !VersionUtil.HasUpdate(_remoteVersion, _localVersion)) return;
            string key = TargetKey + "\0" + _localVersion + "\0" + _remoteVersion;
            if (_staleRefreshAttempts.Add(key)) Run(ProjectAction.Check);
        }

        public bool DailyCheck()
        {
            if (Smoke || _closing() || !_settings.VisibleTabs.Contains(PageKey)) return true;
            if (Busy) return false;
            var checks = JsonUtil.GetDict(_profile, "checks");
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (JsonUtil.GetString(checks, TargetKey, "") != today || string.IsNullOrEmpty(_remoteVersion))
                Run(ProjectAction.Check);
            else RefreshStaleCache();
            return true;
        }

        public string DashboardUrl()
        {
            int port = ProjectOperations.DashboardPort(_backend, Target);
            return string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/management.html", port);
        }

        public void ImportKey(string value)
        {
            if (PageKey != "plus" || !CanEdit || string.IsNullOrEmpty(value)) return;
            try
            {
                Directory.CreateDirectory(Target);
                ProjectBackends.SaveAdminKey(Target, value);
                AdminKey = value.Trim();
                KeyError = "";
                _generation++;
                PublishState();
            }
            catch (Exception error) { Log.Report("保存登录 Key 失败", error, true); }
        }

        public int BackupCount()
        {
            try
            {
                int count = BackupManager.BackupDirectories(Target, "project", null, false).Count;
                if (count == 0) Status = "没有可清理的安装备份。";
                return count;
            }
            catch (Exception error)
            {
                Status = Log.Report("读取安装备份失败", error);
                return 0;
            }
        }

        public void Scan()
        {
            if (!CanEdit || Checking) return;
            Checking = true;
            int generation = _generation;
            string target = Target;
            WorkScheduler.Scans.Run(delegate
            {
                ProjectSnapshot snapshot = _operations.Capture(target);
                _events.Enqueue(() => ApplySnapshot(generation, snapshot, null));
            }, error => _events.Enqueue(() => ApplySnapshot(generation, null, error)), () => _events.Enqueue(delegate
            {
                Checking = false;
                if (generation != _generation) Scan();
            }));
        }

        private void ApplySnapshot(int generation, ProjectSnapshot snapshot, OperationFailure failure)
        {
            if (generation != _generation) return;
            if (failure != null)
            {
                if (failure.Message != _lastSnapshotError) Log.Report("状态检测失败，将自动重试", failure);
                _lastSnapshotError = failure.Message;
                snapshot = new ProjectSnapshot { Installed = Installed, Service = "状态检测失败，将自动重试" };
            }
            else _lastSnapshotError = null;
            Installed = snapshot.Installed;
            Running = snapshot.Running;
            Service = snapshot.Service ?? "";
            _localVersion = snapshot.Local;
            Versions = "本地版本：" + (_localVersion ?? "未安装或无法识别") + "  " + RemoteLabel();
            AdminKey = snapshot.AdminKey ?? "";
            KeyError = snapshot.KeyError ?? "";
            if (!string.IsNullOrEmpty(snapshot.BackupText)) BackupLabel = snapshot.BackupText;
            PublishState();
            RefreshStaleCache();
        }

        private void ApplyVersions(ReleaseSession session, int generation, string local, string latest)
        {
            if (session != _settings.Releases.Current || generation != _generation) return;
            _localVersion = local;
            if (!string.IsNullOrEmpty(latest))
            {
                _remoteVersion = latest;
                _remoteCached = false;
                var versions = JsonUtil.GetDict(_profile, "latest") ?? new Dictionary<string, object>(StringComparer.Ordinal);
                var checks = JsonUtil.GetDict(_profile, "checks") ?? new Dictionary<string, object>(StringComparer.Ordinal);
                versions[TargetKey] = latest;
                checks[TargetKey] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _profile["latest"] = versions;
                _profile["checks"] = checks;
                try { _settings.Save(); }
                catch (Exception error) { SaveNotice = Log.Report("最新版本缓存保存失败", error); }
            }
            Versions = "本地版本：" + (local ?? "未安装或无法识别") + "  " + (string.IsNullOrEmpty(latest) ? "最新版本：检查中…" : RemoteLabel());
            PublishState();
        }

        public void Run(ProjectAction action)
        {
            if (!CanEdit || !Persist(false)) return;
            NetworkRoute route = _settings.BuildNetworkRoute();
            bool network = action == ProjectAction.Check || action == ProjectAction.Install;
            if (network)
            {
                try
                {
                    if (_settings.ProxyEnabled && string.IsNullOrEmpty(route.Proxy)) throw new ArgumentException("请填写代理地址。");
                    HttpEngine.ValidateProxy(route.Proxy);
                }
                catch (Exception error)
                {
                    Log.Report("代理设置", error, true);
                    return;
                }
            }
            int generation = ++_generation;
            ReleaseSession session = _settings.Releases.Current;
            var operation = new ProjectOperation(action, Target, route, session, _settings.DownloadWorkers,
                (percent, text) => _events.Enqueue(() => Report(percent, text)),
                (local, latest) => _events.Enqueue(() => ApplyVersions(session, generation, local, latest)),
                value => _events.Enqueue(delegate
                {
                    AdminKey = value ?? "";
                    KeyError = "";
                    PublishState();
                }));
            ActiveControl = operation.Control;
            _cancellable = network;
            if (Center != null && network)
            {
                var item = Center.Begin(this, ActiveControl, "", _backend.DisplayName,
                    action == ProjectAction.Check ? "检查更新" : "安装 / 更新", RequestStop,
                    action == ProjectAction.Check ? CheckRetry(Target, session.Id) : null);
                item.Update(action == ProjectAction.Check ? "检查中" : "准备中", Target);
                operation.Control.CommitStarted = () => _events.Enqueue(RefreshControls);
            }
            SetProgress(0);
            PublishState();
            RefreshControls();
            OperationFailure failure = null;
            WorkScheduler.Operations.Run(() => _operations.Execute(operation), error => failure = error, delegate
            {
                operation.Control.Finish();
                try
                {
                    ProjectSnapshot snapshot = _operations.Capture(operation.Target);
                    _events.Enqueue(() => ApplySnapshot(generation, snapshot, null));
                }
                catch (Exception error)
                {
                    if (failure == null) failure = OperationFailure.FromException(error);
                }
                _events.Enqueue(delegate
                {
                    var item = Center == null ? null : Center.Find(operation.Control);
                    if (item != null && action == ProjectAction.Check && session != _settings.Releases.Current)
                    {
                        item.SkipReason = "版本偏好已更改，已忽略旧检查结果。";
                        item.Retry = null;
                    }
                    else if (item != null && failure == null && !operation.Control.IsCancelled)
                    {
                        item.Completion = action == ProjectAction.Install ? "安装完成。" :
                            string.IsNullOrEmpty(_remoteVersion) ? "检查完成。" : "检查完成：" + _remoteVersion;
                    }
                    Finish(failure);
                });
            });
        }

        private Func<bool> CheckRetry(string target, Guid session)
        {
            return delegate
            {
                if (!CanEdit || Target != target || _settings.Releases.Current.Id != session) return false;
                Run(ProjectAction.Check);
                return Busy;
            };
        }

        private void Report(double? percent, string text)
        {
            if (ActiveControl.IsCancelled || ActiveControl.IsPaused) return;
            string message = text ?? "";
            bool download = message.StartsWith("正在下载", StringComparison.Ordinal) || message.StartsWith("下载：", StringComparison.Ordinal);
            bool transfer = download || message.StartsWith("准备下载", StringComparison.Ordinal) || message.StartsWith("使用 ", StringComparison.Ordinal);
            bool allow = (PauseAllowed || transfer) && ActiveControl.Phase != "committing" && !(percent >= 72.0);
            if (PauseAllowed != allow)
            {
                PauseAllowed = allow;
                RefreshControls();
            }
            Status = message;
            var item = Center == null ? null : Center.Find(ActiveControl);
            if (item != null)
            {
                item.Update(download ? "下载中" : "进行中", message);
            }
            if (!_showProgress)
            {
                _showProgress = true;
                Notify("ShowProgress");
            }
            SetProgress(percent);
            if (download)
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (now - _lastDownloadLog < 2) return;
                _lastDownloadLog = now;
            }
            Log.Info(message);
        }

        private void Finish(OperationFailure failure)
        {
            if (Center != null) Center.Finish(ActiveControl, failure);
            ActiveControl.Dispose();
            ActiveControl = null;
            PauseAllowed = false;
            _showProgress = false;
            Notify("ShowProgress");
            SetProgress(Percent);
            PublishState();
            RefreshControls();
            if (failure != null) Status = Log.Report(failure.IsCancelled ? null : "操作失败", failure, true);
        }

        public override void RequestStop()
        {
            if (!Busy) return;
            Status = ActiveControl.RequestCancel() ? "正在取消任务，保留下载缓存…" : "正在完成不可中断的操作，完成后即可退出。";
            RefreshControls();
        }

        public void Dispose()
        {
            _settings.PreferencesChanged -= ResetRemoteVersion;
            _events.Dispose();
            if (ActiveControl != null) ActiveControl.Dispose();
        }
    }
}
