using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class MainWindow : Window
    {
        private sealed class ManagerEvent
        {
            public string Kind;
            public int Generation;
            public double? Progress;
            public string Text;
            public string[] Release;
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
        private readonly ReleaseCache _releaseCache;
        private readonly SoftwareTasks _softwareTasks = new SoftwareTasks(4);
        private readonly ConcurrentQueue<ManagerEvent> _managerEvents = new ConcurrentQueue<ManagerEvent>();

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
        private readonly DispatcherTimer _managerPollTimer;
        private readonly DispatcherTimer _managerAutoCheckTimer;
        private readonly DispatcherTimer _closeWaitTimer;

        private Dictionary<string, object> _windowPreferences;
        private string _savedPayload;
        private SettingsWindow _settingsWindow;
        private int _managerGeneration;
        private DownloadControl _managerControl;
        private bool _closingInProgress;
        private bool _forceCloseNow;

        public string ManagerVersion { get; private set; }
        public Dictionary<string, Dictionary<string, object>> ProjectProfiles { get; private set; }
        public Dictionary<string, object> ProxySettings { get; private set; }
        public bool IncludePrerelease { get; private set; }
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
        public double? ManagerLastCheck { get; private set; }
        public string[] ManagerRelease { get; private set; }
        public bool ManagerBusy { get; private set; }
        public double? ManagerProgressValue { get; private set; }
        public string ManagerStatusText { get; private set; }
        public bool IsClosing { get { return _closingInProgress; } }

        public ReleaseCache SharedReleaseCache { get { return _releaseCache; } }
        public void UpdateSoftwareDownload(SoftwareJob job, string ev, object value, string name)
        {
            _logPanel.UpdateDownload(job, ev, value, name);
        }

        public SoftwareTasks SharedTasks { get { return _softwareTasks; } }
        public bool ProxyEnabled { get { return JsonUtil.GetBool(ProxySettings, "enabled", false); } }
        public string ProxyUrl { get { return JsonUtil.GetString(ProxySettings, "url", ""); } }
        public string GitHubMirror { get { return JsonUtil.GetString(ProxySettings, "github_mirror", ""); } }
        public bool MirrorUseProxy { get { return JsonUtil.GetBool(ProxySettings, "mirror_use_proxy", false); } }

        public MainWindow(string smokeReport)
        {
            _smokeReport = smokeReport;
            ManagerVersion = AppVersion.CurrentVersion();
            string adminSuffix = Elevation.IsElevated() ? "（管理员启动）" : "";
            Title = "开源软件管理器 v" + ManagerVersion + adminSuffix;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            ImageSource icon = AppPaths.LoadEmbeddedIcon();
            if (icon != null) Icon = icon;

            _settingsFile = System.IO.Path.Combine(AppPaths.Root, SettingsStore.SettingsFilename);
            _releaseCache = new ReleaseCache(System.IO.Path.Combine(AppPaths.Root, ".release-cache"));
            ProjectProfiles = AppConfig.DefaultProfiles(AppPaths.Root);

            Dictionary<string, object> saved;
            try
            {
                saved = SettingsStore.ReadSettings(
                    _settingsFile,
                    string.IsNullOrEmpty(smokeReport),
                    System.IO.Path.Combine(AppPaths.Root, SettingsStore.LegacySettingsFilename),
                    delegate(string backup)
                    {
                        PromptHelper.Warn(null, "配置已重置",
                            "旧配置无法解密（可能重装过系统或更换了 Windows 用户），已备份为：\n" + backup + "\n\n将使用默认配置启动。");
                    });
            }
            catch (Exception ex)
            {
                PromptHelper.Error(null, "配置读取失败", ex.Message);
                throw;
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
            IncludePrerelease = JsonUtil.GetBool(saved, "include_prerelease", false);
            List<string> parsedTabs = AppConfig.ParseVisibleTabs(saved.ContainsKey("visible_tabs") ? saved["visible_tabs"] : null);
            VisibleTabs = parsedTabs.Count > 0 ? parsedTabs : new List<string>(AppConfig.TabKeys);
            _windowPreferences = JsonUtil.GetDict(saved, "window");

            object savedWorkersObj;
            saved.TryGetValue("download_workers", out savedWorkersObj);
            try { DownloadWorkers = AppConfig.ParseDownloadWorkers(savedWorkersObj, DownloadEngine.DefaultWorkers); }
            catch { DownloadWorkers = DownloadEngine.DefaultWorkers; }

            TableHeightPortable = AppConfig.ClampRows(saved.ContainsKey("table_height_portable") ? saved["table_height_portable"] : null, AppConfig.DefaultPortableRows);
            TableHeightInstaller = AppConfig.ClampRows(saved.ContainsKey("table_height_installer") ? saved["table_height_installer"] : null, AppConfig.DefaultInstallerRows);
            TableRowHeight = AppConfig.ClampRowHeight(saved.ContainsKey("table_row_height") ? saved["table_row_height"] : null, AppConfig.DefaultRowHeight);
            LogHeight = AppConfig.ClampLogLines(saved.ContainsKey("log_height") ? saved["log_height"] : null, AppConfig.DefaultLogLines);

            CustomProfiles = new List<Dictionary<string, object>>();
            List<object> rawCustom = JsonUtil.GetList(saved, "custom_software");
            if (rawCustom != null)
            {
                for (int i = 0; i < rawCustom.Count; i++)
                {
                    Dictionary<string, object> p = rawCustom[i] as Dictionary<string, object>;
                    if (p == null || !(p.ContainsKey("name") && p["name"] is string)) continue;
                    bool ok = true;
                    string[] strKeys = new string[] { "repository", "directory", "mode", "preserve" };
                    for (int k = 0; k < strKeys.Length; k++)
                    {
                        object v;
                        if (p.TryGetValue(strKeys[k], out v) && !(v is string)) { ok = false; break; }
                    }
                    if (ok) CustomProfiles.Add((Dictionary<string, object>)JsonUtil.DeepClone(p));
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
            foreach (Dictionary<string, object> prof in ProjectProfiles.Values)
            {
                prof.Remove("proxy");
                prof.Remove("proxy_enabled");
            }

            ManagerLastCheck = JsonUtil.GetDouble(saved, "manager_last_check");
            List<object> cachedRel = JsonUtil.GetList(saved, "manager_release");
            if (cachedRel != null && cachedRel.Count >= 3 && cachedRel[0] is string && cachedRel[1] is string && cachedRel[2] is string)
            {
                ManagerRelease = new string[] { (string)cachedRel[0], (string)cachedRel[1], (string)cachedRel[2] };
            }
            ManagerStatusText = "管理器版本：v" + ManagerVersion;
            if (ManagerRelease != null && VersionUtil.HasUpdate(ManagerVersion, ManagerRelease[0]))
            {
                ManagerStatusText += "  可更新至 " + ManagerRelease[0];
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
            _logPanel = new LogPanelControl(SetLogHeight, LogHeight, AppConfig.DefaultLogLines);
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
            _portablePage = new PortablePage(this, AppPaths.Root);
            _installerPage = new InstallerPage(this);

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

            _managerPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _managerPollTimer.Tick += delegate { PollManagerUpdate(); };
            _managerPollTimer.Start();

            _managerAutoCheckTimer = new DispatcherTimer();
            _managerAutoCheckTimer.Tick += delegate
            {
                _managerAutoCheckTimer.Stop();
                AutoCheckManagerUpdate();
            };

            _closeWaitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _closeWaitTimer.Tick += delegate { _closeWaitTimer.Stop(); Close(); };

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
            catch { SetManagerStatus("窗口位置保存失败，关闭时将重试。"); }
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

        public void WriteLog(string text)
        {
            _logPanel.Write(text);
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
            if (persist)
            {
                try { Save(); } catch { }
            }
        }

        public void SetTableHeight(string pageName, int rows)
        {
            if (pageName == "portable") TableHeightPortable = AppConfig.ClampRows(rows, AppConfig.DefaultPortableRows);
            else if (pageName == "installer") TableHeightInstaller = AppConfig.ClampRows(rows, AppConfig.DefaultInstallerRows);
            try { Save(); } catch { }
        }

        public void SetLogHeight(int lines)
        {
            LogHeight = AppConfig.ClampLogLines(lines, AppConfig.DefaultLogLines);
            _logPanel.ApplyHeight(LogHeight);
            try { Save(); } catch { }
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
            bool oldPre = IncludePrerelease;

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

            bool preChanged = includePrerelease != oldPre;
            Dictionary<string, Dictionary<string, object>> oldProjectChecks = null;
            string[] oldManagerRelease = ManagerRelease;
            double? oldManagerCheck = ManagerLastCheck;
            if (preChanged)
            {
                ManagerRelease = null;
                ManagerLastCheck = null;
                oldProjectChecks = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, Dictionary<string, object>> kv in ProjectProfiles)
                {
                    Dictionary<string, object> checksMap = JsonUtil.GetDict(kv.Value, "checks");
                    if (checksMap != null)
                    {
                        oldProjectChecks[kv.Key] = (Dictionary<string, object>)JsonUtil.DeepClone(checksMap);
                        kv.Value.Remove("checks");
                    }
                }
            }
            IncludePrerelease = includePrerelease;

            try
            {
                Save();
            }
            catch
            {
                ProxySettings = oldProxy;
                InstallerDownloadDirectory = oldDir;
                DownloadWorkers = oldWorkers;
                IncludePrerelease = oldPre;
                if (preChanged)
                {
                    ManagerRelease = oldManagerRelease;
                    ManagerLastCheck = oldManagerCheck;
                    if (oldProjectChecks != null)
                    {
                        foreach (KeyValuePair<string, Dictionary<string, object>> kv in oldProjectChecks)
                        {
                            ProjectProfiles[kv.Key]["checks"] = kv.Value;
                        }
                    }
                }
                throw;
            }
            if (preChanged)
            {
                _releaseCache.Clear();
                GitHubBackend.ClearCatalogCache(null);
                _portablePage.ClearRowCatalogs();
            }
            UpdateProxyPillStyle();
            if (preChanged)
            {
                SetManagerStatus("管理器版本：v" + ManagerVersion);
                ScheduleNextManagerAutoCheck();
            }
        }

        public void Save()
        {
            _releaseCache.Flush();
            Dictionary<string, object> rootObj = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, object>> kv in ProjectProfiles)
            {
                rootObj[kv.Key] = kv.Value;
            }
            rootObj["proxy_settings"] = ProxySettings;
            rootObj["include_prerelease"] = IncludePrerelease;

            List<object> tabsObj = new List<object>(VisibleTabs.Count);
            for (int i = 0; i < VisibleTabs.Count; i++) tabsObj.Add(VisibleTabs[i]);
            rootObj["visible_tabs"] = tabsObj;

            rootObj["download_workers"] = (long)DownloadWorkers;
            rootObj["table_height_portable"] = (long)TableHeightPortable;
            rootObj["table_height_installer"] = (long)TableHeightInstaller;
            rootObj["table_row_height"] = (long)TableRowHeight;
            rootObj["log_height"] = (long)LogHeight;

            List<object> customObj = new List<object>();
            for (int i = 0; i < CustomProfiles.Count; i++)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in CustomProfiles[i])
                {
                    if (kv.Key != "release_catalog") copy[kv.Key] = kv.Value;
                }
                customObj.Add(copy);
            }
            for (int i = 0; i < PendingLegacyInstallers.Count; i++) customObj.Add(PendingLegacyInstallers[i]);
            rootObj["custom_software"] = customObj;

            List<object> instObj = new List<object>(InstallerProfiles.Count);
            for (int i = 0; i < InstallerProfiles.Count; i++) instObj.Add(InstallerProfiles[i]);
            rootObj["installer_software"] = instObj;

            rootObj["installer_download_directory"] = InstallerDownloadDirectory;
            rootObj["window"] = _windowPreferences;
            rootObj["manager_last_check"] = ManagerLastCheck.HasValue ? (object)ManagerLastCheck.Value : null;
            if (ManagerRelease != null)
            {
                rootObj["manager_release"] = new List<object> { ManagerRelease[0], ManagerRelease[1], ManagerRelease[2] };
            }
            else
            {
                rootObj["manager_release"] = null;
            }

            string payload = JsonUtil.Stringify(rootObj, true);
            if (payload == _savedPayload) return;
            SettingsStore.WriteSettings(_settingsFile, payload);
            _savedPayload = payload;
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

            Thread t = new Thread(delegate()
            {
                try
                {
                    string[] rel = ManagerUpdateBackend.LatestRelease(route, prerelease);
                    _managerEvents.Enqueue(new ManagerEvent { Kind = "release", Generation = gen, Release = rel });
                }
                catch (Exception ex)
                {
                    _managerEvents.Enqueue(new ManagerEvent { Kind = "error", Generation = gen, Text = ex.Message });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void InstallManagerUpdate(Window dialogParent)
        {
            if (ManagerBusy || ManagerRelease == null || _closingInProgress) return;
            Window owner = dialogParent ?? this;
            for (int i = 0; i < _pages.Count; i++)
            {
                if (_pages[i].Busy || _pages[i].Checking || _pages[i].PendingDownloads)
                {
                    PromptHelper.Info(owner, "操作进行中", "请等待项目操作完成后更新管理器。");
                    return;
                }
            }
            if (!PromptHelper.Confirm(owner, "更新管理器",
                string.Format(CultureInfo.InvariantCulture,
                    "更新到 {0}？\n下载校验后管理器将自动关闭并重启。配置和两个项目的服务保持不变。\n\n是否立即开始异步下载并更新？",
                    ManagerRelease[0]), false))
            {
                return;
            }
            ManagerBusy = true;
            ManagerProgressValue = null;
            if (_settingsWindow != null) _settingsWindow.RefreshManagerControls();

            string[] rel = ManagerRelease;
            NetworkRoute route = BuildNetworkRoute();
            int workers = DownloadWorkers;
            int gen = ++_managerGeneration;
            DownloadControl oldControl = _managerControl;
            if (oldControl != null) { try { oldControl.Dispose(); } catch { } }
            DownloadControl control = new DownloadControl();
            _managerControl = control;

            Thread t = new Thread(delegate()
            {
                try
                {
                    string stage = ManagerUpdateBackend.PrepareUpdate(AppPaths.Root, rel, route,
                        delegate(double? p, string txt)
                        {
                            _managerEvents.Enqueue(new ManagerEvent { Kind = "progress", Generation = gen, Progress = p, Text = txt });
                        }, workers, control);
                    _managerEvents.Enqueue(new ManagerEvent { Kind = "ready", Generation = gen, Stage = stage });
                }
                catch (DownloadCancelled)
                {
                    _managerEvents.Enqueue(new ManagerEvent { Kind = "cancelled", Generation = gen });
                }
                catch (Exception ex)
                {
                    _managerEvents.Enqueue(new ManagerEvent { Kind = "error", Generation = gen, Text = ex.Message });
                }
            });
            t.IsBackground = true;
            t.Start();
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

        private void PollManagerUpdate()
        {
            _softwareTasks.Drain();
            RefreshLogTaskControls();
            ManagerEvent ev;
            while (_managerEvents.TryDequeue(out ev))
            {
                if (ev.Generation != _managerGeneration) continue;
                if (ev.Kind == "progress")
                {
                    ManagerProgressValue = ev.Progress;
                    SetManagerStatus(ev.Text);
                    continue;
                }
                ManagerBusy = false;
                if (_managerControl != null)
                {
                    try { _managerControl.Dispose(); } catch { }
                    _managerControl = null;
                }
                if (ev.Kind == "release")
                {
                    ManagerRelease = ev.Release;
                    ManagerLastCheck = UnixNow();
                    bool avail = VersionUtil.HasUpdate(ManagerVersion, ev.Release[0]);
                    ManagerProgressValue = 0;
                    SetManagerStatus("管理器版本：v" + ManagerVersion + (avail ? ("  可更新至 " + ev.Release[0]) : ""));
                    try { Save(); } catch { }
                    ScheduleNextManagerAutoCheck();
                }
                else if (ev.Kind == "cancelled")
                {
                    ManagerProgressValue = 0;
                    SetManagerStatus("管理器更新已取消。");
                }
                else if (ev.Kind == "error")
                {
                    ManagerLastCheck = UnixNow();
                    ManagerProgressValue = 0;
                    SetManagerStatus("管理器更新失败：" + ev.Text);
                    try { Save(); } catch { }
                    ScheduleNextManagerAutoCheck();
                }
                else if (ev.Kind == "ready")
                {
                    ManagerProgressValue = 100;
                    try
                    {
                        for (int i = 0; i < _pages.Count; i++)
                        {
                            if (_pages[i].Busy || _pages[i].Checking || _pages[i].PendingDownloads)
                            {
                                throw new InvalidOperationException("项目操作正在进行，请完成后重新更新管理器。");
                            }
                        }
                        if (_settingsWindow != null && !_settingsWindow.CloseWithCheck(true))
                        {
                            throw new InvalidOperationException("设置尚未保存，请处理后重试。");
                        }
                        for (int i = 0; i < _pages.Count; i++)
                        {
                            if (!_pages[i].Persist(false)) throw new InvalidOperationException("设置保存失败，已取消更新。");
                        }
                        ManagerUpdateBackend.LaunchUpdate(AppPaths.ExecutablePath, ev.Stage);
                        _forceCloseNow = true;
                        Close();
                        return;
                    }
                    catch (Exception ex)
                    {
                        ManagerProgressValue = 0;
                        SetManagerStatus("管理器更新失败：" + ex.Message);
                    }
                }
                if (_settingsWindow != null) _settingsWindow.RefreshManagerControls();
            }
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_forceCloseNow) return;
            _managerAutoCheckTimer.Stop();

            bool anyBusy = ManagerBusy;
            if (!anyBusy)
            {
                for (int i = 0; i < _pages.Count; i++)
                {
                    if (_pages[i].Busy || _pages[i].Checking || _pages[i].PendingDownloads)
                    {
                        anyBusy = true;
                        break;
                    }
                }
            }
            if (anyBusy)
            {
                e.Cancel = true;
                if (!_closingInProgress)
                {
                    _closingInProgress = true;
                    if (_managerControl != null) { try { _managerControl.RequestCancel(); } catch { } }
                    for (int i = 0; i < _pages.Count; i++) _pages[i].RequestStop();
                    SetManagerStatus("正在停止下载；文件写入完成后自动退出…");
                }
                _closeWaitTimer.Start();
                return;
            }

            _closingInProgress = false;
            _windowSaveTimer.Stop();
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
            try { _managerPollTimer.Stop(); } catch { }
            try { _managerAutoCheckTimer.Stop(); } catch { }
            try { _closeWaitTimer.Stop(); } catch { }
            if (_managerControl != null) { try { _managerControl.Dispose(); } catch { } _managerControl = null; }
            for (int i = 0; i < _pages.Count; i++)
            {
                try { _pages[i].DisposeResources(); } catch { }
            }
            ToastService.Detach();
            try { _releaseCache.Flush(); } catch { }
        }
    }
}
