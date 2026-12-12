using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class MainWindow : Window
    {
        private enum ManagerEventKind { Release, Progress, Ready, Error, Cancelled }

        private sealed class ManagerEvent
        {
            public ManagerEventKind Kind;
            public int Generation;
            public double? Progress;
            public string Text;
            public OperationFailure Failure;
            public ManagerReleaseInfo Release;
            public string Stage;
        }

        private sealed class TabHeaderPair
        {
            public TextBlock TitleText;
            public Ellipse Dot;
        }

        private const double ManagerCheckIntervalSeconds = 5 * 3600.0;

        private readonly string _smokeReport;
        private readonly string _settingsFile;
        private bool _cacheWriting;
        private bool _cacheWriteRequested;
        private readonly SoftwareTasks _softwareTasks;
        private readonly TaskEventQueue<ManagerEvent> _managerEvents;

        private readonly TextBlock _managerStatusLabel;
        private readonly Border _proxyPill;
        private readonly TextBlock _proxyStatusLabel;
        private readonly Border _mirrorPill;
        private readonly TextBlock _mirrorStatusLabel;
        private readonly TabControl _notebook;
        private readonly LogPanelControl _logPanel;
        private readonly Dictionary<string, TabItem> _tabItems = new Dictionary<string, TabItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, TabHeaderPair> _tabHeaders = new Dictionary<string, TabHeaderPair>(StringComparer.Ordinal);
        private readonly Dictionary<TabItem, IManagerPage> _tabPages = new Dictionary<TabItem, IManagerPage>();
        private readonly List<IManagerPage> _pages = new List<IManagerPage>();
        private readonly ProjectPage _cliPage;
        private readonly ProjectPage _plusPage;
        private readonly PortablePage _portablePage;
        private readonly InstallerPage _installerPage;

        private readonly DispatcherTimer _windowSaveTimer;
        private readonly DispatcherTimer _managerAutoCheckTimer;

        private Dictionary<string, object> _windowPreferences;
        private Dictionary<string, object> _savedSettings;
        private SettingsWindow _settingsWindow;
        private int _managerGeneration;
        private DownloadControl _managerCheck;
        private DownloadControl _managerControl;
        private bool _closingInProgress;
        private bool _forceCloseNow;

        public string ManagerVersion { get; private set; }
        public Dictionary<string, Dictionary<string, object>> ProjectProfiles { get; private set; }
        public Dictionary<string, object> ProxySettings { get; private set; }
        internal ReleaseState Releases { get; private set; }
        public bool IncludePrerelease { get { return Releases.Current.IncludePrerelease; } }
        public List<string> VisibleTabs { get; private set; }
        public int DownloadWorkers { get; private set; }
        public int TableHeightPortable { get; private set; }
        public int TableHeightInstaller { get; private set; }
        public int TableRowHeight { get; private set; }
        public int LogHeight { get; private set; }
        public List<Dictionary<string, object>> CustomProfiles { get; private set; }
        public List<Dictionary<string, object>> PendingLegacyInstallers { get; private set; }
        public List<Dictionary<string, object>> InstallerProfiles { get; private set; }
        public string InstallerDownloadDirectory { get; private set; }
        public double? ManagerLastCheck { get { return Releases.ManagerLastCheck; } }
        public ManagerReleaseInfo ManagerRelease { get { return Releases.ManagerRelease; } }
        public bool ManagerBusy { get; private set; }
        public double? ManagerProgressValue { get; private set; }
        public string ManagerStatusText { get; private set; }
        public bool IsClosing { get { return _closingInProgress; } }

        private SoftwareProfileStore ProfileStore { get; set; }
        internal OperationLog Log { get; private set; }

        public SoftwareTasks SharedTasks { get { return _softwareTasks; } }
        public bool ProxyEnabled { get { return JsonUtil.GetBool(ProxySettings, "enabled", false); } }
        public string ProxyUrl { get { return JsonUtil.GetString(ProxySettings, "url", ""); } }
        public string GitHubMirror { get { return JsonUtil.GetString(ProxySettings, "github_mirror", ""); } }
        public bool MirrorUseProxy { get { return JsonUtil.GetBool(ProxySettings, "mirror_use_proxy", false); } }

        public MainWindow(string smokeReport)
        {
            _softwareTasks = new SoftwareTasks(4, PostTaskEvents);
            _managerEvents = new TaskEventQueue<ManagerEvent>(PostTaskEvents, HandleManagerEvent);
            _smokeReport = smokeReport;
            ManagerVersion = AppVersion.CurrentVersion();
            string adminSuffix = Elevation.IsElevated() ? "（管理员启动）" : "";
            Title = "开源软件管理器 v" + ManagerVersion + adminSuffix;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            ImageSource icon = AppPaths.LoadEmbeddedIcon();
            if (icon != null) Icon = icon;

            _settingsFile = System.IO.Path.Combine(AppPaths.Root, SettingsStore.SettingsFilename);
            ProfileStore = new SoftwareProfileStore(System.IO.Path.Combine(AppPaths.Root, ".release-cache"));
            ProjectProfiles = AppConfig.DefaultProfiles(AppPaths.Root);

            string resetWarning = null;
            Dictionary<string, object> saved;
            try
            {
                saved = SettingsStore.ReadSettings(
                    _settingsFile,
                    string.IsNullOrEmpty(smokeReport),
                    System.IO.Path.Combine(AppPaths.Root, SettingsStore.LegacySettingsFilename),
                    delegate(string backup)
                    {
                        resetWarning = "旧配置无法解密（可能重装过系统或更换了 Windows 用户），已备份为：\n" + backup + "\n\n将使用默认配置启动。";
                    });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("配置读取失败：" + ex.Message, ex);
            }

            foreach (string key in new string[] { "cli", "plus" })
            {
                Dictionary<string, object> val = JsonUtil.GetDict(saved, key);
                if (val != null && val.ContainsKey("directory") && val["directory"] is string)
                {
                    object checksObj;
                    if (!val.TryGetValue("checks", out checksObj) || checksObj is Dictionary<string, object>)
                    {
                        foreach (KeyValuePair<string, object> kv in val)
                        {
                            ProjectProfiles[key][kv.Key] = JsonUtil.DeepClone(kv.Value);
                        }
                    }
                }
                if (JsonUtil.GetDict(ProjectProfiles[key], "latest") == null)
                {
                    ProjectProfiles[key]["latest"] = new Dictionary<string, object>(StringComparer.Ordinal);
                }
            }

            ProxySettings = AppConfig.SharedProxySettings(saved, ProjectProfiles);
            Releases = new ReleaseState(saved, GitHubBackend.FetchCatalog);
            List<string> parsedTabs = AppConfig.ParseVisibleTabs(saved.ContainsKey("visible_tabs") ? saved["visible_tabs"] : null);
            VisibleTabs = parsedTabs.Count > 0 ? parsedTabs : new List<string>(AppConfig.TabKeys);
            _windowPreferences = JsonUtil.GetDict(saved, "window");

            object savedWorkersObj;
            saved.TryGetValue("download_workers", out savedWorkersObj);
            OperationFailure workerSettingFailure = null;
            try { DownloadWorkers = AppConfig.ParseDownloadWorkers(savedWorkersObj, DownloadEngine.DefaultWorkers); }
            catch (ArgumentException error)
            {
                DownloadWorkers = DownloadEngine.DefaultWorkers;
                workerSettingFailure = OperationFailure.FromException(error);
            }

            TableHeightPortable = AppConfig.ClampRows(saved.ContainsKey("table_height_portable") ? saved["table_height_portable"] : null, AppConfig.DefaultPortableRows);
            TableHeightInstaller = AppConfig.ClampRows(saved.ContainsKey("table_height_installer") ? saved["table_height_installer"] : null, AppConfig.DefaultInstallerRows);
            TableRowHeight = AppConfig.ClampRowHeight(saved.ContainsKey("table_row_height") ? saved["table_row_height"] : null, AppConfig.DefaultRowHeight);
            LogHeight = AppConfig.ClampLogLines(saved.ContainsKey("log_height") ? saved["log_height"] : null, AppConfig.DefaultLogLines);

            CustomProfiles = new List<Dictionary<string, object>>();
            List<object> rawCustom = JsonUtil.GetList(saved, "custom_software");
            if (rawCustom != null)
            {
                foreach (object item in rawCustom)
                {
                    SoftwareProfile profile = SoftwareProfile.FromCustomSettings(item);
                    if (profile != null) CustomProfiles.Add(profile.Data);
                }
            }

            string sharedDir = JsonUtil.GetString(saved, "installer_download_directory", "");
            string legacyDir = null;
            for (int i = 0; i < CustomProfiles.Count; i++)
            {
                if (JsonUtil.GetString(CustomProfiles[i], "mode", "") == "安装器")
                {
                    string d = JsonUtil.GetString(CustomProfiles[i], "directory", "");
                    if (!string.IsNullOrEmpty(d)) { legacyDir = d; break; }
                }
            }
            if (string.IsNullOrEmpty(legacyDir)) legacyDir = RuntimeInfo.DefaultDownloadDirectory();
            InstallerDownloadDirectory = !string.IsNullOrWhiteSpace(sharedDir) ? sharedDir : legacyDir;

            List<Dictionary<string, object>> legacyInstallers = new List<Dictionary<string, object>>();
            for (int i = 0; i < CustomProfiles.Count; i++)
            {
                if (JsonUtil.GetString(CustomProfiles[i], "mode", "") == "安装器")
                {
                    legacyInstallers.Add(CustomProfiles[i]);
                }
            }
            List<object> installerSaved = JsonUtil.GetList(saved, "installer_software");
            InstallerProfiles = InstallerBackend.LoadProfiles(installerSaved, legacyInstallers);

            HashSet<string> migrated = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < InstallerProfiles.Count; i++)
            {
                migrated.Add(InstallerBackend.RepoKey(JsonUtil.GetString(InstallerProfiles[i], "repository", "")));
            }
            PendingLegacyInstallers = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> filteredCustom = new List<Dictionary<string, object>>();
            for (int i = 0; i < CustomProfiles.Count; i++)
            {
                Dictionary<string, object> p = CustomProfiles[i];
                if (JsonUtil.GetString(p, "mode", "") == "安装器")
                {
                    string repo = JsonUtil.GetString(p, "repository", "");
                    if (!string.IsNullOrEmpty(repo) && InstallerMigrated(repo, migrated)) continue;
                    PendingLegacyInstallers.Add(p);
                }
                else
                {
                    p.Remove("pattern");
                    filteredCustom.Add(p);
                }
            }
            CustomProfiles = filteredCustom;
            ProfileStore.Restore(CustomProfiles, InstallerProfiles, IncludePrerelease);
            foreach (Dictionary<string, object> prof in ProjectProfiles.Values)
            {
                prof.Remove("proxy");
                prof.Remove("proxy_enabled");
            }

            ManagerStatusText = "管理器版本：v" + ManagerVersion;
            if (ManagerRelease != null && VersionUtil.HasUpdate(ManagerVersion, ManagerRelease.Tag))
            {
                ManagerStatusText += "  可更新至 " + ManagerRelease.Tag;
            }

            // Build UI
            Grid mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Warm Paper Header Bar (no white card-on-canvas clutter)
            Border headerBar = new Border
            {
                Background = AppTheme.Brush(AppTheme.WindowBgColor),
                BorderBrush = AppTheme.Brush(AppTheme.BorderColor),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(20, 14, 20, 12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel identity = new StackPanel();
            identity.Children.Add(new TextBlock
            {
                Text = "开源软件管理器",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = AppTheme.Brush(AppTheme.TextMainColor)
            });
            _managerStatusLabel = new TextBlock
            {
                Text = ManagerStatusText,
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            identity.Children.Add(_managerStatusLabel);
            Grid.SetColumn(identity, 0);
            header.Children.Add(identity);

            StackPanel tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _proxyStatusLabel = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _proxyPill = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 4, 11, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Child = _proxyStatusLabel
            };
            _mirrorStatusLabel = new TextBlock
            {
                Text = "GitHub 镜像",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.SelectedFgColor),
                VerticalAlignment = VerticalAlignment.Center
            };
            _mirrorPill = new Border
            {
                Background = AppTheme.Brush(AppTheme.SelectedBgColor),
                BorderBrush = AppTheme.Brush(AppTheme.SelectedBorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 4, 11, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Child = _mirrorStatusLabel
            };
            UpdateProxyPillStyle();
            tools.Children.Add(_proxyPill);
            tools.Children.Add(_mirrorPill);

            Button settingsBtn = new Button { Content = "设置", MinWidth = 76 };
            object softStyle = Application.Current != null ? Application.Current.TryFindResource("SoftAccentButton") : null;
            if (softStyle is Style) settingsBtn.Style = (Style)softStyle;
            settingsBtn.Click += delegate { OpenSettings(); };
            tools.Children.Add(settingsBtn);
            Grid.SetColumn(tools, 1);
            header.Children.Add(tools);
            headerBar.Child = header;
            Grid.SetRow(headerBar, 0);
            mainGrid.Children.Add(headerBar);

            // Bottom log panel
            _logPanel = new LogPanelControl(SetLogHeight, LogHeight, AppConfig.DefaultLogLines, text => DesktopActions.Copy(Log, text));
            Log = new OperationLog("管理器", _logPanel.Write, (title, message) => PromptHelper.Error(this, title, message));
            if (workerSettingFailure != null) Log.Report("已恢复默认下载分块数", workerSettingFailure);
            if (resetWarning != null)
            {
                Log.Warn(resetWarning);
                PromptHelper.Warn(this, "配置已重置", resetWarning);
            }
            _logPanel.SetTaskActionHandlers(ToggleActiveTaskPause, StopActiveTask);
            _logPanel.Margin = new Thickness(16, 0, 16, 14);
            Grid.SetRow(_logPanel, 2);
            mainGrid.Children.Add(_logPanel);

            // Notebook
            _notebook = new TabControl { Margin = new Thickness(16, 0, 16, 8) };
            _notebook.SelectionChanged += delegate { RefreshLogTaskControls(); };
            Grid.SetRow(_notebook, 1);
            mainGrid.Children.Add(_notebook);

            _cliPage = new ProjectPage(this, "cli", !string.IsNullOrEmpty(smokeReport));
            _plusPage = new ProjectPage(this, "plus", !string.IsNullOrEmpty(smokeReport));
            var session = new SoftwareTaskSession(_softwareTasks, ProfileStore, Releases, BuildNetworkRoute, () => DownloadWorkers);
            session.CatalogChanged += SaveCatalogs;
            var portableTasks = new PortableTasksViewModel(session, CustomProfiles, Log);
            var installerTasks = new InstallerTasksViewModel(session, InstallerProfiles, Log);
            foreach (var tasks in new SoftwareTasksViewModel[] { portableTasks, installerTasks })
            {
                tasks.DownloadChanged += _logPanel.UpdateDownload;
                tasks.ControlsChanged += RefreshLogTaskControls;
            }
            _portablePage = new PortablePage(this, AppPaths.Root, portableTasks);
            _installerPage = new InstallerPage(this, installerTasks);

            _pages.Add(_cliPage);
            _pages.Add(_plusPage);
            _pages.Add(_portablePage);
            _pages.Add(_installerPage);

            AddTab("cli", "CLIProxyAPI", _cliPage);
            AddTab("plus", "CPA-Manager-Plus", _plusPage);
            AddTab("portable", "免安装软件", _portablePage);
            AddTab("package", "安装向导软件", _installerPage);

            _cliPage.UpdateBadgeChanged += delegate(bool hasUpd) { SetTabDot("cli", hasUpd); };
            _plusPage.UpdateBadgeChanged += delegate(bool hasUpd) { SetTabDot("plus", hasUpd); };
            _cliPage.UpdateBadge();
            _plusPage.UpdateBadge();

            ApplyVisibleTabs();

            Grid rootLayer = new Grid();
            rootLayer.Children.Add(mainGrid);

            StackPanel toastContainer = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 20, 20)
            };
            Panel.SetZIndex(toastContainer, 999);
            rootLayer.Children.Add(toastContainer);

            Content = rootLayer;
            ToastService.Attach(toastContainer);
            Loaded += delegate { ToastService.FlushPending(); };

            // Restore window geometry
            RestoreGeometry();

            _windowSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _windowSaveTimer.Tick += delegate { SaveWindowState(); };

            _managerAutoCheckTimer = new DispatcherTimer();
            _managerAutoCheckTimer.Tick += delegate
            {
                _managerAutoCheckTimer.Stop();
                AutoCheckManagerUpdate();
            };

            if (!string.IsNullOrEmpty(smokeReport))
            {
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
                Opacity = 0;
                DispatcherTimer smokeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                smokeTimer.Tick += delegate { smokeTimer.Stop(); FinishSmokeReport(); };
                smokeTimer.Start();
            }
            else
            {
                if (ProfileStore.HasLegacy) Loaded += delegate { SaveCatalogs(); };
                LocationChanged += delegate { OnWindowChanged(); };
                SizeChanged += delegate { OnWindowChanged(); };
                StateChanged += delegate { OnWindowChanged(); };
                _managerAutoCheckTimer.Interval = TimeSpan.FromMilliseconds(2000);
                _managerAutoCheckTimer.Start();
            }

            base.Closing += OnWindowClosing;
            base.Closed += OnWindowClosed;
        }

        private void AddTab(string key, string title, IManagerPage page)
        {
            StackPanel hdr = new StackPanel { Orientation = Orientation.Horizontal };
            TextBlock tb = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            Ellipse dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = AppTheme.Brush(AppTheme.BadgeDotColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            hdr.Children.Add(tb);
            hdr.Children.Add(dot);

            ScrollViewer scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = page.RootElement
            };

            TabItem item = new TabItem
            {
                Header = hdr,
                Content = scroller
            };
            _tabItems[key] = item;
            _tabHeaders[key] = new TabHeaderPair { TitleText = tb, Dot = dot };
            _tabPages[item] = page;
            _notebook.Items.Add(item);
        }

        private void SetTabDot(string key, bool visible)
        {
            TabHeaderPair pair;
            if (_tabHeaders.TryGetValue(key, out pair))
            {
                pair.Dot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static bool InstallerMigrated(string repository, HashSet<string> migrated)
        {
            try { return migrated.Contains(InstallerBackend.RepoKey(repository)); }
            catch { return false; }
        }

        private void RestoreGeometry()
        {
            double px = SystemParameters.PrimaryScreenWidth / 2.0;
            double py = SystemParameters.PrimaryScreenHeight / 2.0;
            if (WindowStateUtil.ValidWindowState(_windowPreferences))
            {
                px = JsonUtil.GetInt(_windowPreferences, "x", 0) + JsonUtil.GetInt(_windowPreferences, "width", 940) / 2.0;
                py = JsonUtil.GetInt(_windowPreferences, "y", 0) + JsonUtil.GetInt(_windowPreferences, "height", 820) / 2.0;
            }
            double dLeft, dTop, dRight, dBottom;
            RuntimeInfo.MonitorWorkAreaDip(px, py, this, 0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight,
                out dLeft, out dTop, out dRight, out dBottom);
            int left = (int)Math.Round(dLeft);
            int top = (int)Math.Round(dTop);
            int right = (int)Math.Round(dRight);
            int bottom = (int)Math.Round(dBottom);
            _windowPreferences = WindowStateUtil.RestoreWindowState(_windowPreferences, left, top, right, bottom);

            int width = JsonUtil.GetInt(_windowPreferences, "width", 940);
            int height = JsonUtil.GetInt(_windowPreferences, "height", 820);
            Width = width;
            Height = height;
            MinWidth = Math.Min(800, width);
            MinHeight = Math.Min(730, height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = JsonUtil.GetInt(_windowPreferences, "x", left);
            Top = JsonUtil.GetInt(_windowPreferences, "y", top);
            if (string.IsNullOrEmpty(_smokeReport) && JsonUtil.GetBool(_windowPreferences, "maximized", false))
            {
                WindowState = WindowState.Maximized;
            }
        }

        private void CaptureWindowState()
        {
            if (WindowState == WindowState.Normal)
            {
                if (_windowPreferences == null) _windowPreferences = new Dictionary<string, object>(StringComparer.Ordinal);
                _windowPreferences["width"] = (long)Math.Round(ActualWidth > 0 ? ActualWidth : Width);
                _windowPreferences["height"] = (long)Math.Round(ActualHeight > 0 ? ActualHeight : Height);
                _windowPreferences["x"] = (long)Math.Round(Left);
                _windowPreferences["y"] = (long)Math.Round(Top);
                _windowPreferences["maximized"] = false;
            }
            else if (WindowState == WindowState.Maximized)
            {
                if (_windowPreferences == null) _windowPreferences = new Dictionary<string, object>(StringComparer.Ordinal);
                _windowPreferences["maximized"] = true;
            }
        }

        private void OnWindowChanged()
        {
            if (!IsLoaded) return;
            CaptureWindowState();
            _windowSaveTimer.Stop();
            _windowSaveTimer.Start();
        }

        private void SaveWindowState()
        {
            _windowSaveTimer.Stop();
            try { Save(); }
            catch (Exception error) { SetManagerStatus(Log.Report("窗口位置保存失败，关闭时将重试", error)); }
        }

        private void FinishSmokeReport()
        {
            string httpsError = null;
            try
            {
                HttpEngine.ValidateProxy(BuildNetworkRoute().Proxy);
            }
            catch (Exception ex)
            {
                httpsError = ex.Message;
            }

            List<object> tabs = new List<object>();
            for (int i = 0; i < AppConfig.TabKeys.Length; i++)
            {
                string tk = AppConfig.TabKeys[i];
                if (_tabItems[tk].Visibility == Visibility.Visible)
                {
                    tabs.Add(AppConfig.TabTitles[tk]);
                }
            }
            Dictionary<string, object> dirs = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < _pages.Count; i++)
            {
                dirs[_pages[i].PageKey] = _pages[i].TargetDirectory();
            }

            Dictionary<string, object> report = new Dictionary<string, object>(StringComparer.Ordinal);
            report["frozen"] = true;
            report["tabs"] = tabs;
            report["directories"] = dirs;
            report["key_page"] = "plus";
            report["root"] = AppPaths.Root;
            report["manager_version"] = ManagerVersion;
            report["https_ready"] = httpsError == null;
            report["https_error"] = httpsError;
            File.WriteAllText(_smokeReport, JsonUtil.Stringify(report, false), new UTF8Encoding(false));

            _forceCloseNow = true;
            Close();
        }

        private void UpdateProxyPillStyle()
        {
            _proxyStatusLabel.Text = ProxyEnabled ? "代理：已启用" : "代理：直连";
            if (ProxyEnabled)
            {
                _proxyPill.Background = AppTheme.Brush(AppTheme.SelectedBgColor);
                _proxyPill.BorderBrush = AppTheme.Brush(AppTheme.SelectedBorderColor);
                _proxyStatusLabel.Foreground = AppTheme.Brush(AppTheme.SelectedFgColor);
            }
            else
            {
                _proxyPill.Background = AppTheme.Brush(AppTheme.SurfaceWellColor);
                _proxyPill.BorderBrush = AppTheme.Brush(AppTheme.BorderColor);
                _proxyStatusLabel.Foreground = AppTheme.Brush(AppTheme.TextMutedColor);
            }
            if (_mirrorPill != null)
            {
                bool hasMirror = !string.IsNullOrEmpty(GitHubMirror);
                _mirrorPill.Visibility = hasMirror ? Visibility.Visible : Visibility.Collapsed;
                _proxyPill.Margin = new Thickness(0, 0, hasMirror ? 8 : 10, 0);
            }
        }

        public NetworkRoute BuildNetworkRoute()
        {
            return new NetworkRoute(ProxyEnabled ? ProxyUrl.Trim() : "", GitHubMirror, MirrorUseProxy, null);
        }

        private void SavePreference(string context)
        {
            try { Save(); }
            catch (Exception error) { Log.Report(context, error); }
        }

        public void ClearLog()
        {
            _logPanel.Clear();
        }

        public void SetTableRowHeight(int height, bool persist)
        {
            TableRowHeight = AppConfig.ClampRowHeight(height, AppConfig.DefaultRowHeight);
            _portablePage.SetRowHeight(TableRowHeight);
            _installerPage.SetRowHeight(TableRowHeight);
            if (persist) SavePreference("表格行高保存失败");
        }

        public void SetTableHeight(string pageName, int rows)
        {
            if (pageName == "portable") TableHeightPortable = AppConfig.ClampRows(rows, AppConfig.DefaultPortableRows);
            else if (pageName == "installer") TableHeightInstaller = AppConfig.ClampRows(rows, AppConfig.DefaultInstallerRows);
            SavePreference("表格高度保存失败");
        }

        public void SetLogHeight(int lines)
        {
            LogHeight = AppConfig.ClampLogLines(lines, AppConfig.DefaultLogLines);
            _logPanel.ApplyHeight(LogHeight);
            SavePreference("日志高度保存失败");
        }

        public void ApplyVisibleTabs()
        {
            TabItem firstVisible = null;
            int visibleCount = 0;
            for (int i = 0; i < AppConfig.TabKeys.Length; i++)
            {
                string key = AppConfig.TabKeys[i];
                bool vis = VisibleTabs.Contains(key);
                TabItem item = _tabItems[key];
                item.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
                if (vis)
                {
                    visibleCount++;
                    if (firstVisible == null) firstVisible = item;
                }
            }
            _notebook.Tag = visibleCount <= 1 ? "SingleTab" : null;
            TabItem selected = _notebook.SelectedItem as TabItem;
            if (selected == null || selected.Visibility != Visibility.Visible)
            {
                _notebook.SelectedItem = firstVisible;
            }
        }

        public void SetVisibleTabs(List<string> tabs)
        {
            List<string> parsed = AppConfig.ParseVisibleTabs(new List<object>(tabs));
            if (parsed.Count == 0) throw new ArgumentException("至少保留一个功能页面。");
            List<string> old = VisibleTabs;
            VisibleTabs = parsed;
            try
            {
                Save();
            }
            catch
            {
                VisibleTabs = old;
                throw;
            }
            ApplyVisibleTabs();
        }

        public void SetSettings(bool enabled, string url, string downloadDirectory, string downloadWorkersRaw, bool includePrerelease, string githubMirror, bool mirrorUseProxy)
        {
            string mirror = GitHubMirrorUtil.NormalizeMirror(githubMirror ?? "");
            string cleanUrl = (url ?? "").Trim();
            if (enabled)
            {
                if (string.IsNullOrEmpty(cleanUrl)) throw new ArgumentException("启用代理时请填写地址。");
                HttpEngine.ValidateProxy(cleanUrl);
            }
            Dictionary<string, object> oldProxy = ProxySettings;
            string oldDir = InstallerDownloadDirectory;
            int oldWorkers = DownloadWorkers;

            string rawDir = string.IsNullOrWhiteSpace(downloadDirectory) ? RuntimeInfo.DefaultDownloadDirectory() : downloadDirectory.Trim();
            string resolvedDir = System.IO.Path.GetFullPath(rawDir);
            if (File.Exists(resolvedDir)) throw new ArgumentException("下载目录不能是文件，请选择文件夹。");
            int workers = AppConfig.ParseDownloadWorkers(downloadWorkersRaw, oldWorkers);

            Dictionary<string, object> nextProxy = new Dictionary<string, object>(StringComparer.Ordinal);
            nextProxy["enabled"] = enabled;
            nextProxy["url"] = cleanUrl;
            if (!string.IsNullOrEmpty(mirror)) nextProxy["github_mirror"] = mirror;
            if (mirrorUseProxy) nextProxy["mirror_use_proxy"] = true;

            ProxySettings = nextProxy;
            InstallerDownloadDirectory = resolvedDir;
            DownloadWorkers = workers;

            bool preChanged;
            try
            {
                preChanged = Releases.SavePreferences(includePrerelease, ProjectProfiles.Values, CustomProfiles, InstallerProfiles, Save);
            }
            catch
            {
                ProxySettings = oldProxy;
                InstallerDownloadDirectory = oldDir;
                DownloadWorkers = oldWorkers;
                throw;
            }
            UpdateProxyPillStyle();
            if (preChanged)
            {
                if (_managerControl == null)
                {
                    if (_managerCheck != null) _managerCheck.RequestCancel();
                    _managerCheck = null;
                    _managerGeneration++;
                    ManagerBusy = false;
                }
                if (!ProfileStore.Clear()) Log.Warn("部分旧版本缓存无法删除，本次运行将忽略这些文件。");
                _cliPage.ResetRemoteVersion();
                _plusPage.ResetRemoteVersion();
                _portablePage.ResetRemoteVersions();
                _installerPage.ResetRemoteVersions();
                if (!ManagerBusy) SetManagerStatus("管理器版本：v" + ManagerVersion);
                ScheduleNextManagerAutoCheck();
            }
        }

        private void ReportCacheErrors(string errors)
        {
            if (!string.IsNullOrEmpty(errors)) Log.Report("版本缓存写入失败，配置仍可保存", new OperationFailure(FailureKind.Storage, errors));
        }

        private async void SaveCatalogs()
        {
            if (!string.IsNullOrEmpty(_smokeReport)) return;
            if (_cacheWriting)
            {
                _cacheWriteRequested = true;
                return;
            }
            _cacheWriting = true;
            try
            {
                do
                {
                    _cacheWriteRequested = false;
                    string errors = await WorkScheduler.Operations.Run(() => ProfileStore.Flush());
                    if (!IsLoaded) return;
                    ReportCacheErrors(errors);
                    if (ProfileStore.FinishMigration()) Save();
                } while (_cacheWriteRequested && ProfileStore.IsDirty);
            }
            catch (Exception error) { Log.Report("保存版本缓存或迁移配置失败", error); }
            finally
            {
                _cacheWriting = false;
                CloseWhenIdle();
            }
        }

        public void Save()
        {
            if (!string.IsNullOrEmpty(_smokeReport)) return;
            Dictionary<string, object> rootObj = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, object>> kv in ProjectProfiles)
            {
                rootObj[kv.Key] = kv.Value;
            }
            rootObj["proxy_settings"] = ProxySettings;
            Releases.WriteTo(rootObj);

            List<object> tabsObj = new List<object>(VisibleTabs.Count);
            for (int i = 0; i < VisibleTabs.Count; i++) tabsObj.Add(VisibleTabs[i]);
            rootObj["visible_tabs"] = tabsObj;

            rootObj["download_workers"] = (long)DownloadWorkers;
            rootObj["table_height_portable"] = (long)TableHeightPortable;
            rootObj["table_height_installer"] = (long)TableHeightInstaller;
            rootObj["table_row_height"] = (long)TableRowHeight;
            rootObj["log_height"] = (long)LogHeight;

            ProfileStore.WriteTo(rootObj, CustomProfiles, PendingLegacyInstallers, InstallerProfiles, IncludePrerelease);

            rootObj["installer_download_directory"] = InstallerDownloadDirectory;
            rootObj["window"] = _windowPreferences;

            if (JsonUtil.JsonEquals(rootObj, _savedSettings)) return;
            SettingsStore.WriteSettings(_settingsFile, JsonUtil.Stringify(rootObj, true));
            _savedSettings = (Dictionary<string, object>)JsonUtil.DeepClone(rootObj);
        }

        private void OpenSettings()
        {
            if (_settingsWindow != null && _settingsWindow.IsVisible)
            {
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += delegate { _settingsWindow = null; };
            _settingsWindow.ShowDialog();
        }

        private void SetManagerStatus(string text)
        {
            ManagerStatusText = text ?? "";
            _managerStatusLabel.Text = ManagerStatusText;
            if (_settingsWindow != null) _settingsWindow.RefreshManagerControls();
        }

        private static double UnixNow()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private bool ManagerCheckDue()
        {
            if (!ManagerLastCheck.HasValue) return true;
            double elapsed = UnixNow() - ManagerLastCheck.Value;
            return elapsed >= ManagerCheckIntervalSeconds || elapsed < -86400.0;
        }

        private void AutoCheckManagerUpdate()
        {
            if (_closingInProgress || ManagerBusy) return;
            if (ManagerCheckDue()) CheckManagerUpdate();
            else ScheduleNextManagerAutoCheck();
        }

        private void ScheduleNextManagerAutoCheck()
        {
            if (_closingInProgress) return;
            _managerAutoCheckTimer.Stop();
            double delaySec;
            if (!ManagerLastCheck.HasValue || ManagerCheckDue()) delaySec = 2.0;
            else
            {
                double remaining = Math.Max(1.0, ManagerCheckIntervalSeconds - (UnixNow() - ManagerLastCheck.Value));
                delaySec = Math.Min(remaining, 300.0);
            }
            _managerAutoCheckTimer.Interval = TimeSpan.FromSeconds(delaySec);
            _managerAutoCheckTimer.Start();
        }

        public void CheckManagerUpdate()
        {
            if (ManagerBusy || _closingInProgress) return;
            _managerAutoCheckTimer.Stop();
            ManagerBusy = true;
            ManagerProgressValue = null;
            SetManagerStatus("管理器 v" + ManagerVersion + "：正在检查更新…");
            NetworkRoute route = BuildNetworkRoute();
            bool prerelease = IncludePrerelease;
            int gen = ++_managerGeneration;

            DownloadControl control = new DownloadControl();
            _managerCheck = control;
            WorkScheduler.Operations.Run(delegate
            {
                ManagerReleaseInfo rel = ManagerUpdateBackend.LatestRelease(route.WithControl(control), prerelease);
                control.CheckCancel();
                _managerEvents.Enqueue(new ManagerEvent { Kind = ManagerEventKind.Release, Generation = gen, Release = rel });
            }, error => ReportManagerFailure(gen, error), control.Dispose);
        }

        private void ReportManagerFailure(int generation, OperationFailure failure)
        {
            _managerEvents.Enqueue(new ManagerEvent
            {
                Generation = generation,
                Kind = failure.IsCancelled ? ManagerEventKind.Cancelled : ManagerEventKind.Error,
                Failure = failure
            });
        }

        public void InstallManagerUpdate(Window dialogParent)
        {
            if (ManagerBusy || ManagerRelease == null || _closingInProgress) return;
            ManagerReleaseInfo rel = ManagerRelease;
            Window owner = dialogParent ?? this;
            if (HasPageWork())
            {
                PromptHelper.Info(owner, "操作进行中", "请等待项目操作完成后更新管理器。");
                return;
            }
            if (!PromptHelper.Confirm(owner, "更新管理器",
                string.Format(CultureInfo.InvariantCulture,
                    "更新到 {0}？\n下载校验后管理器将自动关闭并重启。配置和两个项目的服务保持不变。\n\n是否立即开始异步下载并更新？",
                    rel.Tag), false))
            {
                return;
            }
            if (_closingInProgress || ManagerBusy || !ReferenceEquals(rel, ManagerRelease)) return;
            ManagerBusy = true;
            ManagerProgressValue = null;
            if (_settingsWindow != null) _settingsWindow.RefreshManagerControls();

            NetworkRoute route = BuildNetworkRoute();
            int workers = DownloadWorkers;
            int gen = ++_managerGeneration;
            DownloadControl control = new DownloadControl();
            _managerControl = control;

            WorkScheduler.Operations.Run(delegate
            {
                string stage = ManagerUpdateBackend.PrepareUpdate(AppPaths.Root, rel, route,
                    delegate(double? percent, string text)
                    {
                        _managerEvents.Enqueue(new ManagerEvent { Kind = ManagerEventKind.Progress, Generation = gen, Progress = percent, Text = text });
                    }, workers, control);
                _managerEvents.Enqueue(new ManagerEvent { Kind = ManagerEventKind.Ready, Generation = gen, Stage = stage });
            }, error => ReportManagerFailure(gen, error));
        }

        private IManagerPage ActiveTaskControlPage()
        {
            TabItem selected = _notebook != null ? (_notebook.SelectedItem as TabItem) : null;
            IManagerPage currentPage;
            if (selected != null && _tabPages.TryGetValue(selected, out currentPage) &&
                currentPage != null && (currentPage.CanCancel || currentPage.CanPause))
            {
                return currentPage;
            }
            for (int i = 0; i < _pages.Count; i++)
            {
                if (_pages[i].CanCancel || _pages[i].CanPause)
                {
                    return _pages[i];
                }
            }
            return null;
        }

        internal void PostTaskEvents(Action drain)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                drain();
                if (IsLoaded) RefreshLogTaskControls();
                CloseWhenIdle();
            }));
        }

        public void RefreshLogTaskControls()
        {
            if (_logPanel == null) return;
            IManagerPage page = ActiveTaskControlPage();
            if (page == null)
            {
                _logPanel.UpdateTaskControls(false, false, false);
            }
            else
            {
                _logPanel.UpdateTaskControls(page.CanPause, page.IsPaused, page.CanCancel);
            }
        }

        private void ToggleActiveTaskPause()
        {
            IManagerPage page = ActiveTaskControlPage();
            if (page != null && page.CanPause)
            {
                page.TogglePause();
                RefreshLogTaskControls();
            }
        }

        private void StopActiveTask()
        {
            IManagerPage page = ActiveTaskControlPage();
            if (page != null && page.CanCancel)
            {
                page.RequestStop();
                RefreshLogTaskControls();
            }
        }

        private void HandleManagerEvent(ManagerEvent ev)
        {
            if (ev.Generation != _managerGeneration) return;
            if (ev.Kind == ManagerEventKind.Progress)
            {
                ManagerProgressValue = ev.Progress;
                SetManagerStatus(ev.Text);
                return;
            }
            ManagerBusy = false;
            _managerCheck = null;
            if (_managerControl != null)
            {
                try { _managerControl.Dispose(); } catch { }
                _managerControl = null;
            }
            if (ev.Kind == ManagerEventKind.Release)
            {
                Releases.ManagerRelease = ev.Release;
                Releases.ManagerLastCheck = UnixNow();
                bool avail = VersionUtil.HasUpdate(ManagerVersion, ev.Release.Tag);
                ManagerProgressValue = 0;
                SetManagerStatus("管理器版本：v" + ManagerVersion + (avail ? ("  可更新至 " + ev.Release.Tag) : ""));
                SavePreference("管理器版本信息保存失败");
                ScheduleNextManagerAutoCheck();
            }
            else if (ev.Kind == ManagerEventKind.Cancelled)
            {
                ManagerProgressValue = 0;
                SetManagerStatus(Log.Report("管理器更新已取消", ev.Failure));
            }
            else if (ev.Kind == ManagerEventKind.Error)
            {
                Releases.ManagerLastCheck = UnixNow();
                ManagerProgressValue = 0;
                SetManagerStatus(Log.Report("管理器更新失败", ev.Failure));
                SavePreference("管理器检查时间保存失败");
                ScheduleNextManagerAutoCheck();
            }
            else if (ev.Kind == ManagerEventKind.Ready)
            {
                ManagerProgressValue = 100;
                try
                {
                    if (HasPageWork())
                    {
                        throw new InvalidOperationException("项目操作正在进行，请完成后重新更新管理器。");
                    }
                    if (_settingsWindow != null && !_settingsWindow.CloseWithCheck(true))
                    {
                        ManagerProgressValue = 0;
                        SetManagerStatus("设置尚未保存，请处理后重试。");
                        return;
                    }
                    for (int i = 0; i < _pages.Count; i++)
                    {
                        if (_pages[i].Persist(false)) continue;
                        ManagerProgressValue = 0;
                        SetManagerStatus("设置保存失败，已取消更新。");
                        return;
                    }
                    ManagerUpdateBackend.LaunchUpdate(AppPaths.ExecutablePath, ev.Stage);
                    _forceCloseNow = true;
                    Close();
                    return;
                }
                catch (Exception ex)
                {
                    ManagerProgressValue = 0;
                    SetManagerStatus(Log.Report("管理器更新失败", ex));
                }
            }
            if (_settingsWindow != null) _settingsWindow.RefreshManagerControls();
        }

        private bool HasPageWork()
        {
            foreach (IManagerPage page in _pages)
            {
                if (page.Busy || page.Checking || page.PendingDownloads) return true;
            }
            return false;
        }

        private void CloseWhenIdle()
        {
            if (!_closingInProgress || ManagerBusy || _cacheWriting || HasPageWork()) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                if (_closingInProgress && IsLoaded) Close();
            }));
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_forceCloseNow) return;
            _managerAutoCheckTimer.Stop();
            if (ManagerBusy || _cacheWriting || HasPageWork())
            {
                e.Cancel = true;
                if (!_closingInProgress)
                {
                    _closingInProgress = true;
                    if (_managerCheck != null) _managerCheck.RequestCancel();
                    if (_managerControl != null) { try { _managerControl.RequestCancel(); } catch { } }
                    for (int i = 0; i < _pages.Count; i++) _pages[i].RequestStop();
                    SetManagerStatus("正在停止下载；文件写入完成后自动退出…");
                    CloseWhenIdle();
                }
                return;
            }

            _closingInProgress = false;
            _windowSaveTimer.Stop();
            if (ProfileStore.IsDirty) ReportCacheErrors(ProfileStore.Flush());
            CaptureWindowState();
            if (_settingsWindow != null && !_settingsWindow.CloseWithCheck(true))
            {
                e.Cancel = true;
                ScheduleNextManagerAutoCheck();
                return;
            }
            for (int i = 0; i < _pages.Count; i++)
            {
                if (!_pages[i].Persist(false))
                {
                    e.Cancel = true;
                    ScheduleNextManagerAutoCheck();
                    return;
                }
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            try { _windowSaveTimer.Stop(); } catch { }
            _managerEvents.Dispose();
            try { _managerAutoCheckTimer.Stop(); } catch { }
            if (_managerControl != null) { try { _managerControl.Dispose(); } catch { } _managerControl = null; }
            for (int i = 0; i < _pages.Count; i++)
            {
                try { _pages[i].DisposeResources(); } catch { }
            }
            ToastService.Detach();
            if (string.IsNullOrEmpty(_smokeReport) && ProfileStore.IsDirty) ReportCacheErrors(ProfileStore.Flush());
        }
    }
}
