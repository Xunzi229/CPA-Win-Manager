using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Data;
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
        private readonly ManagerSettings _settings;
        private readonly OperationLog _log;
        private readonly DispatcherTimer _saveTimer;
        private readonly TabControl _tabs = new TabControl();
        private readonly StackPanel _sections = new StackPanel();
        private readonly ScrollViewer _scroller;
        private readonly DispatcherTimer _scrollTimer;
        private readonly Stopwatch _scrollClock = new Stopwatch();
        private double _scrollFrom;
        private int _scrollTarget;
        private bool _syncingTab;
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
        private readonly TextBlock _noticeText;

        private bool _initializing = true;
        private bool _closedProperly = false;

        internal SettingsWindow(Window owner, ManagerSettings settings, ManagerUpdateViewModel update, OperationLog log)
        {
            _settings = settings;
            _log = log.ForSource("设置");
            Title = "设置";
            Owner = owner;
            ResizeMode = ResizeMode.NoResize;
            Width = 600;
            Height = Math.Min(440, SystemParameters.WorkArea.Height - 16);
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            if (owner.Icon != null) Icon = owner.Icon;
            DialogPositioner.CenterToOwner(this, owner);

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += delegate { _saveTimer.Stop(); Persist(true); };

            Grid body = new Grid { Margin = new Thickness(18, 16, 18, 12) };
            body.RowDefinitions.Add(new RowDefinition());
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var network = AddSection("网络设置");
            var downloads = AddSection("下载设置");
            var features = AddSection("功能页面");
            var updates = AddSection("版本更新");
            _tabs.SelectedIndex = 0;
            _scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _sections };
            _scrollTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _scrollTimer.Tick += delegate { AnimateScroll(); };
            _tabs.SelectionChanged += delegate(object s, SelectionChangedEventArgs e)
            {
                if (e.OriginalSource == _tabs && !_syncingTab) ScrollToSection(_tabs.SelectedIndex, true);
            };
            _scroller.ScrollChanged += OnScrollChanged;
            _scroller.PreviewMouseWheel += OnPreviewMouseWheel;
            _scroller.PreviewMouseDown += delegate { _scrollTimer.Stop(); };
            _scroller.PreviewKeyDown += delegate { _scrollTimer.Stop(); };
            body.Children.Add(_tabs);
            // A sibling overlay: inside the TabControl, every tab change would pull keyboard focus from the field to the tab header.
            body.Children.Add(_scroller);

            // Proxy
            _proxyEnabledCheck = new CheckBox
            {
                Content = "启用 HTTP/HTTPS 代理",
                IsChecked = settings.ProxyEnabled,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            network.Children.Add(_proxyEnabledCheck);

            _proxyEntry = new TextBox { Text = settings.ProxyUrl };
            network.Children.Add(_proxyEntry);
            network.Children.Add(Hint("用于版本查询和 GitHub 官方源下载。地址示例 http://127.0.0.1:7890"));
            network.Children.Add(Divider());

            // GitHub mirror
            Grid srcRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            srcRow.Children.Add(new TextBlock
            {
                Text = "GitHub 下载源",
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });

            _sourceCombo = new ComboBox();
            string currentMirror = settings.GitHubMirror ?? "";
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
            network.Children.Add(srcRow);

            _mirrorEntry = new TextBox { Text = currentMirror, IsEnabled = matchedSource == "自定义反代" };
            network.Children.Add(_mirrorEntry);

            _mirrorUseProxyCheck = new CheckBox
            {
                Content = "镜像下载也使用上方代理",
                IsChecked = settings.MirrorUseProxy,
                Margin = new Thickness(0, 12, 0, 0)
            };
            network.Children.Add(_mirrorUseProxyCheck);
            network.Children.Add(Hint("第三方镜像默认直连。选择“自定义反代”后可编辑镜像地址。"));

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

            // Unified installer download dir
            downloads.Children.Add(Heading("统一安装器下载目录"));
            Grid dlRow = new Grid();
            dlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _downloadDirEntry = new TextBox { Text = settings.InstallerDownloadDirectory };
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
            downloads.Children.Add(dlRow);
            downloads.Children.Add(Hint("安装向导软件共用此目录。免安装软件仍使用各自选定的目录。"));
            downloads.Children.Add(Divider());

            // Workers
            downloads.Children.Add(Heading("并发下载分块数"));

            StackPanel workersRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            Button minusBtn = new Button { Content = "−", Width = 32, Padding = new Thickness(2), FontWeight = FontWeights.Bold };
            _workersEntry = new TextBox
            {
                Text = settings.DownloadWorkers.ToString(CultureInfo.InvariantCulture),
                Width = 48,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(4, 0, 4, 0)
            };
            Button plusBtn = new Button { Content = "+", Width = 32, Padding = new Thickness(2), FontWeight = FontWeights.Bold };

            Action<int> adjustWorkers = delegate(int delta)
            {
                int val;
                if (!int.TryParse(_workersEntry.Text, out val)) val = settings.DownloadWorkers;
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
            downloads.Children.Add(workersRow);
            downloads.Children.Add(Hint(string.Format(CultureInfo.InvariantCulture,
                "大文件可分块并行下载。分块数会自动限制在 {0} 到 {1} 之间。",
                DownloadEngine.MinWorkers, DownloadEngine.MaxWorkers)));

            // Feature tabs
            features.Children.Add(Heading("页面显示与顺序"));
            Grid tabsGrid = new Grid();
            KeyboardNavigation.SetTabNavigation(tabsGrid, KeyboardNavigationMode.Local);
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            for (int i = 0; i < settings.TabOrder.Count; i++)
            {
                tabsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                string key = settings.TabOrder[i];
                Border card = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 6, 6)
                };
                CheckBox chk = new CheckBox
                {
                    Content = AppConfig.TabTitles[key],
                    IsChecked = settings.VisibleTabs.Contains(key),
                    TabIndex = i * 3,
                    FontSize = 13
                };
                card.Child = chk;
                Grid.SetRow(card, i);
                tabsGrid.Children.Add(card);
                AddMoveButton(tabsGrid, i, -1);
                AddMoveButton(tabsGrid, i, 1);

                _tabChecks[key] = chk;
                _tabCards[key] = card;
                PaintTabCard(key, false);

                card.MouseEnter += delegate { PaintTabCard(key, true); };
                card.MouseLeave += delegate { PaintTabCard(key, false); };
                card.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
                {
                    if (e.OriginalSource != card) return;
                    chk.IsChecked = chk.IsChecked != true;
                    SaveTabSettings(key);
                };
                chk.Click += delegate { SaveTabSettings(key); };
            }
            features.Children.Add(tabsGrid);
            features.Children.Add(Hint("勾选要显示的页面，至少保留一个。隐藏的页面也可调整顺序。"));

            // Prerelease
            updates.Children.Add(Heading("版本偏好"));
            _prereleaseCheck = new CheckBox
            {
                Content = "包含预发布版本 (Pre-release)",
                IsChecked = settings.IncludePrerelease
            };
            updates.Children.Add(_prereleaseCheck);
            updates.Children.Add(Hint("开启后，所有软件和管理器都会检查预发布版。\n如只需获取一次，请在软件列表中右键选择“获取预发布版（仅本次）”。"));
            updates.Children.Add(Divider());

            // Manager update
            updates.Children.Add(Heading("管理器更新"));
            var updContent = new StackPanel { DataContext = update };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            status.SetBinding(TextBlock.TextProperty, new Binding("Status"));
            updContent.Children.Add(status);

            var progress = new ProgressBar { Maximum = 100, Minimum = 0, Margin = new Thickness(0, 0, 0, 8) };
            progress.SetBinding(VisibilityProperty, new Binding("Busy") { Converter = new BooleanToVisibilityConverter() });
            progress.SetBinding(ProgressBar.IsIndeterminateProperty, new Binding("IsIndeterminate"));
            progress.SetBinding(ProgressBar.ValueProperty, new Binding("Percent") { Mode = BindingMode.OneWay });
            updContent.Children.Add(progress);

            StackPanel updBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var check = new Button { Content = "检查更新", Command = update.CheckCommand };
            updBtns.Children.Add(check);

            var install = new Button { Command = update.InstallCommand, Margin = new Thickness(8, 0, 8, 0) };
            install.SetBinding(Button.ContentProperty, new Binding("InstallLabel"));
            AppTheme.ApplyStyle(install, "PrimaryButton");
            updBtns.Children.Add(install);

            Button relPageBtn = new Button { Content = "发布页面" };
            relPageBtn.Click += delegate
            {
                DesktopActions.Open(_log, update.ReleaseUrl, "打开发布页失败");
            };
            updBtns.Children.Add(relPageBtn);
            updContent.Children.Add(updBtns);
            updates.Children.Add(updContent);

            // Footer
            Grid footer = new Grid { Margin = new Thickness(2, 12, 0, 0) };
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
            AppTheme.ApplyStyle(doneBtn, "PrimaryButton");
            doneBtn.Click += delegate { CloseWithCheck(true); };
            Grid.SetColumn(doneBtn, 1);
            footer.Children.Add(doneBtn);
            Grid.SetRow(footer, 1);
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
            _initializing = false;

            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { CloseWithCheck(false); e.Handled = true; }
                else if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _scroller.IsKeyboardFocusWithin)
                {
                    int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? _tabs.Items.Count - 1 : 1;
                    ScrollToSection((_tabs.SelectedIndex + step) % _tabs.Items.Count, true);
                    ((TabItem)_tabs.SelectedItem).Focus();
                    e.Handled = true;
                }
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

        private StackPanel AddSection(string title)
        {
            int index = _sections.Children.Count;
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = AppTheme.Brush(AppTheme.PrimaryColor),
                Margin = new Thickness(0, 0, 0, 12)
            });
            _sections.Children.Add(new Border
            {
                Padding = new Thickness(20, 16, 20, 20),
                BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor),
                BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0),
                Child = content
            });

            var tab = new TabItem { Header = title, Width = 132 };
            tab.PreviewMouseLeftButtonDown += delegate { if (tab.IsSelected) ScrollToSection(index, true); };
            if (index == 0) tab.SizeChanged += delegate { _scroller.Margin = new Thickness(1, tab.ActualHeight, 1, 1); };
            _tabs.Items.Add(tab);
            return content;
        }

        private double SectionTop(int index)
        {
            return _sections.Children[index].TranslatePoint(new Point(), _sections).Y;
        }

        private void ScrollToSection(int index, bool animate)
        {
            _scrollTimer.Stop();
            SelectTab(index);
            if (!animate || !IsLoaded || !SystemParameters.ClientAreaAnimation)
            {
                _scroller.ScrollToVerticalOffset(SectionTop(index));
                return;
            }
            _scrollTarget = index;
            _scrollFrom = _scroller.VerticalOffset;
            _scrollClock.Restart();
            _scrollTimer.Start();
        }

        private void AnimateScroll()
        {
            double remaining = 1 - Math.Min(1, _scrollClock.ElapsedMilliseconds / 260.0);
            if (remaining == 0) _scrollTimer.Stop();
            double target = SectionTop(_scrollTarget);
            _scroller.ScrollToVerticalOffset(target + (_scrollFrom - target) * remaining * remaining * remaining);
        }

        private void SelectTab(int index)
        {
            _syncingTab = true;
            try { _tabs.SelectedIndex = index; }
            finally { _syncingTab = false; }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.OriginalSource != _scroller) return;
            // Lets the last section reach the top of the viewport.
            if (e.ViewportHeightChange != 0)
                ((Border)_sections.Children[_sections.Children.Count - 1]).MinHeight = e.ViewportHeight;
            if (_scrollTimer.IsEnabled) return;
            int current = 0;
            while (current + 1 < _sections.Children.Count && SectionTop(current + 1) <= e.VerticalOffset + e.ViewportHeight / 3) current++;
            SelectTab(current);
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _scrollTimer.Stop();
            if (_sourceCombo.IsDropDownOpen) return;
            // Handled here because a focused ComboBox would change the download source,
            // and ScrollViewer moves a fixed step per event whatever the wheel delta is.
            e.Handled = true;
            _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset - e.Delta * 0.4);
            // VerticalOffset is stale until layout runs, so a fast spin would lose notches.
            _scroller.UpdateLayout();
        }

        private static TextBlock Heading(string text)
        {
            return new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        }

        private static TextBlock Hint(string text)
        {
            return new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = AppTheme.Brush(AppTheme.TextMutedColor),
                Margin = new Thickness(0, 6, 0, 0)
            };
        }

        private static Separator Divider()
        {
            return new Separator { Margin = new Thickness(0, 16, 0, 16), Background = AppTheme.Brush(AppTheme.BorderLightColor) };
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

        private void AddMoveButton(Grid grid, int row, int offset)
        {
            int column = offset < 0 ? 1 : 2;
            var button = new Button
            {
                Content = offset < 0 ? "↑ 上移" : "↓ 下移",
                IsEnabled = row + offset >= 0 && row + offset < _settings.TabOrder.Count,
                TabIndex = row * 3 + column,
                Padding = new Thickness(9, 2, 9, 2),
                Margin = new Thickness(0, 0, 0, 6)
            };
            button.Click += delegate { SaveTabSettings(_settings.TabOrder[row], offset); };
            Grid.SetRow(button, row);
            Grid.SetColumn(button, column);
            grid.Children.Add(button);
        }

        private void SaveTabSettings(string key, int offset = 0)
        {
            var order = new List<string>(_settings.TabOrder);
            int row = order.IndexOf(key);
            if (offset != 0)
            {
                order[row] = order[row + offset];
                order[row + offset] = key;
            }
            try
            {
                _settings.SetVisibleTabs(order.FindAll(k => _tabChecks[k].IsChecked == true), order);
                for (int i = 0; i < order.Count; i++)
                {
                    Grid.SetRow(_tabCards[order[i]], i);
                    _tabChecks[order[i]].TabIndex = i * 3;
                }
                _noticeText.Text = "已保存";
                _noticeText.Foreground = AppTheme.Brush(AppTheme.SuccessColor);
            }
            catch (Exception ex)
            {
                _tabChecks[key].IsChecked = _settings.VisibleTabs.Contains(key);
                _noticeText.Text = _log.Report("页面设置保存失败", ex);
                _noticeText.Foreground = AppTheme.Brush(AppTheme.DangerColor);
            }
            PaintTabCard(key, _tabCards[key].IsMouseOver);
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
                _settings.SetSettings(
                    _proxyEnabledCheck.IsChecked == true,
                    _proxyEntry.Text ?? "",
                    _downloadDirEntry.Text ?? "",
                    _workersEntry.Text ?? "",
                    _prereleaseCheck.IsChecked == true,
                    _mirrorEntry.Text ?? "",
                    _mirrorUseProxyCheck.IsChecked == true);
                string workersText = _settings.DownloadWorkers.ToString(CultureInfo.InvariantCulture);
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
                _noticeText.Text = _log.Report("设置保存失败", ex);
                _noticeText.Foreground = AppTheme.Brush(AppTheme.DangerColor);
                if (!quiet && ex is ArgumentException)
                {
                    TextBox field;
                    if (ex.Message.Contains("下载分块数")) field = _workersEntry;
                    else if (ex.Message.Contains("反代地址")) field = _mirrorEntry;
                    else if (ex.Message.Contains("代理")) field = _proxyEntry;
                    else field = _downloadDirEntry;
                    ScrollToSection(field == _workersEntry || field == _downloadDirEntry ? 1 : 0, false);
                    UpdateLayout();
                    field.Focus();
                    field.BringIntoView();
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
    }
}
