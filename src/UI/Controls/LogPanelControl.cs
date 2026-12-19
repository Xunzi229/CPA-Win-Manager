using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace CpaManager
{
    public sealed class LogPanelControl : UserControl
    {
        private readonly Action<int> _saveHeight;
        private readonly int _defaultLines;
        private readonly TextBox _logBox;
        private readonly Border _dragBar;
        private readonly Border _handle;
        private readonly ProgressBar _downloadBar;
        private readonly TextBlock _downloadTitle;
        private readonly TextBlock _downloadAmount;
        private SoftwareJob _downloadJob;
        private readonly Grid _downloadMeter;
        private readonly Button _pauseTaskButton;
        private readonly Button _stopTaskButton;
        private readonly Button _centerButton;
        private readonly StackPanel _taskActions;
        private readonly Button _clearButton;
        private Action _onTogglePause;
        private Action _onStopTask;
        private int _currentLines;
        private bool _dragging;
        private double _dragStartScreenY;
        private int _dragStartLines;

        public bool PauseButtonVisible { get { return _pauseTaskButton.Visibility == Visibility.Visible; } }
        public string PauseButtonText { get { return _pauseTaskButton.Content != null ? _pauseTaskButton.Content.ToString() : ""; } }
        public bool StopButtonVisible { get { return _stopTaskButton.Visibility == Visibility.Visible; } }

        public LogPanelControl(Action<int> saveHeight, int initialLines, int defaultLines, Action<string> copySelection = null)
        {
            _saveHeight = saveHeight;
            _defaultLines = AppConfig.ClampLogLines(defaultLines, AppConfig.DefaultLogLines);
            _currentLines = AppConfig.ClampLogLines(initialLines, _defaultLines);

            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _downloadMeter = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 6) };
            _downloadMeter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _downloadMeter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _downloadMeter.ColumnDefinitions.Add(new ColumnDefinition());
            _downloadMeter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _downloadTitle = new TextBlock { FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 3) };
            _downloadAmount = new TextBlock { FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(_downloadAmount, 1);
            _downloadBar = new ProgressBar { Height = 14, Maximum = 100 };
            System.Windows.Automation.AutomationProperties.SetName(_downloadBar, "下载进度");
            Grid.SetRow(_downloadBar, 1);
            Grid.SetColumnSpan(_downloadBar, 2);
            _downloadMeter.Children.Add(_downloadTitle);
            _downloadMeter.Children.Add(_downloadAmount);
            _downloadMeter.Children.Add(_downloadBar);
            root.Children.Add(_downloadMeter);

            Grid header = new Grid();
            header.Margin = new Thickness(0, 2, 0, 4);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock title = new TextBlock();
            title.Text = "运行日志";
            title.FontWeight = FontWeights.SemiBold;
            title.Foreground = AppTheme.Brush(AppTheme.TextMutedColor);
            title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            _dragBar = new Border();
            _dragBar.Height = 22;
            _dragBar.Margin = new Thickness(10, 0, 10, 0);
            _dragBar.Background = Brushes.Transparent;
            _dragBar.Cursor = Cursors.SizeNS;
            _handle = new Border();
            _handle.Width = 42;
            _handle.Height = 4;
            _handle.CornerRadius = new CornerRadius(2);
            _handle.Background = AppTheme.Brush(AppTheme.BorderColor);
            _handle.HorizontalAlignment = HorizontalAlignment.Center;
            _handle.VerticalAlignment = VerticalAlignment.Center;
            _dragBar.Child = _handle;
            Grid.SetColumn(_dragBar, 1);
            header.Children.Add(_dragBar);

            StackPanel taskActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _centerButton = new Button { Padding = new Thickness(10, 2, 10, 2), MinHeight = 24, Visibility = Visibility.Collapsed };
            ApplyButtonStyle(_centerButton, "SoftAccentButton");
            taskActions.Children.Add(_centerButton);
            _taskActions = new StackPanel { Orientation = Orientation.Horizontal };
            taskActions.Children.Add(_taskActions);

            _pauseTaskButton = new Button();
            _pauseTaskButton.Content = "⏸ 暂停";
            _pauseTaskButton.Padding = new Thickness(10, 2, 10, 2);
            _pauseTaskButton.MinHeight = 24;
            _pauseTaskButton.Visibility = Visibility.Collapsed;
            ApplyButtonStyle(_pauseTaskButton, "SoftAccentButton");
            _pauseTaskButton.Click += delegate { if (_onTogglePause != null) _onTogglePause(); };
            _pauseTaskButton.Margin = new Thickness(6, 0, 0, 0);
            _taskActions.Children.Add(_pauseTaskButton);

            _stopTaskButton = new Button();
            _stopTaskButton.Content = "停止任务";
            _stopTaskButton.Padding = new Thickness(10, 2, 10, 2);
            _stopTaskButton.MinHeight = 24;
            _stopTaskButton.Margin = new Thickness(6, 0, 0, 0);
            _stopTaskButton.Visibility = Visibility.Collapsed;
            ApplyButtonStyle(_stopTaskButton, "DangerButton");
            _stopTaskButton.Click += delegate { if (_onStopTask != null) _onStopTask(); };
            _taskActions.Children.Add(_stopTaskButton);

            Grid.SetColumn(taskActions, 2);
            header.Children.Add(taskActions);

            _clearButton = new Button();
            _clearButton.Content = "清空日志";
            _clearButton.Padding = new Thickness(10, 2, 10, 2);
            _clearButton.MinHeight = 24;
            _clearButton.Margin = new Thickness(8, 0, 0, 0);
            _clearButton.Click += delegate { Clear(); };
            Grid.SetColumn(_clearButton, 3);
            header.Children.Add(_clearButton);

            Grid.SetRow(header, 1);
            root.Children.Add(header);

            _logBox = new TextBox();
            _logBox.IsReadOnly = true;
            _logBox.IsReadOnlyCaretVisible = false;
            _logBox.AcceptsReturn = true;
            _logBox.TextWrapping = TextWrapping.NoWrap;
            _logBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _logBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _logBox.VerticalContentAlignment = VerticalAlignment.Top;
            _logBox.Padding = new Thickness(8, 6, 8, 6);
            _logBox.FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI");
            _logBox.Background = AppTheme.Brush(AppTheme.LogBgColor);
            _logBox.Foreground = AppTheme.Brush(AppTheme.TextBodyColor);
            _logBox.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            _logBox.FontSize = 12;
            Grid.SetRow(_logBox, 2);
            root.Children.Add(_logBox);

            Content = root;
            ApplyHeight(_currentLines);

            HelpHintHelper.Attach(_dragBar, "上下拖动调整日志框高度，双击切换展开/默认高度；右键可查看更多选项。");
            HelpHintHelper.Attach(_pauseTaskButton, "暂停或继续当前下载任务。");
            HelpHintHelper.Attach(_stopTaskButton, "停止目标页面的全部任务。要单独取消一项，请打开任务中心。");
            HelpHintHelper.Attach(_clearButton, "清空当前运行日志内容。");

            _dragBar.MouseEnter += delegate { if (!_dragging) _handle.Background = AppTheme.Brush(AppTheme.PrimaryColor); };
            _dragBar.MouseLeave += delegate { if (!_dragging) _handle.Background = AppTheme.Brush(AppTheme.BorderColor); };
            _dragBar.MouseLeftButtonDown += OnBarDown;
            _dragBar.MouseMove += OnBarMove;
            _dragBar.MouseLeftButtonUp += OnBarUp;

            ContextMenu sharedMenu = BuildContextMenu(copySelection);
            _logBox.ContextMenu = sharedMenu;
            _dragBar.ContextMenu = sharedMenu;
            title.ContextMenu = sharedMenu;
        }

        private static void ApplyButtonStyle(Button btn, string key)
        {
            AppTheme.ApplyStyle(btn, key);
        }

        internal void UpdateDownload(SoftwareJob job, SoftwareTaskEvent message, string name)
        {
            if (message.Kind == SoftwareEventKind.TransferProgress && message.Bytes != null)
            {
                DownloadProgress progress = message.Bytes;
                _downloadJob = job;
                _downloadTitle.Text = "正在下载 · " + name;
                string received = DownloadEngine.SizeText(progress.Received);
                _downloadAmount.Text = progress.Indeterminate ? "已下载 " + received :
                    received + " / " + DownloadEngine.SizeText(progress.Total) + "    " + progress.Label;
                _downloadBar.IsIndeterminate = progress.Indeterminate;
                _downloadBar.Value = progress.Percent;
                _downloadMeter.Visibility = Visibility.Visible;
            }
            else if (job == _downloadJob && (message.Kind == SoftwareEventKind.TransferProgress ||
                message.Kind == SoftwareEventKind.Cancelled || message.Kind == SoftwareEventKind.Error || message.Kind == SoftwareEventKind.Done))
            {
                _downloadMeter.Visibility = Visibility.Collapsed;
                _downloadBar.IsIndeterminate = false;
                _downloadJob = null;
            }
        }

        internal void AttachCenter(TaskCenterViewModel model, Action toggle)
        {
            _centerButton.SetBinding(Button.ContentProperty, new Binding("ButtonLabel") { Source = model });
            _centerButton.Visibility = Visibility.Visible;
            _centerButton.Click += delegate { toggle(); };
        }

        internal void ShowCenter(bool open)
        {
            _taskActions.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        }

        public void SetTaskActionHandlers(Action onTogglePause, Action onStopTask)
        {
            _onTogglePause = onTogglePause;
            _onStopTask = onStopTask;
        }

        public void UpdateTaskControls(bool canPause, bool isPaused, bool canCancel, string stopLabel = "停止任务")
        {
            Visibility pauseVis = canPause ? Visibility.Visible : Visibility.Collapsed;
            if (_pauseTaskButton.Visibility != pauseVis) _pauseTaskButton.Visibility = pauseVis;
            string pauseText = isPaused ? "▶ 继续" : "⏸ 暂停";
            if (!string.Equals(_pauseTaskButton.Content as string, pauseText, StringComparison.Ordinal))
            {
                _pauseTaskButton.Content = pauseText;
            }
            Visibility stopVis = canCancel ? Visibility.Visible : Visibility.Collapsed;
            _stopTaskButton.Content = stopLabel;
            if (_stopTaskButton.Visibility != stopVis) _stopTaskButton.Visibility = stopVis;
        }

        private int MaxDragLines()
        {
            Window win = Window.GetWindow(this);
            double h = win != null ? win.ActualHeight : 0;
            if (h > 300)
            {
                return Math.Max(AppConfig.MinLogLines, Math.Min(AppConfig.MaxLogLines, (int)((h - 240) / AppConfig.LogLinePixels)));
            }
            return AppConfig.MaxLogLines;
        }

        public int ApplyHeight(int lines)
        {
            int target = AppConfig.ClampLogLines(lines, _defaultLines);
            _currentLines = target;
            _logBox.Height = target * AppConfig.LogLinePixels + 14;
            return target;
        }

        public int AdjustLines(int delta)
        {
            int target = ApplyHeight(_currentLines + delta);
            if (_saveHeight != null) _saveHeight(target);
            return target;
        }

        public void ToggleExpanded()
        {
            int expanded = Math.Min(MaxDragLines(), AppConfig.ExpandedLogLines);
            int target = (_currentLines != _defaultLines) ? _defaultLines : expanded;
            ApplyHeight(target);
            if (_saveHeight != null) _saveHeight(target);
        }

        internal void Write(LogEntry entry)
        {
            string text = entry.Format();
            if (text.Length == 0) return;
            _logBox.AppendText(text);
            if (_logBox.LineCount > 2200)
            {
                string full = _logBox.Text;
                int keepLines = 1800;
                int idx = full.Length;
                while (keepLines > 0 && idx > 0)
                {
                    idx = full.LastIndexOf('\n', idx - 1);
                    if (idx < 0) break;
                    keepLines--;
                }
                if (idx > 0 && idx + 1 < full.Length)
                {
                    _logBox.Text = full.Substring(idx + 1);
                }
            }
            _logBox.ScrollToEnd();
        }

        public void Clear()
        {
            _logBox.Clear();
        }

        private void OnBarDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleExpanded();
                e.Handled = true;
                return;
            }
            _dragging = true;
            _dragStartScreenY = PointToScreen(e.GetPosition(this)).Y;
            _dragStartLines = _currentLines;
            _handle.Background = AppTheme.Brush(AppTheme.PrimaryColor);
            _dragBar.CaptureMouse();
            e.Handled = true;
        }

        private void OnBarMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            double curY = PointToScreen(e.GetPosition(this)).Y;
            double dy = _dragStartScreenY - curY;
            int deltaLines = (int)Math.Round(dy / AppConfig.LogLinePixels);
            int target = Math.Max(AppConfig.MinLogLines, Math.Min(MaxDragLines(), _dragStartLines + deltaLines));
            if (target != _currentLines)
            {
                ApplyHeight(target);
            }
        }

        private void OnBarUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _dragBar.ReleaseMouseCapture();
            _handle.Background = AppTheme.Brush(AppTheme.BorderColor);
            if (_saveHeight != null) _saveHeight(_currentLines);
        }

        private ContextMenu BuildContextMenu(Action<string> copySelection)
        {
            ContextMenu menu = new ContextMenu();
            MenuItem copyItem = new MenuItem { Header = "复制选中内容" };
            copyItem.Click += delegate
            {
                if (!string.IsNullOrEmpty(_logBox.SelectedText))
                {
                    if (copySelection != null) copySelection(_logBox.SelectedText);
                    else _logBox.Copy();
                }
            };
            MenuItem clearItem = new MenuItem { Header = "清空日志" };
            clearItem.Click += delegate { Clear(); };

            MenuItem heightMenu = new MenuItem { Header = "日志框显示高度" };
            MenuItem toggleItem = new MenuItem { Header = "切换展开 / 默认高度" };
            toggleItem.Click += delegate { ToggleExpanded(); };
            MenuItem incItem = new MenuItem { Header = "加高 (+2 行)" };
            incItem.Click += delegate { AdjustLines(2); };
            MenuItem decItem = new MenuItem { Header = "降低 (-2 行)" };
            decItem.Click += delegate { AdjustLines(-2); };
            MenuItem defItem = new MenuItem { Header = string.Format(CultureInfo.InvariantCulture, "恢复默认高度 ({0} 行)", _defaultLines) };
            defItem.Click += delegate { AdjustLines(_defaultLines - _currentLines); };
            heightMenu.Items.Add(toggleItem);
            heightMenu.Items.Add(incItem);
            heightMenu.Items.Add(decItem);
            heightMenu.Items.Add(defItem);

            menu.Items.Add(copyItem);
            menu.Items.Add(clearItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(heightMenu);

            menu.Opened += delegate
            {
                copyItem.IsEnabled = !string.IsNullOrEmpty(_logBox.SelectedText);
                clearItem.IsEnabled = _logBox.Text.Length > 0;
            };
            return menu;
        }
    }
}
