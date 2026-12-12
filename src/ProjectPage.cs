using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using IOPath = System.IO.Path;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CpaManager
{
    public interface IManagerPage
    {
        string PageKey { get; }
        bool Busy { get; }
        bool Checking { get; }
        bool PendingDownloads { get; }
        bool CanPause { get; }
        bool IsPaused { get; }
        bool CanCancel { get; }
        UIElement RootElement { get; }
        string TargetDirectory();
        bool Persist(bool quiet);
        void TogglePause();
        void RequestStop();
        void DisposeResources();
    }

    public sealed class ProjectPage : IManagerPage
    {
        private sealed class PageEvent
        {
            public string Kind;
            public int Generation;
            public ReleaseSession Session;
            public string TargetKey;
            public double? Progress;
            public string Text;
            public string Local;
            public string Latest;
            public bool? Running;
            public string Service;
            public string AdminKey;
            public string KeyError;
            public string BackupText;
        }

        private readonly MainWindow _app;
        private readonly string _key;
        private readonly bool _smoke;
        private readonly ProjectBackendConfig _backend;
        private readonly VersionCache _versionCache = new VersionCache();
        private readonly ConcurrentQueue<PageEvent> _events = new ConcurrentQueue<PageEvent>();
        private readonly HashSet<string> _staleRefreshAttempts = new HashSet<string>(StringComparer.Ordinal);
        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _dailyTimer;
        private DispatcherTimer _dailyRetryTimer;

        private readonly Grid _root;
        private readonly TextBox _folderEntry;
        private readonly Button _browseBtn;
        private readonly TextBlock _versionsText;
        private readonly TextBlock _serviceText;
        private readonly Button _startBtn;
        private readonly Button _stopBtn;
        private readonly Button _restartBtn;
        private readonly TextBox _adminKeyBox;
        private readonly Button _copyKeyBtn;
        private readonly Button _importKeyBtn;
        private readonly Button _resetKeyBtn;
        private readonly TextBlock _keyNoticeText;
        private readonly TextBlock _savedText;
        private readonly Button _checkBtn;
        private readonly Button _installBtn;
        private readonly Button _clearBackupBtn;
        private readonly StackPanel _updateIndicator;
        private readonly TextBlock _statusText;
        private readonly ProgressBar _progressBar;
        private readonly Button _pauseBtn;
        private readonly Button _cancelBtn;

        private bool _busy;
        private bool _downloading;
        private bool _checking;
        private int _generation;
        private DownloadControl _control = new DownloadControl();
        private bool? _running;
        private bool _directoryEditing;
        private string _localVersion;
        private string _remoteVersion;
        private bool _remoteCached = true;
        private string _adminKeyValue = "";
        private string _backupButtonText = "清空安装备份";
        private double _lastDownloadLogSec = -10.0;
        private readonly Stopwatch _mono = Stopwatch.StartNew();

        public string PageKey { get { return _key; } }
        public bool Busy { get { return _busy; } }
        public bool Checking { get { return _checking; } }
        public bool PendingDownloads { get { return false; } }
        public bool CanPause { get { return _busy && _downloading && _pauseBtn.Visibility == Visibility.Visible && _control.Phase != "committing"; } }
        public bool IsPaused { get { return _control.IsPaused; } }
        public bool CanCancel { get { return _busy && _cancelBtn.Visibility == Visibility.Visible; } }
        public UIElement RootElement { get { return _root; } }

        public event Action<bool> UpdateBadgeChanged;

        public ProjectPage(MainWindow app, string key, bool smoke)
        {
            _app = app;
            _key = key;
            _smoke = smoke;
            _backend = ProjectBackends.ForKey(key);

            Dictionary<string, object> settings = _app.ProjectProfiles[key];
            string initDir = JsonUtil.GetString(settings, "directory", IOPath.Combine(AppPaths.Root, _backend.DisplayName));

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += delegate { _saveTimer.Stop(); Persist(true); };

            _root = new Grid { Margin = new Thickness(16) };
            StackPanel stack = new StackPanel();
            _root.Children.Add(stack);

            // Project link
            TextBlock link = new TextBlock();
            link.Text = "项目主页：" + _backend.Repo;
            link.Foreground = AppTheme.Brush(AppTheme.PrimaryColor);
            link.Cursor = Cursors.Hand;
            link.Margin = new Thickness(0, 0, 0, 10);
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.MouseLeftButtonUp += delegate { OpenUrl(_backend.Repo); };
            stack.Children.Add(link);

            // Directory row
            Grid dirRow = new Grid();
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock dirLbl = new TextBlock { Text = "解压目录：", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dirLbl, 0);
            dirRow.Children.Add(dirLbl);

            _folderEntry = new TextBox { Text = initDir };
            _folderEntry.MouseDoubleClick += delegate { EditDirectory(); };
            _folderEntry.GotFocus += delegate { if (string.IsNullOrWhiteSpace(_folderEntry.Text)) EditDirectory(); };
            _folderEntry.LostFocus += delegate { FinishDirectoryEdit(); };
            _folderEntry.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    FinishDirectoryEdit();
                    e.Handled = true;
                }
            };
            _folderEntry.TextChanged += delegate { OnFolderChanged(); };
            Grid.SetColumn(_folderEntry, 1);
            dirRow.Children.Add(_folderEntry);

            _browseBtn = new Button { Content = "选择文件夹", Margin = new Thickness(8, 0, 0, 0) };
            _browseBtn.Click += delegate { ChooseFolder(); };
            Grid.SetColumn(_browseBtn, 2);
            dirRow.Children.Add(_browseBtn);
            stack.Children.Add(dirRow);

            // Versions label
            Dictionary<string, object> latestMap = JsonUtil.GetDict(settings, "latest");
            _remoteVersion = JsonUtil.GetString(latestMap, TargetDirectory().ToLowerInvariant(), null);
            _versionsText = new TextBlock
            {
                Text = "本地版本：正在检测…  " + RemoteLabel(),
                Margin = new Thickness(0, 10, 0, 10)
            };
            stack.Children.Add(_versionsText);

            // Service control GroupBox
            GroupBox serviceBox = new GroupBox { Header = "服务控制" };
            Grid srvGrid = new Grid();
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srvGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _serviceText = new TextBlock
            {
                Text = "正在检测…",
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(_serviceText, 0);
            srvGrid.Children.Add(_serviceText);

            _startBtn = new Button { Content = "启动", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            _startBtn.Click += delegate { HandleStartOrDashboard(); };
            Grid.SetColumn(_startBtn, 1);
            srvGrid.Children.Add(_startBtn);

            _stopBtn = new Button { Content = "停止", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            ApplyButtonStyle(_stopBtn, "DangerButton");
            _stopBtn.Click += delegate { RunAction("stop"); };
            Grid.SetColumn(_stopBtn, 2);
            srvGrid.Children.Add(_stopBtn);

            _restartBtn = new Button { Content = "重启", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            _restartBtn.Click += delegate { RunAction("restart"); };
            Grid.SetColumn(_restartBtn, 3);
            srvGrid.Children.Add(_restartBtn);

            serviceBox.Content = srvGrid;
            stack.Children.Add(serviceBox);

            // Admin Key or first install note
            if (_key == "plus")
            {
                GroupBox keyBox = new GroupBox { Header = "管理员登录 Key", Margin = new Thickness(0, 10, 0, 0) };
                Grid keyGrid = new Grid();
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _adminKeyBox = new TextBox { IsReadOnly = true };
                Grid.SetColumn(_adminKeyBox, 0);
                keyGrid.Children.Add(_adminKeyBox);

                _copyKeyBtn = new Button { Content = "复制 Key", Margin = new Thickness(8, 0, 0, 0) };
                ApplyButtonStyle(_copyKeyBtn, "PrimaryButton");
                _copyKeyBtn.Click += delegate { CopyKey(); };
                Grid.SetColumn(_copyKeyBtn, 1);
                keyGrid.Children.Add(_copyKeyBtn);

                _importKeyBtn = new Button { Content = "录入已有 Key", Margin = new Thickness(8, 0, 0, 0) };
                _importKeyBtn.Click += delegate { EnterKey(); };
                Grid.SetColumn(_importKeyBtn, 2);
                keyGrid.Children.Add(_importKeyBtn);

                _resetKeyBtn = new Button { Content = "重置密码", Margin = new Thickness(8, 0, 0, 0) };
                _resetKeyBtn.Click += delegate { ResetKey(); };
                Grid.SetColumn(_resetKeyBtn, 3);
                keyGrid.Children.Add(_resetKeyBtn);

                keyBox.Content = keyGrid;
                stack.Children.Add(keyBox);

                TextBlock keyTip = new TextBlock
                {
                    Text = "首次启动自动捕获 Key；已有 Key 可录入，使用 Windows 当前用户加密保存。",
                    Margin = new Thickness(0, 4, 0, 0)
                };
                stack.Children.Add(keyTip);

                _keyNoticeText = new TextBlock { Foreground = AppTheme.Brush(AppTheme.DangerTextColor) };
                stack.Children.Add(_keyNoticeText);
            }
            else
            {
                TextBlock cliTip = new TextBlock
                {
                    Text = "首次安装自动创建本机监听配置；使用前请在 config.yaml 配置上游账号。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                stack.Children.Add(cliTip);
            }

            _savedText = new TextBlock { Text = "解压目录自动保存", Margin = new Thickness(0, 4, 0, 8) };
            stack.Children.Add(_savedText);

            // Action buttons row
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            _checkBtn = new Button { Content = "检查最新版" };
            _checkBtn.Click += delegate { RunAction("check"); };
            actions.Children.Add(_checkBtn);

            _installBtn = new Button { Content = "安装 / 升级", Margin = new Thickness(10, 0, 0, 0) };
            ApplyButtonStyle(_installBtn, "PrimaryButton");
            _installBtn.Click += delegate { RunAction("install"); };
            actions.Children.Add(_installBtn);

            _clearBackupBtn = new Button { Content = "清空安装备份", Margin = new Thickness(10, 0, 10, 0) };
            _clearBackupBtn.Click += delegate { ClearBackups(); };
            actions.Children.Add(_clearBackupBtn);

            _updateIndicator = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            _updateIndicator.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = AppTheme.Brush(AppTheme.BadgeDotColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });
            _updateIndicator.Children.Add(new TextBlock
            {
                Text = "有新版本",
                Foreground = AppTheme.Brush(AppTheme.DangerTextColor),
                VerticalAlignment = VerticalAlignment.Center
            });
            actions.Children.Add(_updateIndicator);
            stack.Children.Add(actions);

            _statusText = new TextBlock
            {
                Text = "可检查版本，或在解压目录安装最新版。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 6)
            };
            stack.Children.Add(_statusText);

            Grid progRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _progressBar = new ProgressBar { Maximum = 100, Minimum = 0, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_progressBar, 0);
            progRow.Children.Add(_progressBar);

            _pauseBtn = new Button { Content = "⏸", Width = 34, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            _pauseBtn.Click += delegate { TogglePause(); };
            Grid.SetColumn(_pauseBtn, 1);
            progRow.Children.Add(_pauseBtn);

            _cancelBtn = new Button { Content = "取消任务", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            _cancelBtn.Click += delegate { RequestStop(); };
            Grid.SetColumn(_cancelBtn, 2);
            progRow.Children.Add(_cancelBtn);
            stack.Children.Add(progRow);

            UpdateButtonStates();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _pollTimer.Tick += delegate { PollEvents(); };
            _pollTimer.Start();

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _refreshTimer.Tick += delegate
            {
                if (_app.IsClosing || _app.WindowState == WindowState.Minimized || !_root.IsVisible) return;
                TriggerSnapshot();
            };
            _refreshTimer.Start();
            _root.IsVisibleChanged += delegate
            {
                if (_root.IsVisible && !_app.IsClosing) TriggerSnapshot();
            };
            TriggerSnapshot();

            Write(string.Format(CultureInfo.InvariantCulture, "[{0}] 管理页面就绪，解压目录：{1}", _backend.DisplayName, TargetDirectory()));

            if (!_smoke)
            {
                _dailyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(key == "cli" ? 900 : 1200) };
                _dailyTimer.Tick += delegate
                {
                    _dailyTimer.Stop();
                    DailyCheck();
                };
                _dailyTimer.Start();
            }
        }

        private static void ApplyButtonStyle(Button btn, string resourceKey)
        {
            AppTheme.ApplyStyle(btn, resourceKey);
        }

        public string TargetDirectory()
        {
            string raw = (_folderEntry != null ? _folderEntry.Text : "").Trim();
            if (string.IsNullOrEmpty(raw)) raw = IOPath.Combine(AppPaths.Root, _backend.DisplayName);
            if (!IOPath.IsPathRooted(raw)) raw = IOPath.Combine(AppPaths.Root, raw);
            return IOPath.GetFullPath(raw);
        }

        private string RemoteLabel()
        {
            string label = (!string.IsNullOrEmpty(_remoteVersion) && _remoteCached) ? "最新版本（缓存）" : "最新版本";
            return label + "：" + (!string.IsNullOrEmpty(_remoteVersion) ? _remoteVersion : "尚未检查");
        }

        private void RefreshStaleCache()
        {
            if (_busy || _smoke || _app.IsClosing) return;
            if (VersionUtil.HasUpdate(_remoteVersion, _localVersion))
            {
                string k = TargetDirectory().ToLowerInvariant() + "\0" + (_localVersion ?? "") + "\0" + (_remoteVersion ?? "");
                if (_staleRefreshAttempts.Add(k))
                {
                    RunAction("check");
                }
            }
        }

        private void ChooseFolder()
        {
            string t = TargetDirectory();
            string initial = Directory.Exists(t) ? t : AppPaths.Root;
            string picked = FolderPicker.PickFolder(_app, "选择解压目录", initial);
            if (!string.IsNullOrEmpty(picked))
            {
                _directoryEditing = false;
                _folderEntry.Text = picked;
            }
        }

        private void EditDirectory()
        {
            if (_busy || _app.IsClosing) return;
            _directoryEditing = true;
            _folderEntry.IsReadOnly = false;
            _folderEntry.Focus();
            _folderEntry.SelectAll();
        }

        private void FinishDirectoryEdit()
        {
            _directoryEditing = false;
            UpdateButtonStates();
        }

        private void OnFolderChanged()
        {
            _generation++;
            _running = null;
            _localVersion = null;
            _adminKeyValue = "";
            _backupButtonText = "清空安装备份";
            if (_adminKeyBox != null) _adminKeyBox.Text = "";
            Dictionary<string, object> latestMap = JsonUtil.GetDict(_app.ProjectProfiles[_key], "latest");
            _remoteVersion = JsonUtil.GetString(latestMap, TargetDirectory().ToLowerInvariant(), null);
            _remoteCached = true;
            _versionsText.Text = "本地版本：正在检测…  " + RemoteLabel();
            _serviceText.Text = "正在检测…";
            _serviceText.Foreground = AppTheme.Brush(AppTheme.TextMutedColor);
            _saveTimer.Stop();
            _savedText.Text = "正在等待自动保存…";
            _saveTimer.Start();
            UpdateButtonStates();
            TriggerSnapshot();
            Write(string.Format(CultureInfo.InvariantCulture, "[{0}] 解压目录变更：{1}", _backend.DisplayName, TargetDirectory()));
        }

        public void ResetRemoteVersion()
        {
            _remoteVersion = null;
            _remoteCached = false;
            _staleRefreshAttempts.Clear();
            _versionsText.Text = "本地版本：" + (_localVersion ?? "未安装或无法识别") + "  " + RemoteLabel();
            UpdateBadge();
            UpdateButtonStates();
        }

        public void UpdateBadge()
        {
            bool available = VersionUtil.HasUpdate(_localVersion, _remoteVersion);
            _updateIndicator.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            if (UpdateBadgeChanged != null) UpdateBadgeChanged(available);
        }

        public bool Persist(bool quiet)
        {
            _saveTimer.Stop();
            _app.ProjectProfiles[_key]["directory"] = _folderEntry.Text;
            try
            {
                _app.Save();
                _savedText.Text = "解压目录已自动保存";
                return true;
            }
            catch (Exception ex)
            {
                _savedText.Text = "解压目录自动保存失败";
                if (!quiet) PromptHelper.Error(_app, "保存失败", ex.Message);
                return false;
            }
        }

        private void UpdateButtonStates()
        {
            UpdateBadge();
            _clearBackupBtn.Content = _backupButtonText;
            bool installed = File.Exists(IOPath.Combine(TargetDirectory(), _backend.Executable));
            bool available = VersionUtil.HasUpdate(_localVersion, _remoteVersion);
            _installBtn.Content = installed ? "升级" : "安装最新版";
            _installBtn.IsEnabled = installed ? (available && !_busy) : !_busy;

            if (_running == true)
            {
                _startBtn.Content = "打开后台";
                ApplyButtonStyle(_startBtn, "PrimaryButton");
                _startBtn.IsEnabled = !_busy;
            }
            else
            {
                _startBtn.Content = "启动";
                ApplyButtonStyle(_startBtn, "SuccessButton");
                _startBtn.IsEnabled = installed && !_busy && _running == false;
            }

            _stopBtn.IsEnabled = !_busy && _running == true;
            _restartBtn.IsEnabled = !_busy && _running == true;
            _checkBtn.IsEnabled = !_busy;
            _browseBtn.IsEnabled = !_busy;
            _clearBackupBtn.IsEnabled = !_busy;

            if (_busy) _directoryEditing = false;
            _folderEntry.IsEnabled = !_busy;
            _folderEntry.IsReadOnly = !_busy && !string.IsNullOrWhiteSpace(_folderEntry.Text) && !_directoryEditing;

            if (_key == "plus")
            {
                _copyKeyBtn.IsEnabled = !string.IsNullOrEmpty(_adminKeyValue);
                _importKeyBtn.IsEnabled = !_busy;
                _resetKeyBtn.IsEnabled = installed && !_busy && !_app.IsClosing;
            }
        }

        private void HandleStartOrDashboard()
        {
            if (_running == true) OpenDashboard();
            else RunAction("start");
        }

        public int DashboardPort()
        {
            int defaultPort = _backend.DefaultPort;
            try
            {
                string target = TargetDirectory();
                List<DiscoveredServer> servers = ProjectBackends.RunningServers(_backend, target);
                DiscoveredServer srv = servers.Count > 0 ? servers[0] : null;
                string h;
                int port;
                ProjectBackends.ServerEndpoint(_backend, target, srv, out h, out port);
                if (port >= 1 && port <= 65535) return port;
            }
            catch { }
            return defaultPort;
        }

        private void OpenDashboard()
        {
            string url = string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/management.html", DashboardPort());
            OpenUrl(url);
            string notice = "已在默认浏览器打开后台：" + url;
            if (_running != true) notice += "（提示：服务尚未启动）";
            _statusText.Text = notice;
            Write(string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", _backend.DisplayName, notice));
        }

        private void CopyKey()
        {
            Clipboard.SetText(_adminKeyValue ?? "");
            _statusText.Text = "登录 Key 已复制。";
            PromptHelper.Success(_app, "已复制", "管理员登录 Key 已复制到剪贴板。");
        }

        private void EnterKey()
        {
            string value = PromptHelper.AskString(_app, "录入已有 Key", "填写已有登录 Key，不会重置服务凭据：", "", true);
            if (!string.IsNullOrEmpty(value))
            {
                try
                {
                    string t = TargetDirectory();
                    Directory.CreateDirectory(t);
                    ProjectBackends.SaveAdminKey(t, value);
                    _adminKeyValue = value.Trim();
                    _adminKeyBox.Text = _adminKeyValue;
                    UpdateButtonStates();
                }
                catch (Exception ex)
                {
                    PromptHelper.Error(_app, "保存失败", ex.Message);
                }
            }
        }

        private void ResetKey()
        {
            if (_key != "plus" || _busy || _app.IsClosing) return;
            if (!File.Exists(IOPath.Combine(TargetDirectory(), _backend.Executable)))
            {
                _statusText.Text = "请先安装 CPA-Manager-Plus 或检查解压目录。";
                return;
            }
            if (PromptHelper.Confirm(_app, "重置管理员密码",
                "确定要重置 CPA-Manager-Plus 管理员登录 Key 吗？\n\n将生成新的登录 Key，原 Key 将失效。若服务正在运行，会先停止并在完成后恢复。新 Key 会自动填入并使用 Windows 当前用户加密保存。",
                false))
            {
                RunAction("reset_key");
            }
        }

        private PageEvent CaptureSnapshot(string target, int generation)
        {
            bool installed = File.Exists(IOPath.Combine(target, _backend.Executable));
            bool? running = false;
            string service = "尚未安装，请点击“安装最新版”";
            string version = null;
            if (installed)
            {
                List<DiscoveredServer> servers = ProjectBackends.RunningServers(_backend, target);
                bool r;
                ProjectBackends.ServerStatus(_backend, target, servers, out r, out service);
                running = r;
                version = _versionCache.Read(target, _backend.Executable, delegate(string dir) { return ProjectBackends.LocalVersion(_backend, dir); });
            }
            string key = "";
            string keyError = "";
            if (_key == "plus" && Directory.Exists(target))
            {
                try { key = ProjectBackends.FindAdminKey(target); }
                catch { keyError = "登录 Key 无法读取，可重新录入；服务控制仍可正常使用。"; }
            }
            string backupText = "清空安装备份";
            if (Directory.Exists(target))
            {
                try { backupText = BackupManager.BackupButtonText(target, "project", null); }
                catch { }
            }
            PageEvent ev = new PageEvent();
            ev.Kind = "snapshot";
            ev.Generation = generation;
            ev.Running = running;
            ev.Service = service;
            ev.Local = version;
            ev.AdminKey = key;
            ev.KeyError = keyError;
            ev.BackupText = backupText;
            return ev;
        }

        private void TriggerSnapshot()
        {
            if (_busy || _checking || _app.IsClosing) return;
            _checking = true;
            int gen = _generation;
            string target = TargetDirectory();
            Thread t = new Thread(delegate()
            {
                try
                {
                    _events.Enqueue(CaptureSnapshot(target, gen));
                }
                catch
                {
                    _events.Enqueue(new PageEvent
                    {
                        Kind = "snapshot",
                        Generation = gen,
                        Running = null,
                        Service = "状态检测失败，将自动重试",
                        Local = null,
                        AdminKey = "",
                        KeyError = ""
                    });
                }
                finally
                {
                    _events.Enqueue(new PageEvent { Kind = "checked", Generation = gen });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void DailyCheck()
        {
            if (!_app.VisibleTabs.Contains(_key)) return;
            if (_busy)
            {
                if (_dailyRetryTimer != null) _dailyRetryTimer.Stop();
                _dailyRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _dailyRetryTimer.Tick += delegate
                {
                    if (_dailyRetryTimer != null) _dailyRetryTimer.Stop();
                    DailyCheck();
                };
                _dailyRetryTimer.Start();
                return;
            }
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Dictionary<string, object> checks = JsonUtil.GetDict(_app.ProjectProfiles[_key], "checks");
            string lastCheckDay = JsonUtil.GetString(checks, TargetDirectory().ToLowerInvariant(), "");
            if (lastCheckDay != today || string.IsNullOrEmpty(_remoteVersion))
            {
                RunAction("check");
            }
            else
            {
                RefreshStaleCache();
            }
        }

        private void ClearBackups()
        {
            if (_busy || _app.IsClosing) return;
            string target = TargetDirectory();
            int count;
            try
            {
                count = BackupManager.BackupDirectories(target, "project", null, false).Count;
            }
            catch (Exception ex)
            {
                _statusText.Text = "读取安装备份失败：" + ex.Message;
                return;
            }
            if (count == 0)
            {
                _statusText.Text = "没有可清理的安装备份。";
                return;
            }
            if (PromptHelper.Confirm(_app, "清空安装备份",
                string.Format(CultureInfo.InvariantCulture, "删除此目录中的 {0} 个安装备份？\n{1}\n\n清空后无法使用它们恢复旧文件。", count, target),
                false))
            {
                RunAction("clear_backups");
            }
        }

        public void RunAction(string action)
        {
            if (_busy || _app.IsClosing || !Persist(false)) return;
            string target = TargetDirectory();
            NetworkRoute route = _app.BuildNetworkRoute();
            if (action == "check" || action == "install")
            {
                try
                {
                    if (_app.ProxyEnabled && string.IsNullOrEmpty(route.Proxy))
                    {
                        throw new ArgumentException("请填写代理地址。");
                    }
                    HttpEngine.ValidateProxy(route.Proxy);
                }
                catch (Exception ex)
                {
                    PromptHelper.Error(_app, "代理设置", ex.Message);
                    return;
                }
            }
            _busy = true;
            _downloading = false;
            _generation++;
            int generation = _generation;
            DownloadControl oldControl = _control;
            _control = new DownloadControl();
            if (oldControl != null) { try { oldControl.Dispose(); } catch { } }
            DownloadControl control = _control;
            UpdateButtonStates();
            _progressBar.Value = 0;
            _pauseBtn.Content = "⏸";
            _pauseBtn.Visibility = Visibility.Collapsed;
            _cancelBtn.Visibility = (action == "install" || action == "check") ? Visibility.Visible : Visibility.Collapsed;
            _app.RefreshLogTaskControls();

            ReleaseSession session = _app.Releases.Current;
            int workers = _app.DownloadWorkers;

            Thread t = new Thread(delegate()
            {
                try
                {
                    Action<double?, string> report = delegate(double? val, string text)
                    {
                        _events.Enqueue(new PageEvent { Kind = "progress", Progress = val, Text = text });
                    };
                    if (action == "start" || action == "stop" || action == "restart")
                    {
                        ProjectBackends.ControlServer(_backend, action, report, target);
                    }
                    else if (action == "clear_backups")
                    {
                        BackupManager.ClearBackups(target, "project", report, null, null, false, null);
                    }
                    else if (action == "reset_key" && _key == "plus")
                    {
                        report(null, "正在重置管理员登录 Key…");
                        string newKey = ProjectBackends.ResetAdminKey(target, report);
                        _events.Enqueue(new PageEvent { Kind = "admin_key", Generation = generation, Text = newKey });
                        report(100, "管理员密码重置成功，新 Key 已加密保存，可点击“复制 Key”使用。");
                    }
                    else
                    {
                        if (action == "install") Directory.CreateDirectory(target);
                        ProjectBackends.Update(_backend, route, report, action == "check", target,
                            delegate(string local, string latest)
                            {
                                _events.Enqueue(new PageEvent
                                {
                                    Kind = "versions",
                                    Generation = generation,
                                    Session = session,
                                    TargetKey = target.ToLowerInvariant(),
                                    Local = local,
                                    Latest = latest
                                });
                            }, session.IncludePrerelease, workers, control);
                    }
                    _events.Enqueue(CaptureSnapshot(target, generation));
                    _events.Enqueue(new PageEvent { Kind = "done" });
                }
                catch (DownloadCancelled cex)
                {
                    try { _events.Enqueue(CaptureSnapshot(target, generation)); } catch { }
                    _events.Enqueue(new PageEvent { Kind = "cancelled", Text = cex.Message });
                }
                catch (Exception ex)
                {
                    try { _events.Enqueue(CaptureSnapshot(target, generation)); } catch { }
                    string sanitized = Regex.Replace(ex.Message, @"(https?://)[^/@\s]+@", "$1***@");
                    _events.Enqueue(new PageEvent { Kind = "error", Text = sanitized });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void PollEvents()
        {
            PageEvent ev;
            while (_events.TryDequeue(out ev))
            {
                if (ev.Kind == "checked")
                {
                    _checking = false;
                    continue;
                }
                if (ev.Kind == "admin_key")
                {
                    if (ev.Generation == _generation)
                    {
                        _adminKeyValue = ev.Text ?? "";
                        if (_adminKeyBox != null) _adminKeyBox.Text = _adminKeyValue;
                        if (_keyNoticeText != null) _keyNoticeText.Text = "";
                        UpdateButtonStates();
                    }
                    continue;
                }
                if (ev.Kind == "snapshot")
                {
                    if (ev.Generation == _generation)
                    {
                        _running = ev.Running;
                        _localVersion = ev.Local;
                        _serviceText.Text = ev.Service ?? "";
                        if (_running == true) _serviceText.Foreground = AppTheme.Brush(AppTheme.SuccessColor);
                        else if (_running == false) _serviceText.Foreground = AppTheme.Brush(AppTheme.DangerTextColor);
                        else _serviceText.Foreground = AppTheme.Brush(AppTheme.TextMutedColor);
                        _versionsText.Text = string.Format(CultureInfo.InvariantCulture, "本地版本：{0}  {1}", _localVersion ?? "未安装或无法识别", RemoteLabel());
                        _adminKeyValue = ev.AdminKey ?? "";
                        if (_adminKeyBox != null) _adminKeyBox.Text = _adminKeyValue;
                        if (_key == "plus" && _keyNoticeText != null) _keyNoticeText.Text = ev.KeyError ?? "";
                        if (!string.IsNullOrEmpty(ev.BackupText)) _backupButtonText = ev.BackupText;
                        UpdateButtonStates();
                        RefreshStaleCache();
                    }
                    continue;
                }
                if (ev.Kind == "versions")
                {
                    if (ev.Session != _app.Releases.Current) continue;
                    if (!string.IsNullOrEmpty(ev.Latest))
                    {
                        Dictionary<string, object> settings = _app.ProjectProfiles[_key];
                        Dictionary<string, object> latestMap = JsonUtil.GetDict(settings, "latest");
                        if (latestMap == null)
                        {
                            latestMap = new Dictionary<string, object>(StringComparer.Ordinal);
                            settings["latest"] = latestMap;
                        }
                        latestMap[ev.TargetKey] = ev.Latest;
                        Dictionary<string, object> checksMap = JsonUtil.GetDict(settings, "checks");
                        if (checksMap == null)
                        {
                            checksMap = new Dictionary<string, object>(StringComparer.Ordinal);
                            settings["checks"] = checksMap;
                        }
                        checksMap[ev.TargetKey] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        try { _app.Save(); }
                        catch { _savedText.Text = "最新版本缓存保存失败"; }
                    }
                    if (ev.Generation == _generation && ev.TargetKey == TargetDirectory().ToLowerInvariant())
                    {
                        _localVersion = ev.Local;
                        if (!string.IsNullOrEmpty(ev.Latest))
                        {
                            _remoteVersion = ev.Latest;
                            _remoteCached = false;
                        }
                        string remoteText = !string.IsNullOrEmpty(ev.Latest) ? RemoteLabel() : "最新版本：检查中…";
                        _versionsText.Text = string.Format(CultureInfo.InvariantCulture, "本地版本：{0}  {1}", _localVersion ?? "未安装或无法识别", remoteText);
                        UpdateBadge();
                        UpdateButtonStates();
                    }
                    continue;
                }
                if (ev.Kind == "progress")
                {
                    string msg = ev.Text ?? "";
                    if (_control.IsCancelled || _control.IsPaused) continue;
                    bool isTransferMsg = msg.StartsWith("准备下载", StringComparison.Ordinal) ||
                                         msg.StartsWith("正在下载", StringComparison.Ordinal) ||
                                         msg.StartsWith("下载：", StringComparison.Ordinal) ||
                                         msg.StartsWith("使用 ", StringComparison.Ordinal);
                    if (isTransferMsg && _control.Phase != "committing" && (!ev.Progress.HasValue || ev.Progress.Value < 72.0))
                    {
                        _downloading = true;
                        _pauseBtn.Visibility = Visibility.Visible;
                    }
                    else if (_control.Phase == "committing" || (ev.Progress.HasValue && ev.Progress.Value >= 72.0))
                    {
                        _downloading = false;
                        _pauseBtn.Visibility = Visibility.Collapsed;
                    }
                    _statusText.Text = msg;
                    _progressBar.Visibility = Visibility.Visible;
                    if (!ev.Progress.HasValue)
                    {
                        _progressBar.IsIndeterminate = true;
                    }
                    else
                    {
                        _progressBar.IsIndeterminate = false;
                        _progressBar.Value = ev.Progress.Value;
                    }
                    if (msg.StartsWith("正在下载", StringComparison.Ordinal) || msg.StartsWith("下载：", StringComparison.Ordinal))
                    {
                        double now = _mono.Elapsed.TotalSeconds;
                        if (now - _lastDownloadLogSec < 2.0) continue;
                        _lastDownloadLogSec = now;
                    }
                }
                else
                {
                    _busy = false;
                    _downloading = false;
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _cancelBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                    _progressBar.Visibility = Visibility.Collapsed;
                    UpdateButtonStates();
                    _app.RefreshLogTaskControls();
                    if (ev.Kind == "cancelled")
                    {
                        _statusText.Text = ev.Text ?? "任务已取消。";
                    }
                    else if (ev.Kind == "error")
                    {
                        _statusText.Text = "操作失败，请查看日志。";
                        PromptHelper.Error(_app, _backend.DisplayName + " 操作失败", ev.Text ?? "");
                    }
                }
                if (!string.IsNullOrEmpty(ev.Text))
                {
                    string entry = ev.Text.TrimStart().StartsWith("[", StringComparison.Ordinal)
                        ? ev.Text
                        : string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", _backend.DisplayName, ev.Text);
                    Write(entry);
                }
            }
        }

        public void TogglePause()
        {
            if (!CanPause) return;
            if (_control.IsPaused)
            {
                _control.Resume();
                _pauseBtn.Content = "⏸";
                _statusText.Text = "正在继续下载…";
            }
            else
            {
                _control.Pause();
                _progressBar.IsIndeterminate = false;
                _pauseBtn.Content = "▶";
                _statusText.Text = "已暂停下载，点击 ▶ 继续。";
            }
            _app.RefreshLogTaskControls();
        }

        public void RequestStop()
        {
            if (_busy)
            {
                bool cancelled = _control.RequestCancel();
                _statusText.Text = cancelled ? "正在取消任务，保留下载缓存…" : "正在写入安装文件，完成后即可退出。";
                _app.RefreshLogTaskControls();
            }
        }

        public void Write(string text)
        {
            _app.WriteLog(text);
        }

        public void DisposeResources()
        {
            try { _saveTimer.Stop(); } catch { }
            try { _pollTimer.Stop(); } catch { }
            try { _refreshTimer.Stop(); } catch { }
            try { if (_dailyTimer != null) _dailyTimer.Stop(); } catch { }
            try { if (_dailyRetryTimer != null) _dailyRetryTimer.Stop(); } catch { }
            try { if (_control != null) _control.Dispose(); } catch { }
        }

        private static void OpenUrl(string url)
        {
            AppTheme.SafeShellOpen(url);
        }
    }
}
