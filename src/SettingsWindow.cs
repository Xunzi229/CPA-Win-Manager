using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class SettingsWindow : Window
    {
        private readonly MainWindow _app;
        private readonly DispatcherTimer _saveTimer;
        private readonly CheckBox _proxyEnabledCheck;
        private readonly TextBox _proxyEntry;
        private readonly TextBox _downloadDirEntry;
        private readonly ComboBox _sourceCombo;
        private readonly TextBox _mirrorEntry;
        private readonly CheckBox _mirrorUseProxyCheck;
        private readonly TextBox _workersEntry;
        private readonly CheckBox _prereleaseCheck;
        private readonly Dictionary<string, CheckBox> _tabChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly Dictionary<string, Border> _tabCards = new Dictionary<string, Border>(StringComparer.Ordinal);
        private readonly TextBlock _managerStatusText;
        private readonly ProgressBar _managerProgress;
        private readonly Button _managerCheckBtn;
        private readonly Button _managerInstallBtn;
        private readonly TextBlock _noticeText;

        private bool _initializing = true;
        private bool _closedProperly = false;

        public SettingsWindow(MainWindow app)
        {
            _app = app;
            Title = "设置";
            Owner = app;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            if (app.Icon != null) Icon = app.Icon;
            DialogPositioner.CenterToOwner(this, app);

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += delegate { _saveTimer.Stop(); Persist(true); };

            StackPanel body = new StackPanel { Margin = new Thickness(20), Width = 540 };

            // Proxy
            _proxyEnabledCheck = new CheckBox { Content = "启用代理", IsChecked = app.ProxyEnabled, Margin = new Thickness(0, 0, 0, 6) };
            body.Children.Add(_proxyEnabledCheck);

            _proxyEntry = new TextBox { Text = app.ProxyUrl };
            body.Children.Add(_proxyEntry);

            body.Children.Add(new TextBlock
            {
                Text = "HTTP/HTTPS · 例如 http://127.0.0.1:7890",
                Margin = new Thickness(0, 6, 0, 4)
            });
            body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10), Background = AppTheme.Brush(AppTheme.BorderLightColor) });

            // Unified installer download dir
            body.Children.Add(new TextBlock { Text = "统一安装器下载目录", Margin = new Thickness(0, 0, 0, 6) });
            Grid dlRow = new Grid();
            dlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _downloadDirEntry = new TextBox { Text = app.InstallerDownloadDirectory };
            Grid.SetColumn(_downloadDirEntry, 0);
            dlRow.Children.Add(_downloadDirEntry);

            Button browseBtn = new Button { Content = "选择目录", Margin = new Thickness(8, 0, 0, 0) };
            browseBtn.Click += delegate
            {
                string picked = FolderPicker.PickFolder(this, "选择统一安装器下载目录", _downloadDirEntry.Text);
                if (!string.IsNullOrEmpty(picked)) _downloadDirEntry.Text = picked;
            };
            Grid.SetColumn(browseBtn, 1);
            dlRow.Children.Add(browseBtn);
            body.Children.Add(dlRow);

            body.Children.Add(new TextBlock
            {
                Text = "所有安装向导软件共用此目录；免安装软件安装到各自已选目录。",
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 4, 0, 10)
            });

            // GitHub mirror
            Grid srcRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            srcRow.Children.Add(new TextBlock { Text = "GitHub 下载源", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });

            _sourceCombo = new ComboBox();
            string currentMirror = app.GitHubMirror ?? "";
            string matchedSource = "自定义反代";
            for (int i = 0; i < GitHubMirrorUtil.MirrorSources.Length; i++)
            {
                _sourceCombo.Items.Add(GitHubMirrorUtil.MirrorSources[i].Key);
                if (GitHubMirrorUtil.MirrorSources[i].Value == currentMirror) matchedSource = GitHubMirrorUtil.MirrorSources[i].Key;
            }
            _sourceCombo.Items.Add("自定义反代");
            _sourceCombo.SelectedItem = matchedSource;
            Grid.SetColumn(_sourceCombo, 1);
            srcRow.Children.Add(_sourceCombo);
            body.Children.Add(srcRow);

            _mirrorEntry = new TextBox { Text = currentMirror, IsEnabled = matchedSource == "自定义反代" };
            body.Children.Add(_mirrorEntry);

            _mirrorUseProxyCheck = new CheckBox
            {
                Content = "镜像下载使用上方 HTTP/HTTPS 代理（默认直连）",
                IsChecked = app.MirrorUseProxy,
                Margin = new Thickness(0, 6, 0, 0)
            };
            body.Children.Add(_mirrorUseProxyCheck);

            body.Children.Add(new TextBlock
            {
                Text = "第三方镜像默认直连；官方源和版本查询使用上方代理设置。",
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 4, 0, 6)
            });

            _sourceCombo.SelectionChanged += delegate
            {
                string sel = _sourceCombo.SelectedItem as string ?? "";
                bool isCustom = true;
                for (int i = 0; i < GitHubMirrorUtil.MirrorSources.Length; i++)
                {
                    if (GitHubMirrorUtil.MirrorSources[i].Key == sel)
                    {
                        _mirrorEntry.Text = GitHubMirrorUtil.MirrorSources[i].Value;
                        isCustom = false;
                        break;
                    }
                }
                _mirrorEntry.IsEnabled = isCustom;
                OnChanged();
            };

            body.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 8), Background = AppTheme.Brush(AppTheme.BorderLightColor) });

            // Workers
            StackPanel workerHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            workerHeader.Children.Add(new TextBlock { Text = "并发下载分块数" });
            workerHeader.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture, "（范围 {0} ~ {1} · 自动限制）", DownloadEngine.MinWorkers, DownloadEngine.MaxWorkers),
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(4, 0, 0, 0)
            });
            body.Children.Add(workerHeader);

            StackPanel workersRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            Button minusBtn = new Button { Content = "−", Width = 32, Padding = new Thickness(2), FontWeight = FontWeights.Bold };
            _workersEntry = new TextBox
            {
                Text = app.DownloadWorkers.ToString(CultureInfo.InvariantCulture),
                Width = 48,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(4, 0, 4, 0)
            };
            Button plusBtn = new Button { Content = "+", Width = 32, Padding = new Thickness(2), FontWeight = FontWeights.Bold };

            Action<int> adjustWorkers = delegate(int delta)
            {
                int val;
                if (!int.TryParse(_workersEntry.Text, out val)) val = app.DownloadWorkers;
                val = Math.Max(DownloadEngine.MinWorkers, Math.Min(DownloadEngine.MaxWorkers, val + delta));
                _workersEntry.Text = val.ToString(CultureInfo.InvariantCulture);
            };
            minusBtn.Click += delegate { adjustWorkers(-1); };
            plusBtn.Click += delegate { adjustWorkers(1); };

            workersRow.Children.Add(minusBtn);
            workersRow.Children.Add(_workersEntry);
            workersRow.Children.Add(plusBtn);
            workersRow.Children.Add(new TextBlock { Text = "分块", Foreground = AppTheme.Brush(AppTheme.TextMutedColor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) });

            KeyValuePair<string, int>[] presets = new KeyValuePair<string, int>[]
            {
                new KeyValuePair<string, int>("1", 1),
                new KeyValuePair<string, int>("2", 2),
                new KeyValuePair<string, int>("4 (默认)", 4),
                new KeyValuePair<string, int>("8", 8),
                new KeyValuePair<string, int>("16 (最大)", 16)
            };
            object chipStyle = Application.Current != null ? Application.Current.TryFindResource("ChipButton") : null;
            for (int i = 0; i < presets.Length; i++)
            {
                int presetVal = presets[i].Value;
                Button chip = new Button { Content = presets[i].Key, Margin = new Thickness(0, 0, 4, 0) };
                if (chipStyle is Style) chip.Style = (Style)chipStyle;
                chip.Click += delegate { _workersEntry.Text = presetVal.ToString(CultureInfo.InvariantCulture); };
                workersRow.Children.Add(chip);
            }
            body.Children.Add(workersRow);

            body.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture,
                    "每个大文件多线程分段加速下载；大于 {0} 自动限制为 {0}，小于 {1} 自动限制为 {1}。",
                    DownloadEngine.MaxWorkers, DownloadEngine.MinWorkers),
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 6, 0, 10)
            });

            // Feature tabs
            GroupBox tabsArea = new GroupBox { Header = "集成功能", Margin = new Thickness(0, 0, 0, 12) };
            StackPanel tabsContent = new StackPanel();
            Grid tabsGrid = new Grid();
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tabsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < AppConfig.TabKeys.Length; i++)
            {
                string key = AppConfig.TabKeys[i];
                bool isSel = app.VisibleTabs.Contains(key);
                Border card = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(i % 2 == 0 ? 0 : 4, 0, i % 2 == 0 ? 4 : 0, 8)
                };
                CheckBox chk = new CheckBox
                {
                    Content = AppConfig.TabTitles[key],
                    IsChecked = isSel,
                    FontSize = 13
                };
                card.Child = chk;
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                tabsGrid.Children.Add(card);

                _tabChecks[key] = chk;
                _tabCards[key] = card;
                PaintTabCard(key, false);

                card.MouseEnter += delegate { PaintTabCard(key, true); };
                card.MouseLeave += delegate { PaintTabCard(key, false); };
                chk.Click += delegate { ToggleTab(key); };
            }
            tabsContent.Children.Add(tabsGrid);
            tabsContent.Children.Add(new TextBlock
            {
                Text = "取消勾选后隐藏对应功能页面，至少保留一个。",
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor)
            });
            tabsArea.Content = tabsContent;
            body.Children.Add(tabsArea);

            // Prerelease
            GroupBox preArea = new GroupBox { Header = "预发版本设置", Margin = new Thickness(0, 0, 0, 12) };
            StackPanel preContent = new StackPanel();
            _prereleaseCheck = new CheckBox
            {
                Content = "包含预发布版本 (Pre-release)",
                IsChecked = app.IncludePrerelease,
                Margin = new Thickness(0, 0, 0, 4)
            };
            preContent.Children.Add(_prereleaseCheck);
            preContent.Children.Add(new TextBlock
            {
                Text = "勾选后在检查更新与拉取新版本时，将包含并优先升级到最新预发版本（支持所有软件及管理器）。",
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                TextWrapping = TextWrapping.Wrap
            });
            preArea.Content = preContent;
            body.Children.Add(preArea);

            // Manager update
            GroupBox updateArea = new GroupBox { Header = "管理器更新", Margin = new Thickness(0, 0, 0, 14) };
            StackPanel updContent = new StackPanel();
            _managerStatusText = new TextBlock { Text = app.ManagerStatusText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            updContent.Children.Add(_managerStatusText);

            _managerProgress = new ProgressBar { Maximum = 100, Minimum = 0, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
            updContent.Children.Add(_managerProgress);

            StackPanel updBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _managerCheckBtn = new Button { Content = "检查更新" };
            _managerCheckBtn.Click += delegate { if (Persist(false)) app.CheckManagerUpdate(); };
            updBtns.Children.Add(_managerCheckBtn);

            _managerInstallBtn = new Button { Content = "更新管理器", Margin = new Thickness(8, 0, 8, 0) };
            object primaryStyle = Application.Current != null ? Application.Current.TryFindResource("PrimaryButton") : null;
            if (primaryStyle is Style) _managerInstallBtn.Style = (Style)primaryStyle;
            _managerInstallBtn.Click += delegate { if (Persist(false)) app.InstallManagerUpdate(this); };
            updBtns.Children.Add(_managerInstallBtn);

            Button relPageBtn = new Button { Content = "发布页面" };
            relPageBtn.Click += delegate
            {
                string url = ManagerUpdateBackend.Repository + (app.IncludePrerelease ? "/releases" : "/releases/latest");
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            };
            updBtns.Children.Add(relPageBtn);
            updContent.Children.Add(updBtns);
            updateArea.Content = updContent;
            body.Children.Add(updateArea);

            // Footer
            Grid footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _noticeText = new TextBlock
            {
                Text = "已自动保存",
                Foreground = AppTheme.Brush(AppTheme.SuccessColor),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(_noticeText, 0);
            footer.Children.Add(_noticeText);

            Button doneBtn = new Button { Content = "完成", MinWidth = 84 };
            if (primaryStyle is Style) doneBtn.Style = (Style)primaryStyle;
            doneBtn.Click += delegate { CloseWithCheck(true); };
            Grid.SetColumn(doneBtn, 1);
            footer.Children.Add(doneBtn);
            body.Children.Add(footer);

            Content = body;

            _proxyEnabledCheck.Checked += delegate { OnChanged(); };
            _proxyEnabledCheck.Unchecked += delegate { OnChanged(); };
            _proxyEntry.TextChanged += delegate { OnChanged(); };
            _mirrorEntry.TextChanged += delegate { OnChanged(); };
            _mirrorUseProxyCheck.Checked += delegate { OnChanged(); };
            _mirrorUseProxyCheck.Unchecked += delegate { OnChanged(); };
            _downloadDirEntry.TextChanged += delegate { OnChanged(); };
            _workersEntry.TextChanged += delegate { OnChanged(); };
            _prereleaseCheck.Checked += delegate { OnChanged(); };
            _prereleaseCheck.Unchecked += delegate { OnChanged(); };

            _proxyEntry.IsEnabled = _proxyEnabledCheck.IsChecked == true;
            RefreshManagerControls();
            _initializing = false;

            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { CloseWithCheck(false); e.Handled = true; }
            };
            Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (!_closedProperly && !Persist(true))
                {
                    // Allow closing on X unless requireSave was requested
                }
            };
            Loaded += delegate
            {
                if (_proxyEnabledCheck.IsChecked == true) _proxyEntry.Focus();
                else _proxyEnabledCheck.Focus();
            };
        }

        private void PaintTabCard(string key, bool hover)
        {
            Border card = _tabCards[key];
            bool selected = _tabChecks[key].IsChecked == true;
            Color borderCol = (selected || hover) ? AppTheme.PrimaryColor : AppTheme.BorderLightColor;
            Color bgCol = selected ? AppTheme.FeatureOnBgColor : AppTheme.CardBgColor;
            card.BorderBrush = AppTheme.Brush(borderCol);
            card.Background = AppTheme.Brush(bgCol);
        }

        private void ToggleTab(string key)
        {
            List<string> selected = new List<string>();
            for (int i = 0; i < AppConfig.TabKeys.Length; i++)
            {
                string tk = AppConfig.TabKeys[i];
                if (_tabChecks[tk].IsChecked == true) selected.Add(tk);
            }
            try
            {
                _app.SetVisibleTabs(selected);
                _noticeText.Text = "已保存";
                _noticeText.Foreground = AppTheme.Brush(AppTheme.SuccessColor);
            }
            catch (Exception ex)
            {
                _tabChecks[key].IsChecked = _app.VisibleTabs.Contains(key);
                _noticeText.Text = ex.Message;
                _noticeText.Foreground = AppTheme.Brush(AppTheme.DangerColor);
            }
            PaintTabCard(key, true);
        }

        private void OnChanged()
        {
            if (_initializing) return;
            _proxyEntry.IsEnabled = _proxyEnabledCheck.IsChecked == true;
            _saveTimer.Stop();
            _noticeText.Text = "保存中…";
            _noticeText.Foreground = AppTheme.Brush(AppTheme.TextMutedColor);
            _saveTimer.Start();
        }

        public bool Persist(bool quiet)
        {
            _saveTimer.Stop();
            try
            {
                _app.SetSettings(
                    _proxyEnabledCheck.IsChecked == true,
                    _proxyEntry.Text ?? "",
                    _downloadDirEntry.Text ?? "",
                    _workersEntry.Text ?? "",
                    _prereleaseCheck.IsChecked == true,
                    _mirrorEntry.Text ?? "",
                    _mirrorUseProxyCheck.IsChecked == true);
                string workersText = _app.DownloadWorkers.ToString(CultureInfo.InvariantCulture);
                if (_workersEntry.Text != workersText)
                {
                    _initializing = true;
                    _workersEntry.Text = workersText;
                    _initializing = false;
                }
                _noticeText.Text = "已保存";
                _noticeText.Foreground = AppTheme.Brush(AppTheme.SuccessColor);
                return true;
            }
            catch (Exception ex)
            {
                _noticeText.Text = ex.Message;
                _noticeText.Foreground = AppTheme.Brush(AppTheme.DangerColor);
                if (!quiet)
                {
                    if (ex.Message.Contains("下载分块数")) _workersEntry.Focus();
                    else _proxyEntry.Focus();
                }
                return false;
            }
        }

        public bool CloseWithCheck(bool requireSave)
        {
            if (!Persist(!requireSave) && requireSave) return false;
            _closedProperly = true;
            Close();
            return true;
        }

        public void RefreshManagerControls()
        {
            _managerStatusText.Text = _app.ManagerStatusText;
            _managerCheckBtn.IsEnabled = !_app.ManagerBusy;
            bool available = _app.ManagerRelease != null && VersionUtil.HasUpdate(_app.ManagerVersion, _app.ManagerRelease[0]);
            _managerInstallBtn.IsEnabled = available && !_app.ManagerBusy;
            _managerInstallBtn.Content = _app.ManagerBusy ? "正在更新…" : "更新管理器";
            _managerProgress.Visibility = _app.ManagerBusy ? Visibility.Visible : Visibility.Collapsed;
            if (_app.ManagerBusy)
            {
                if (!_app.ManagerProgressValue.HasValue)
                {
                    _managerProgress.IsIndeterminate = true;
                }
                else
                {
                    _managerProgress.IsIndeterminate = false;
                    _managerProgress.Value = _app.ManagerProgressValue.Value;
                }
            }
            else
            {
                _managerProgress.IsIndeterminate = false;
            }
        }
    }
}
