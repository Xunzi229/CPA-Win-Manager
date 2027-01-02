using System;
using System.Collections.Generic;
using System.Windows.Data;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class MainWindow : Window
    {
        private readonly ManagerSettings _settings;
        private readonly WindowInteractions _windows;
        private readonly ManagerLifecycle _lifecycle;
        private readonly PageNavigator _pages;
        private readonly string _smokeReport;
        private readonly SoftwareTasks _softwareTasks;

        private readonly Border _proxyPill;
        private readonly TextBlock _proxyStatusLabel;
        private readonly Border _mirrorPill;
        private readonly TextBlock _mirrorStatusLabel;
        private readonly LogPanelControl _logPanel;
        private readonly DispatcherTimer _windowSaveTimer;

        private readonly string _managerVersion = AppVersion.CurrentVersion();
        public bool IsClosing { get { return _lifecycle.IsClosing; } }

        internal OperationLog Log { get; private set; }

        public SoftwareTasks SharedTasks { get { return _softwareTasks; } }

        public MainWindow(string smokeReport)
        {
            _smokeReport = smokeReport;
            string adminSuffix = Elevation.IsElevated() ? "（管理员启动）" : "";
            Title = SingleInstance.WindowTitle + " v" + _managerVersion + adminSuffix;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            ImageSource icon = AppPaths.LoadEmbeddedIcon();
            if (icon != null) Icon = icon;

            _settings = new ManagerSettings(AppPaths.Root, !string.IsNullOrEmpty(smokeReport));
            _settings.PreferencesChanged += OnPreferencesChanged;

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
                Text = SingleInstance.WindowTitle,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = AppTheme.Brush(AppTheme.TextMainColor)
            });
            var managerStatusLabel = new TextBlock
            {
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            identity.Children.Add(managerStatusLabel);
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
            settingsBtn.Click += delegate { if (!IsClosing) _windows.ShowSettings(_lifecycle.Update); };
            tools.Children.Add(settingsBtn);
            Grid.SetColumn(tools, 1);
            header.Children.Add(tools);
            headerBar.Child = header;
            Grid.SetRow(headerBar, 0);
            mainGrid.Children.Add(headerBar);

            // Bottom log panel
            _logPanel = new LogPanelControl(SetLogHeight, _settings.LogHeight, AppConfig.DefaultLogLines, text => DesktopActions.Copy(Log, text));
            Log = new OperationLog("管理器", _logPanel.Write, (title, message) => PromptHelper.Error(this, title, message));
            _windows = new WindowInteractions(this, _settings, Log);
            _pages = new PageNavigator(_settings, _logPanel, Log);
            _lifecycle = new ManagerLifecycle(this, _settings, _windows, _pages, Log, CaptureForClose, !string.IsNullOrEmpty(smokeReport));
            managerStatusLabel.SetBinding(TextBlock.TextProperty, new Binding("Status") { Source = _lifecycle.Update });
            if (_settings.WorkerSettingFailure != null) Log.Report("已恢复默认下载分块数", _settings.WorkerSettingFailure);
            if (_settings.ResetWarning != null)
            {
                Log.Warn(_settings.ResetWarning);
                PromptHelper.Warn(this, "配置已重置", _settings.ResetWarning);
            }
            _logPanel.Margin = new Thickness(16, 0, 16, 14);
            Grid.SetRow(_logPanel, 2);
            mainGrid.Children.Add(_logPanel);

            Grid.SetRow(_pages.Tabs, 1);
            mainGrid.Children.Add(_pages.Tabs);
            _softwareTasks = new SoftwareTasks(4, _lifecycle.PostTaskEvents);
            var center = new TaskCenterViewModel(() => _lifecycle.Blocked);
            RegisterPages(center);
            TaskCenterPanel taskPanel = null;
            Action toggleCenter = delegate
            {
                bool open = taskPanel.Visibility != Visibility.Visible;
                _pages.Tabs.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                taskPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                _logPanel.ShowCenter(open);
            };
            taskPanel = new TaskCenterPanel(center, toggleCenter) { Visibility = Visibility.Collapsed };
            Grid.SetRow(taskPanel, 1);
            mainGrid.Children.Add(taskPanel);
            _logPanel.AttachCenter(center, toggleCenter);
            PreviewKeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key != System.Windows.Input.Key.Escape || !taskPanel.IsVisible) return;
                toggleCenter();
                e.Handled = true;
            };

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

            if (!string.IsNullOrEmpty(smokeReport))
            {
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
                Opacity = 0;
                DispatcherTimer smokeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                smokeTimer.Tick += delegate { smokeTimer.Stop(); FinishSmokeReport(); };
                Closed += delegate { smokeTimer.Stop(); };
                smokeTimer.Start();
            }
            else
            {
                LocationChanged += delegate { OnWindowChanged(); };
                SizeChanged += delegate { OnWindowChanged(); };
                StateChanged += delegate { OnWindowChanged(); };
            }

            Closed += delegate
            {
                _windowSaveTimer.Stop();
                _settings.PreferencesChanged -= OnPreferencesChanged;
                ToastService.Detach();
            };
        }

        private void RegisterPages(TaskCenterViewModel center)
        {
            foreach (string key in new[] { "cli", "plus" })
            {
                var model = new ProjectViewModel(key, _settings, Log, _lifecycle.PostTaskEvents, () => IsClosing, !string.IsNullOrEmpty(_smokeReport));
                model.Center = center;
                _pages.Register(key, new ProjectPage(_windows, model), model);
            }
            var session = new SoftwareTaskSession(_softwareTasks, _settings.ProfileStore, _settings.Releases, _settings.BuildNetworkRoute, () => _settings.DownloadWorkers);
            session.CatalogChanged += _lifecycle.SaveCatalogs;
            var portableTasks = new PortableTasksViewModel(session, _settings.CustomProfiles, Log) { Center = center };
            var installerTasks = new InstallerTasksViewModel(session, _settings.InstallerProfiles, Log) { Center = center };
            _pages.Register("portable", new PortablePage(_windows, _lifecycle, _settings, portableTasks), portableTasks);
            _pages.Register("package", new InstallerPage(_windows, _lifecycle, _settings, installerTasks), installerTasks);
            _pages.Start();
        }

        private void CaptureForClose()
        {
            _windowSaveTimer.Stop();
            CaptureWindowState();
        }

        private void RestoreGeometry()
        {
            double px = SystemParameters.PrimaryScreenWidth / 2.0;
            double py = SystemParameters.PrimaryScreenHeight / 2.0;
            if (WindowStateUtil.ValidWindowState(_settings.WindowPreferences))
            {
                px = JsonUtil.GetInt(_settings.WindowPreferences, "x", 0) + JsonUtil.GetInt(_settings.WindowPreferences, "width", 940) / 2.0;
                py = JsonUtil.GetInt(_settings.WindowPreferences, "y", 0) + JsonUtil.GetInt(_settings.WindowPreferences, "height", 820) / 2.0;
            }
            double dLeft, dTop, dRight, dBottom;
            RuntimeInfo.MonitorWorkAreaDip(px, py, this, 0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight,
                out dLeft, out dTop, out dRight, out dBottom);
            int left = (int)Math.Round(dLeft);
            int top = (int)Math.Round(dTop);
            int right = (int)Math.Round(dRight);
            int bottom = (int)Math.Round(dBottom);
            _settings.WindowPreferences = WindowStateUtil.RestoreWindowState(_settings.WindowPreferences, left, top, right, bottom);

            int width = JsonUtil.GetInt(_settings.WindowPreferences, "width", 940);
            int height = JsonUtil.GetInt(_settings.WindowPreferences, "height", 820);
            Width = width;
            Height = height;
            MinWidth = Math.Min(800, width);
            MinHeight = Math.Min(730, height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = JsonUtil.GetInt(_settings.WindowPreferences, "x", left);
            Top = JsonUtil.GetInt(_settings.WindowPreferences, "y", top);
            if (string.IsNullOrEmpty(_smokeReport) && JsonUtil.GetBool(_settings.WindowPreferences, "maximized", false))
            {
                WindowState = WindowState.Maximized;
            }
        }

        private void CaptureWindowState()
        {
            if (WindowState == WindowState.Normal)
            {
                if (_settings.WindowPreferences == null) _settings.WindowPreferences = new Dictionary<string, object>(StringComparer.Ordinal);
                _settings.WindowPreferences["width"] = (long)Math.Round(ActualWidth > 0 ? ActualWidth : Width);
                _settings.WindowPreferences["height"] = (long)Math.Round(ActualHeight > 0 ? ActualHeight : Height);
                _settings.WindowPreferences["x"] = (long)Math.Round(Left);
                _settings.WindowPreferences["y"] = (long)Math.Round(Top);
                _settings.WindowPreferences["maximized"] = false;
            }
            else if (WindowState == WindowState.Maximized)
            {
                if (_settings.WindowPreferences == null) _settings.WindowPreferences = new Dictionary<string, object>(StringComparer.Ordinal);
                _settings.WindowPreferences["maximized"] = true;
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
            try { _settings.Save(); }
            catch (Exception error) { _lifecycle.Update.Status = Log.Report("窗口位置保存失败，关闭时将重试", error); }
        }

        private void FinishSmokeReport()
        {
            string httpsError = null;
            try
            {
                HttpEngine.ValidateProxy(_settings.BuildNetworkRoute().Proxy);
            }
            catch (Exception ex)
            {
                httpsError = ex.Message;
            }

            Dictionary<string, object> report = new Dictionary<string, object>(StringComparer.Ordinal);
            report["frozen"] = true;
            _pages.WriteSmokeReport(report);
            report["key_page"] = "plus";
            report["root"] = AppPaths.Root;
            report["manager_version"] = _managerVersion;
            report["https_ready"] = httpsError == null;
            report["https_error"] = httpsError;
            File.WriteAllText(_smokeReport, JsonUtil.Stringify(report, false), new UTF8Encoding(false));

            Close();
        }

        private void UpdateProxyPillStyle()
        {
            _proxyStatusLabel.Text = _settings.ProxyEnabled ? "代理：已启用" : "代理：直连";
            if (_settings.ProxyEnabled)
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
                bool hasMirror = !string.IsNullOrEmpty(_settings.GitHubMirror);
                _mirrorPill.Visibility = hasMirror ? Visibility.Visible : Visibility.Collapsed;
                _proxyPill.Margin = new Thickness(0, 0, hasMirror ? 8 : 10, 0);
            }
        }

        public void SetLogHeight(int lines)
        {
            _settings.LogHeight = AppConfig.ClampLogLines(lines, AppConfig.DefaultLogLines);
            _logPanel.ApplyHeight(_settings.LogHeight);
            _settings.SavePreference("日志高度保存失败", Log);
        }

        private void OnPreferencesChanged(bool prereleaseChanged)
        {
            UpdateProxyPillStyle();
            if (!prereleaseChanged) return;
            if (!_settings.ProfileStore.Clear()) Log.Warn("部分旧版本缓存无法删除，本次运行将忽略这些文件。");
        }
    }
}
