using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CpaManager
{
    public static class HelpHintHelper
    {
        public static void Attach(FrameworkElement element, string text)
        {
            if (element == null || string.IsNullOrEmpty(text)) return;
            ToolTipService.SetInitialShowDelay(element, 800);
            ToolTipService.SetShowDuration(element, 20000);
            ToolTipService.SetBetweenShowDelay(element, 200);
            ToolTip tt = new ToolTip();
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.MaxWidth = 380;
            tt.Content = tb;
            element.ToolTip = tt;
        }
    }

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

        public LogPanelControl(Action<int> saveHeight, int initialLines, int defaultLines)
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

            StackPanel taskActions = new StackPanel();
            taskActions.Orientation = Orientation.Horizontal;
            taskActions.VerticalAlignment = VerticalAlignment.Center;

            _pauseTaskButton = new Button();
            _pauseTaskButton.Content = "⏸ 暂停";
            _pauseTaskButton.Padding = new Thickness(10, 2, 10, 2);
            _pauseTaskButton.MinHeight = 24;
            _pauseTaskButton.Visibility = Visibility.Collapsed;
            ApplyButtonStyle(_pauseTaskButton, "SoftAccentButton");
            _pauseTaskButton.Click += delegate { if (_onTogglePause != null) _onTogglePause(); };
            taskActions.Children.Add(_pauseTaskButton);

            _stopTaskButton = new Button();
            _stopTaskButton.Content = "停止任务";
            _stopTaskButton.Padding = new Thickness(10, 2, 10, 2);
            _stopTaskButton.MinHeight = 24;
            _stopTaskButton.Margin = new Thickness(6, 0, 0, 0);
            _stopTaskButton.Visibility = Visibility.Collapsed;
            ApplyButtonStyle(_stopTaskButton, "DangerButton");
            _stopTaskButton.Click += delegate { if (_onStopTask != null) _onStopTask(); };
            taskActions.Children.Add(_stopTaskButton);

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
            HelpHintHelper.Attach(_stopTaskButton, "停止或取消当前进行中的任务（已下载的分段缓存会保留）。");
            HelpHintHelper.Attach(_clearButton, "清空当前运行日志内容。");

            _dragBar.MouseEnter += delegate { if (!_dragging) _handle.Background = AppTheme.Brush(AppTheme.PrimaryColor); };
            _dragBar.MouseLeave += delegate { if (!_dragging) _handle.Background = AppTheme.Brush(AppTheme.BorderColor); };
            _dragBar.MouseLeftButtonDown += OnBarDown;
            _dragBar.MouseMove += OnBarMove;
            _dragBar.MouseLeftButtonUp += OnBarUp;

            ContextMenu sharedMenu = BuildContextMenu();
            _logBox.ContextMenu = sharedMenu;
            _dragBar.ContextMenu = sharedMenu;
            title.ContextMenu = sharedMenu;
        }

        private static void ApplyButtonStyle(Button btn, string key)
        {
            AppTheme.ApplyStyle(btn, key);
        }

        public void UpdateDownload(SoftwareJob job, string ev, object value, string name)
        {
            if (ev == "transfer_progress" && value != null)
            {
                DownloadProgress progress = (DownloadProgress)value;
                _downloadJob = job;
                _downloadTitle.Text = "正在下载 · " + name;
                string received = DownloadEngine.SizeText(progress.Received);
                _downloadAmount.Text = progress.Indeterminate ? "已下载 " + received :
                    received + " / " + DownloadEngine.SizeText(progress.Total) + "    " + progress.Label;
                _downloadBar.IsIndeterminate = progress.Indeterminate;
                _downloadBar.Value = progress.Percent;
                _downloadMeter.Visibility = Visibility.Visible;
            }
            else if (job == _downloadJob && (ev == "transfer_progress" || ev == "cancelled" || ev == "error" || ev == "done"))
            {
                _downloadMeter.Visibility = Visibility.Collapsed;
                _downloadBar.IsIndeterminate = false;
                _downloadJob = null;
            }
        }

        public void SetTaskActionHandlers(Action onTogglePause, Action onStopTask)
        {
            _onTogglePause = onTogglePause;
            _onStopTask = onStopTask;
        }

        public void UpdateTaskControls(bool canPause, bool isPaused, bool canCancel)
        {
            Visibility pauseVis = canPause ? Visibility.Visible : Visibility.Collapsed;
            if (_pauseTaskButton.Visibility != pauseVis) _pauseTaskButton.Visibility = pauseVis;
            string pauseText = isPaused ? "▶ 继续" : "⏸ 暂停";
            if (!string.Equals(_pauseTaskButton.Content as string, pauseText, StringComparison.Ordinal))
            {
                _pauseTaskButton.Content = pauseText;
            }
            Visibility stopVis = canCancel ? Visibility.Visible : Visibility.Collapsed;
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

        public void Write(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string stamp = DateTime.Now.ToString("HH:mm:ss ", CultureInfo.InvariantCulture);
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;
                bool hasStamp = line.Length >= 9 && line[2] == ':' && line[5] == ':' && line[8] == ' ';
                sb.Append(hasStamp ? line : (stamp + line));
                sb.Append(Environment.NewLine);
            }
            if (sb.Length == 0) return;
            _logBox.AppendText(sb.ToString());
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

        private ContextMenu BuildContextMenu()
        {
            ContextMenu menu = new ContextMenu();
            MenuItem copyItem = new MenuItem { Header = "复制选中内容" };
            copyItem.Click += delegate
            {
                if (!string.IsNullOrEmpty(_logBox.SelectedText))
                {
                    Clipboard.SetText(_logBox.SelectedText);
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

    public sealed class TableColumnDef
    {
        public string Key;
        public string Title;
        public double Width;
        public double MinWidth;
        public bool Stretch;
        public bool HasUpdateBadge;
        public bool HasPreviewBadge;

        public TableColumnDef(string key, string title, double width, bool stretch)
        {
            Key = key;
            Title = title;
            Width = width;
            MinWidth = 70;
            Stretch = stretch;
        }
    }

    public sealed class ActionColumnDef
    {
        public string Key;
        public string DefaultLabel;
        public double Width;

        public ActionColumnDef(string key, string defaultLabel, double width)
        {
            Key = key;
            DefaultLabel = defaultLabel;
            Width = width;
        }
    }

    public sealed class SoftwareTableRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private string _id;
        private bool _pinned;
        private bool _installed;
        private bool _hasUpdate;
        private bool _isPreview;
        private string _col0 = "";
        private string _col1 = "";
        private string _col2 = "";
        private string _col3 = "";
        private string _col4 = "";
        private string _col5 = "";
        public string Id { get { return _id; } set { _id = value; } }

        public bool Pinned
        {
            get { return _pinned; }
            set
            {
                if (_pinned != value)
                {
                    _pinned = value;
                    Notify("Pinned");
                    Notify("DisplayCol0");
                    Notify("FirstColBrush");
                    Notify("RowTextBrush");
                }
            }
        }

        public bool Installed
        {
            get { return _installed; }
            set { _installed = value; }
        }

        public bool HasUpdate
        {
            get { return _hasUpdate; }
            set
            {
                if (_hasUpdate != value)
                {
                    _hasUpdate = value;
                    Notify("HasUpdate");
                    Notify("UpdateBadgeVisibility");
                }
            }
        }

        public Visibility UpdateBadgeVisibility
        {
            get { return _hasUpdate ? Visibility.Visible : Visibility.Collapsed; }
        }

        public bool IsPreview
        {
            get { return _isPreview; }
            set
            {
                if (_isPreview != value)
                {
                    _isPreview = value;
                    Notify("IsPreview");
                    Notify("PreviewBadgeVisibility");
                }
            }
        }

        public Visibility PreviewBadgeVisibility
        {
            get { return _isPreview ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Brush FirstColBrush
        {
            get { return _pinned ? AppTheme.Brush(AppTheme.SelectedFgColor) : AppTheme.Brush(AppTheme.TextMainColor); }
        }

        public string DisplayCol0
        {
            get { return (_pinned ? "↑ " : "") + (_col0 ?? ""); }
        }

        public string Col0 { get { return _col0; } set { if (_col0 != value) { _col0 = value ?? ""; Notify("Col0"); Notify("DisplayCol0"); } } }
        public string Col1 { get { return _col1; } set { if (_col1 != value) { _col1 = value ?? ""; Notify("Col1"); } } }
        public string Col2 { get { return _col2; } set { if (_col2 != value) { _col2 = value ?? ""; Notify("Col2"); } } }
        public string Col3 { get { return _col3; } set { if (_col3 != value) { _col3 = value ?? ""; Notify("Col3"); } } }
        public string Col4 { get { return _col4; } set { if (_col4 != value) { _col4 = value ?? ""; Notify("Col4"); } } }
        public string Col5 { get { return _col5; } set { if (_col5 != value) { _col5 = value ?? ""; Notify("Col5"); } } }

        public string GetByIndex(int index)
        {
            switch (index)
            {
                case 0: return DisplayCol0;
                case 1: return _col1;
                case 2: return _col2;
                case 3: return _col3;
                case 4: return _col4;
                case 5: return _col5;
                default: return "";
            }
        }

        public void SetActionVisual(int idx, string text, bool visible, bool enabled, bool muted, Brush bg, Brush fg, Brush border, string helpText)
        {
            Visibility newVis = visible ? Visibility.Visible : Visibility.Collapsed;
            Brush newBg = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledBgColor) : bg;
            Brush newFg = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledFgColor) : fg;
            Brush newBorder = (!enabled || muted) ? AppTheme.Brush(AppTheme.DisabledBorderColor) : border;

            if (ActionBtnText[idx] != text)
            {
                ActionBtnText[idx] = text;
                Notify("ActionText" + idx);
            }
            if (ActionBtnVisible[idx] != newVis)
            {
                ActionBtnVisible[idx] = newVis;
                Notify("ActionVis" + idx);
            }
            if (ActionBtnEnabled[idx] != enabled)
            {
                ActionBtnEnabled[idx] = enabled;
                Notify("ActionEnabled" + idx);
            }
            if (!Equals(ActionBtnBg[idx], newBg))
            {
                ActionBtnBg[idx] = newBg;
                Notify("ActionBg" + idx);
            }
            if (!Equals(ActionBtnFg[idx], newFg))
            {
                ActionBtnFg[idx] = newFg;
                Notify("ActionFg" + idx);
            }
            if (!Equals(ActionBtnBorder[idx], newBorder))
            {
                ActionBtnBorder[idx] = newBorder;
                Notify("ActionBorder" + idx);
            }
            if (ActionBtnToolTip[idx] != helpText)
            {
                ActionBtnToolTip[idx] = helpText;
                Notify("ActionTip" + idx);
            }
        }

        public readonly string[] ActionBtnText = new string[4] { "", "", "", "" };
        public readonly Visibility[] ActionBtnVisible = new Visibility[4] { Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed };
        public readonly bool[] ActionBtnEnabled = new bool[4] { true, true, true, true };
        public readonly Brush[] ActionBtnBg = new Brush[4];
        public readonly Brush[] ActionBtnFg = new Brush[4];
        public readonly Brush[] ActionBtnBorder = new Brush[4];
        public readonly string[] ActionBtnToolTip = new string[4];

        public string ActionText0 { get { return ActionBtnText[0]; } }
        public string ActionText1 { get { return ActionBtnText[1]; } }
        public string ActionText2 { get { return ActionBtnText[2]; } }
        public string ActionText3 { get { return ActionBtnText[3]; } }

        public Visibility ActionVis0 { get { return ActionBtnVisible[0]; } }
        public Visibility ActionVis1 { get { return ActionBtnVisible[1]; } }
        public Visibility ActionVis2 { get { return ActionBtnVisible[2]; } }
        public Visibility ActionVis3 { get { return ActionBtnVisible[3]; } }

        public bool ActionEnabled0 { get { return ActionBtnEnabled[0]; } }
        public bool ActionEnabled1 { get { return ActionBtnEnabled[1]; } }
        public bool ActionEnabled2 { get { return ActionBtnEnabled[2]; } }
        public bool ActionEnabled3 { get { return ActionBtnEnabled[3]; } }

        public Brush ActionBg0 { get { return ActionBtnBg[0]; } }
        public Brush ActionBg1 { get { return ActionBtnBg[1]; } }
        public Brush ActionBg2 { get { return ActionBtnBg[2]; } }
        public Brush ActionBg3 { get { return ActionBtnBg[3]; } }

        public Brush ActionFg0 { get { return ActionBtnFg[0]; } }
        public Brush ActionFg1 { get { return ActionBtnFg[1]; } }
        public Brush ActionFg2 { get { return ActionBtnFg[2]; } }
        public Brush ActionFg3 { get { return ActionBtnFg[3]; } }

        public Brush ActionBorder0 { get { return ActionBtnBorder[0]; } }
        public Brush ActionBorder1 { get { return ActionBtnBorder[1]; } }
        public Brush ActionBorder2 { get { return ActionBtnBorder[2]; } }
        public Brush ActionBorder3 { get { return ActionBtnBorder[3]; } }

        public string ActionTip0 { get { return ActionBtnToolTip[0]; } }
        public string ActionTip1 { get { return ActionBtnToolTip[1]; } }
        public string ActionTip2 { get { return ActionBtnToolTip[2]; } }
        public string ActionTip3 { get { return ActionBtnToolTip[3]; } }

        // Extra properties for SoftwareLibrary rows
        public bool IsMutedRow { get; set; }
        public Brush RowTextBrush
        {
            get
            {
                if (_pinned) return AppTheme.Brush(AppTheme.SelectedFgColor);
                return IsMutedRow ? AppTheme.Brush(AppTheme.TextMutedColor) : AppTheme.Brush(AppTheme.TextMainColor);
            }
        }
        public string RepositoryUrl { get; set; }

        public void Notify(string prop)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(prop));
        }
    }

    public sealed class FrozenActionGrid : UserControl
    {
        private readonly TableColumnDef[] _columns;
        private readonly ActionColumnDef[] _actions;
        private readonly ObservableCollection<SoftwareTableRow> _rows = new ObservableCollection<SoftwareTableRow>();
        private readonly DataGrid _mainGrid;
        private readonly DataGrid _actionGrid;
        private readonly Canvas _editorOverlay;
        private readonly Action<string, string> _invokeAction;
        private readonly Func<bool> _allowed;
        private readonly Func<string, string, bool> _actionVisible;
        private readonly Func<string, string, bool> _actionEnabled;
        private readonly Func<string, string, bool> _actionMuted;
        private readonly Func<string, string, string, string> _actionLabel;
        private readonly Dictionary<string, string> _actionHelp;

        private readonly Func<string, string, KeyValuePair<List<string>, string>> _choiceProvider;
        private readonly Action<string, string, string> _choiceCommit;
        private readonly Func<bool> _choiceAllowed;
        private readonly Func<string, string, string> _textEditValueProvider;
        private readonly Func<string, string, string, bool> _textEditCommit;

        private readonly Func<List<Dictionary<string, object>>> _profilesProvider;
        private readonly Func<bool> _persistFunc;

        private bool _syncingSelection;
        private bool _syncingScroll;
        private ScrollViewer _mainScroll;
        private ScrollViewer _actionScroll;
        private Control _activeEditor;

        private string _sortColumn;
        private bool _sortDescending;
        private int _visibleRows;
        private int _rowHeight = AppConfig.DefaultRowHeight;

        private Func<string, bool> _rowPending;

        public void SetRowPendingCheck(Func<string, bool> rowPending)
        {
            _rowPending = rowPending;
        }

        public event Action<string> SelectionChanged;
        public event Action<string, string> CellDoubleClicked;
        public event Action<string, MouseButtonEventArgs> RowRightClicked;

        public DataGrid MainGrid { get { return _mainGrid; } }
        public ObservableCollection<SoftwareTableRow> Rows { get { return _rows; } }

        public FrozenActionGrid(
            TableColumnDef[] columns,
            ActionColumnDef[] actions,
            int initialVisibleRows,
            int initialRowHeight,
            Action<string, string> invokeAction,
            Func<bool> allowed,
            Func<string, string, bool> actionVisible,
            Func<string, string, bool> actionEnabled,
            Func<string, string, bool> actionMuted,
            Func<string, string, string, string> actionLabel,
            Dictionary<string, string> actionHelp,
            Func<string, string, KeyValuePair<List<string>, string>> choiceProvider,
            Action<string, string, string> choiceCommit,
            Func<bool> choiceAllowed,
            Func<string, string, string> textEditValueProvider,
            Func<string, string, string, bool> textEditCommit,
            Func<List<Dictionary<string, object>>> profilesProvider,
            Func<bool> persistFunc)
        {
            _columns = columns;
            _actions = actions;
            _visibleRows = AppConfig.ClampRows(initialVisibleRows, AppConfig.DefaultPortableRows);
            _rowHeight = AppConfig.ClampRowHeight(initialRowHeight, AppConfig.DefaultRowHeight);
            _invokeAction = invokeAction;
            _allowed = allowed ?? delegate { return true; };
            _actionVisible = actionVisible ?? delegate { return true; };
            _actionEnabled = actionEnabled ?? delegate { return true; };
            _actionMuted = actionMuted ?? delegate { return false; };
            _actionLabel = actionLabel ?? delegate(string r, string a, string d) { return d; };
            _actionHelp = actionHelp ?? new Dictionary<string, string>();
            _choiceProvider = choiceProvider;
            _choiceCommit = choiceCommit;
            _choiceAllowed = choiceAllowed ?? _allowed;
            _textEditValueProvider = textEditValueProvider;
            _textEditCommit = textEditCommit;
            _profilesProvider = profilesProvider;
            _persistFunc = persistFunc;

            Border outer = new Border();
            outer.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            outer.BorderThickness = new Thickness(1);
            outer.CornerRadius = new CornerRadius(6);
            outer.ClipToBounds = true;
            outer.Background = AppTheme.Brush(AppTheme.CardBgColor);

            Grid container = new Grid();
            container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            container.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _mainGrid = CreateBaseGrid();
            _mainGrid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _mainGrid.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _mainGrid.CanUserSortColumns = false;
            _mainGrid.ItemsSource = _rows;
            BuildMainColumns();

            _actionGrid = CreateBaseGrid();
            _actionGrid.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _actionGrid.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _actionGrid.CanUserResizeColumns = false;
            _actionGrid.CanUserSortColumns = false;
            _actionGrid.BorderThickness = new Thickness(1, 0, 0, 0);
            _actionGrid.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            _actionGrid.ItemsSource = _rows;
            BuildActionColumns();

            Grid.SetColumn(_mainGrid, 0);
            Grid.SetColumn(_actionGrid, 1);
            container.Children.Add(_mainGrid);
            container.Children.Add(_actionGrid);

            _editorOverlay = new Canvas();
            _editorOverlay.IsHitTestVisible = true;
            _editorOverlay.Visibility = Visibility.Collapsed;
            Grid.SetColumnSpan(_editorOverlay, 2);
            container.Children.Add(_editorOverlay);

            outer.Child = container;
            Content = outer;

            ApplySizing();

            _mainGrid.SelectionChanged += delegate
            {
                if (_syncingSelection) return;
                _syncingSelection = true;
                try
                {
                    if (_actionGrid.SelectedItem != _mainGrid.SelectedItem)
                    {
                        _actionGrid.SelectedItem = _mainGrid.SelectedItem;
                    }
                }
                finally { _syncingSelection = false; }
                SoftwareTableRow row = _mainGrid.SelectedItem as SoftwareTableRow;
                if (SelectionChanged != null) SelectionChanged(row != null ? row.Id : null);
            };

            _actionGrid.SelectionChanged += delegate
            {
                if (_syncingSelection) return;
                bool changed = false;
                _syncingSelection = true;
                try
                {
                    if (_mainGrid.SelectedItem != _actionGrid.SelectedItem)
                    {
                        CloseEditor();
                        _mainGrid.SelectedItem = _actionGrid.SelectedItem;
                        changed = true;
                    }
                }
                finally { _syncingSelection = false; }
                if (changed && SelectionChanged != null)
                {
                    SoftwareTableRow row = _mainGrid.SelectedItem as SoftwareTableRow;
                    SelectionChanged(row != null ? row.Id : null);
                }
            };

            _mainGrid.Loaded += delegate { HookScrollSync(); };
            _actionGrid.Loaded += delegate { HookScrollSync(); };
            _mainGrid.SizeChanged += delegate { CloseEditor(); };
            _mainGrid.PreviewMouseLeftButtonDown += OnMainMouseDown;
            _mainGrid.PreviewMouseLeftButtonUp += OnMainMouseUp;
            _mainGrid.MouseDoubleClick += OnMainDoubleClick;
            _mainGrid.PreviewMouseRightButtonUp += OnMainRightClick;
            _mainGrid.AddHandler(DataGridColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        }

        private DataGrid CreateBaseGrid()
        {
            DataGrid dg = new DataGrid();
            dg.AutoGenerateColumns = false;
            dg.IsReadOnly = true;
            dg.SelectionMode = DataGridSelectionMode.Single;
            dg.SelectionUnit = DataGridSelectionUnit.FullRow;
            dg.HeadersVisibility = DataGridHeadersVisibility.Column;
            dg.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            dg.HorizontalGridLinesBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            dg.Background = AppTheme.Brush(AppTheme.CardBgColor);
            dg.BorderThickness = new Thickness(0);
            dg.CanUserAddRows = false;
            dg.CanUserDeleteRows = false;
            dg.CanUserReorderColumns = false;
            dg.EnableRowVirtualization = false;
            dg.ColumnHeaderHeight = 32;
            dg.RowHeight = _rowHeight;
            return dg;
        }

        private void BuildMainColumns()
        {
            for (int i = 0; i < _columns.Length; i++)
            {
                TableColumnDef def = _columns[i];
                int colIdx = i;
                DataGridTemplateColumn col = new DataGridTemplateColumn();
                col.Header = def.Title;
                col.MinWidth = def.MinWidth;
                col.Width = def.Stretch ? new DataGridLength(def.Width, DataGridLengthUnitType.Star) : new DataGridLength(def.Width, DataGridLengthUnitType.Pixel);

                DataTemplate tpl = new DataTemplate();
                FrameworkElementFactory rootFactory = new FrameworkElementFactory(typeof(Grid));
                if (def.HasUpdateBadge)
                {
                    FrameworkElementFactory sp = new FrameworkElementFactory(typeof(StackPanel));
                    sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                    sp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                    sp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

                    FrameworkElementFactory dot = new FrameworkElementFactory(typeof(Ellipse));
                    dot.SetValue(FrameworkElement.WidthProperty, 7.0);
                    dot.SetValue(FrameworkElement.HeightProperty, 7.0);
                    dot.SetValue(Shape.FillProperty, AppTheme.Brush(AppTheme.BadgeDotColor));
                    dot.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));
                    dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    dot.SetBinding(UIElement.VisibilityProperty, new Binding("UpdateBadgeVisibility"));
                    dot.SetValue(FrameworkElement.ToolTipProperty, "检测到新版本，可点击行右侧按钮进行升级更新。");
                    sp.AppendChild(dot);

                    FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
                    tb.SetBinding(TextBlock.TextProperty, new Binding("Col" + colIdx));
                    tb.SetBinding(TextBlock.ForegroundProperty, new Binding("RowTextBrush"));
                    tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                    tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    sp.AppendChild(tb);

                    rootFactory.AppendChild(sp);
                }
                else if (def.HasPreviewBadge)
                {
                    FrameworkElementFactory dp = new FrameworkElementFactory(typeof(DockPanel));
                    dp.SetValue(DockPanel.LastChildFillProperty, true);
                    dp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                    dp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

                    FrameworkElementFactory pill = new FrameworkElementFactory(typeof(Border));
                    pill.SetValue(DockPanel.DockProperty, Dock.Right);
                    pill.SetValue(Border.BackgroundProperty, AppTheme.Brush(AppTheme.WarningBgColor));
                    pill.SetValue(Border.BorderBrushProperty, AppTheme.Brush(AppTheme.WarningBorderColor));
                    pill.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                    pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
                    pill.SetValue(Border.PaddingProperty, new Thickness(4, 0, 4, 0));
                    pill.SetValue(FrameworkElement.MarginProperty, new Thickness(5, 0, 0, 0));
                    pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    pill.SetBinding(UIElement.VisibilityProperty, new Binding("PreviewBadgeVisibility"));
                    pill.SetValue(FrameworkElement.ToolTipProperty, "预发布版本（Pre-release / Preview）");

                    FrameworkElementFactory pillText = new FrameworkElementFactory(typeof(TextBlock));
                    pillText.SetValue(TextBlock.TextProperty, "PRE");
                    pillText.SetValue(TextBlock.FontSizeProperty, 9.5);
                    pillText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
                    pillText.SetValue(TextBlock.ForegroundProperty, AppTheme.Brush(AppTheme.WarningColor));
                    pillText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    pill.AppendChild(pillText);

                    dp.AppendChild(pill);

                    FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
                    tb.SetBinding(TextBlock.TextProperty, new Binding("Col" + colIdx));
                    tb.SetBinding(TextBlock.ForegroundProperty, new Binding("RowTextBrush"));
                    tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                    tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    dp.AppendChild(tb);

                    rootFactory.AppendChild(dp);
                }
                else
                {
                    FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
                    tb.SetBinding(TextBlock.TextProperty, new Binding(colIdx == 0 ? "DisplayCol0" : ("Col" + colIdx)));
                    if (colIdx == 0)
                    {
                        tb.SetBinding(TextBlock.ForegroundProperty, new Binding("FirstColBrush"));
                    }
                    else
                    {
                        tb.SetBinding(TextBlock.ForegroundProperty, new Binding("RowTextBrush"));
                    }
                    tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                    tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                    tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                    rootFactory.AppendChild(tb);
                }
                tpl.VisualTree = rootFactory;
                col.CellTemplate = tpl;
                _mainGrid.Columns.Add(col);
            }
        }

        private void BuildActionColumns()
        {
            double totalWidth = 0;
            for (int i = 0; i < _actions.Length; i++)
            {
                ActionColumnDef act = _actions[i];
                int actIdx = i;
                totalWidth += act.Width;
                DataGridTemplateColumn col = new DataGridTemplateColumn();
                col.Header = act.DefaultLabel;
                col.Width = new DataGridLength(act.Width, DataGridLengthUnitType.Pixel);

                DataTemplate tpl = new DataTemplate();
                FrameworkElementFactory btn = new FrameworkElementFactory(typeof(Button));
                object btnStyle = Application.Current != null ? Application.Current.TryFindResource("RowActionButton") : null;
                if (btnStyle is Style) btn.SetValue(FrameworkElement.StyleProperty, btnStyle);
                btn.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 3, 3, 3));
                btn.SetBinding(ContentControl.ContentProperty, new Binding("ActionText" + actIdx));
                btn.SetBinding(UIElement.VisibilityProperty, new Binding("ActionVis" + actIdx));
                btn.SetBinding(UIElement.IsEnabledProperty, new Binding("ActionEnabled" + actIdx));
                btn.SetBinding(Control.BackgroundProperty, new Binding("ActionBg" + actIdx));
                btn.SetBinding(Control.ForegroundProperty, new Binding("ActionFg" + actIdx));
                btn.SetBinding(Control.BorderBrushProperty, new Binding("ActionBorder" + actIdx));
                btn.SetBinding(FrameworkElement.ToolTipProperty, new Binding("ActionTip" + actIdx));
                btn.SetValue(FrameworkElement.TagProperty, act.Key);
                btn.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnActionButtonClick));

                tpl.VisualTree = btn;
                col.CellTemplate = tpl;
                _actionGrid.Columns.Add(col);
            }
            _actionGrid.Width = totalWidth + SystemParameters.VerticalScrollBarWidth + 2;
        }

        private void OnActionButtonClick(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null) return;
            string actionKey = btn.Tag as string;
            SoftwareTableRow row = btn.DataContext as SoftwareTableRow;
            if (row == null || string.IsNullOrEmpty(actionKey)) return;
            if (!_allowed() || !_actionVisible(row.Id, actionKey) || !_actionEnabled(row.Id, actionKey)) return;
            CloseEditor();
            SelectRow(row.Id);
            if (_invokeAction != null) _invokeAction(row.Id, actionKey);
        }

        private void HookScrollSync()
        {
            if (_mainScroll == null) _mainScroll = FindVisualChild<ScrollViewer>(_mainGrid);
            if (_actionScroll == null) _actionScroll = FindVisualChild<ScrollViewer>(_actionGrid);
            if (_mainScroll != null && _actionScroll != null)
            {
                _mainScroll.ScrollChanged -= OnMainScrollChanged;
                _mainScroll.ScrollChanged += OnMainScrollChanged;
                _actionScroll.ScrollChanged -= OnActionScrollChanged;
                _actionScroll.ScrollChanged += OnActionScrollChanged;
            }
        }

        private void OnMainScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll || _actionScroll == null) return;
            if (Math.Abs(e.VerticalChange) > 0.01)
            {
                _syncingScroll = true;
                try
                {
                    CloseEditor();
                    _actionScroll.ScrollToVerticalOffset(e.VerticalOffset);
                }
                finally { _syncingScroll = false; }
            }
            else if (Math.Abs(e.HorizontalChange) > 0.01)
            {
                CloseEditor();
            }
        }

        private void OnActionScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll || _mainScroll == null) return;
            if (Math.Abs(e.VerticalChange) > 0.01)
            {
                _syncingScroll = true;
                try
                {
                    CloseEditor();
                    _mainScroll.ScrollToVerticalOffset(e.VerticalOffset);
                }
                finally { _syncingScroll = false; }
            }
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T typed = child as T;
                if (typed != null) return typed;
                T deeper = FindVisualChild<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        public int VisibleRows { get { return _visibleRows; } }
        public int RowHeightPx { get { return _rowHeight; } }

        public void SetVisibleRows(int rows)
        {
            _visibleRows = AppConfig.ClampRows(rows, AppConfig.DefaultPortableRows);
            ApplySizing();
        }

        public void SetRowHeight(int height)
        {
            _rowHeight = AppConfig.ClampRowHeight(height, AppConfig.DefaultRowHeight);
            _mainGrid.RowHeight = _rowHeight;
            _actionGrid.RowHeight = _rowHeight;
            ApplySizing();
        }

        private void ApplySizing()
        {
            double hScroll = SystemParameters.HorizontalScrollBarHeight;
            double totalHeight = 32 + (_visibleRows * _rowHeight) + hScroll + 4;
            _mainGrid.Height = totalHeight;
            _actionGrid.Height = totalHeight;
        }

        public string SelectedId
        {
            get
            {
                SoftwareTableRow row = _mainGrid.SelectedItem as SoftwareTableRow;
                return row != null ? row.Id : null;
            }
        }

        public void SelectRow(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                _mainGrid.SelectedItem = null;
                return;
            }
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Id == id)
                {
                    _mainGrid.SelectedItem = _rows[i];
                    _mainGrid.ScrollIntoView(_rows[i]);
                    return;
                }
            }
        }

        public void UpsertRow(string id, string[] values, bool installed, bool pinned, bool hasUpdate)
        {
            UpsertRow(id, values, installed, pinned, hasUpdate, false);
        }

        public void UpsertRow(string id, string[] values, bool installed, bool pinned, bool hasUpdate, bool isPreview)
        {
            UpsertRow(id, values, installed, pinned, hasUpdate, isPreview, false);
        }

        public void UpsertRow(string id, string[] values, bool installed, bool pinned, bool hasUpdate, bool isPreview, bool deferRefresh)
        {
            SoftwareTableRow row = null;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Id == id)
                {
                    row = _rows[i];
                    break;
                }
            }
            bool isNew = row == null;
            if (isNew)
            {
                row = new SoftwareTableRow();
                row.Id = id;
            }
            row.Pinned = pinned;
            row.Installed = installed;
            row.HasUpdate = hasUpdate;
            row.IsPreview = isPreview;
            if (values != null)
            {
                if (values.Length > 0) row.Col0 = values[0];
                if (values.Length > 1) row.Col1 = values[1];
                if (values.Length > 2) row.Col2 = values[2];
                if (values.Length > 3) row.Col3 = values[3];
                if (values.Length > 4) row.Col4 = values[4];
                if (values.Length > 5) row.Col5 = values[5];
            }
            if (!deferRefresh) RefreshRowActions(row);
            if (isNew) _rows.Add(row);
        }

        public void RemoveMissingRows(HashSet<string> keepIds)
        {
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                if (!keepIds.Contains(_rows[i].Id))
                {
                    _rows.RemoveAt(i);
                }
            }
        }

        public void RemoveRow(string id)
        {
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                if (_rows[i].Id == id)
                {
                    _rows.RemoveAt(i);
                }
            }
        }

        public void RefreshAllActions()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                RefreshRowActions(_rows[i]);
            }
        }

        public void RefreshRowActions(SoftwareTableRow row)
        {
            bool globalAllowed = _allowed();
            for (int i = 0; i < _actions.Length && i < 4; i++)
            {
                ActionColumnDef act = _actions[i];
                bool vis = _actionVisible(row.Id, act.Key);
                bool en = globalAllowed && _actionEnabled(row.Id, act.Key);
                bool muted = _actionMuted(row.Id, act.Key);
                string label = _actionLabel(row.Id, act.Key, act.DefaultLabel);
                string tip;
                _actionHelp.TryGetValue(act.Key, out tip);
                Brush bg, fg, bd;
                ActionPalette(act.Key, label, out bg, out fg, out bd);
                row.SetActionVisual(i, label, vis, en, muted, bg, fg, bd, tip);
            }
        }

        public void RefreshRowActionsById(string id)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Id == id)
                {
                    RefreshRowActions(_rows[i]);
                    return;
                }
            }
        }

        private static void ActionPalette(string action, string label, out Brush bg, out Brush fg, out Brush border)
        {
            if (label == "升级")
            {
                bg = AppTheme.Brush(AppTheme.PrimaryColor);
                fg = AppTheme.Brush(AppTheme.PrimaryInkColor);
                border = AppTheme.Brush(AppTheme.PrimaryDeepColor);
            }
            else if (label == "检查中" || label == "下载中" || label == "排队中" || label == "暂停" || label == "继续")
            {
                bg = AppTheme.Brush(AppTheme.WarningBgColor);
                fg = AppTheme.Brush(AppTheme.WarningColor);
                border = AppTheme.Brush(AppTheme.WarningBorderColor);
            }
            else if (label == "重装")
            {
                bg = AppTheme.Brush(AppTheme.SurfaceTintColor);
                fg = AppTheme.Brush(AppTheme.TextBodyColor);
                border = AppTheme.Brush(AppTheme.BorderColor);
            }
            else if (action == "install" || action == "update" || action == "download" || action == "add")
            {
                bg = AppTheme.Brush(AppTheme.SelectedBgColor);
                fg = AppTheme.Brush(AppTheme.PrimaryDeepColor);
                border = AppTheme.Brush(AppTheme.SelectedBorderColor);
            }
            else if (action == "uninstall" || action == "clear" || action == "remove")
            {
                bg = AppTheme.Brush(AppTheme.DangerBgColor);
                fg = AppTheme.Brush(AppTheme.DangerTextColor);
                border = AppTheme.Brush(AppTheme.DangerBorderColor);
            }
            else
            {
                bg = AppTheme.Brush(AppTheme.CardBgColor);
                fg = AppTheme.Brush(AppTheme.TextBodyColor);
                border = AppTheme.Brush(AppTheme.BorderColor);
            }
        }

        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            DataGridColumnHeader header = e.OriginalSource as DataGridColumnHeader;
            if (header == null || header.Column == null) return;
            int idx = _mainGrid.Columns.IndexOf(header.Column);
            if (idx < 0 || idx >= _columns.Length) return;
            if (!_allowed()) return;
            CloseEditor();
            string colKey = _columns[idx].Key;
            if (_sortColumn == colKey) _sortDescending = !_sortDescending;
            else
            {
                _sortColumn = colKey;
                _sortDescending = false;
            }
            ApplyOrder();
        }

        public void ApplyOrder()
        {
            if (_profilesProvider == null) return;
            List<Dictionary<string, object>> profiles = _profilesProvider();
            Dictionary<string, int> orderIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            Dictionary<string, bool> pinnedMap = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (int i = 0; i < profiles.Count; i++)
            {
                string id = JsonUtil.GetString(profiles[i], "id", "");
                orderIndex[id] = i;
                bool p;
                pinnedMap[id] = JsonUtil.TryGetExactBool(profiles[i], "pinned", out p) && p;
            }
            string selected = SelectedId;

            int sortColIdx = -1;
            if (!string.IsNullOrEmpty(_sortColumn))
            {
                for (int i = 0; i < _columns.Length; i++)
                {
                    if (_columns[i].Key == _sortColumn) { sortColIdx = i; break; }
                }
            }

            List<SoftwareTableRow> sorted = new List<SoftwareTableRow>(_rows);
            for (int i = 0; i < sorted.Count; i++)
            {
                bool isPinned;
                sorted[i].Pinned = pinnedMap.TryGetValue(sorted[i].Id, out isPinned) && isPinned;
            }

            sorted.Sort(delegate(SoftwareTableRow a, SoftwareTableRow b)
            {
                if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;
                if (a.Installed != b.Installed) return a.Installed ? -1 : 1;
                if (sortColIdx >= 0)
                {
                    int cmp = VersionUtil.CompareTableCell(a.GetByIndex(sortColIdx), b.GetByIndex(sortColIdx), _sortColumn);
                    if (cmp != 0) return _sortDescending ? -cmp : cmp;
                }
                int ia = orderIndex.ContainsKey(a.Id) ? orderIndex[a.Id] : int.MaxValue;
                int ib = orderIndex.ContainsKey(b.Id) ? orderIndex[b.Id] : int.MaxValue;
                return ia.CompareTo(ib);
            });

            _syncingSelection = true;
            try
            {
                for (int targetIdx = 0; targetIdx < sorted.Count; targetIdx++)
                {
                    int curIdx = _rows.IndexOf(sorted[targetIdx]);
                    if (curIdx >= 0 && curIdx != targetIdx)
                    {
                        _rows.Move(curIdx, targetIdx);
                    }
                }
                if (!string.IsNullOrEmpty(selected))
                {
                    SelectRow(selected);
                }
                if (_actionGrid.SelectedItem != _mainGrid.SelectedItem)
                {
                    _actionGrid.SelectedItem = _mainGrid.SelectedItem;
                }
            }
            finally { _syncingSelection = false; }
            if (SelectedId != selected && SelectionChanged != null)
            {
                SelectionChanged(SelectedId);
            }

            for (int i = 0; i < _columns.Length; i++)
            {
                string suffix = (_columns[i].Key == _sortColumn) ? (_sortDescending ? " ▼" : " ▲") : "";
                _mainGrid.Columns[i].Header = _columns[i].Title + suffix;
            }
            RefreshAllActions();
        }

        public void TogglePin(string rowId)
        {
            if (!_allowed() || _profilesProvider == null) return;
            if (_rowPending != null && _rowPending(rowId)) return;
            List<Dictionary<string, object>> profiles = _profilesProvider();
            Dictionary<string, object> prof = null;
            for (int i = 0; i < profiles.Count; i++)
            {
                if (JsonUtil.GetString(profiles[i], "id", "") == rowId)
                {
                    prof = profiles[i];
                    break;
                }
            }
            if (prof == null) return;
            CloseEditor();
            bool oldVal;
            bool wasPinned = JsonUtil.TryGetExactBool(prof, "pinned", out oldVal) && oldVal;
            prof["pinned"] = !wasPinned;
            if (_persistFunc != null && !_persistFunc())
            {
                prof["pinned"] = wasPinned;
            }
            ApplyOrder();
        }

        public void AddPinMenuItem(ContextMenu menu, string rowId)
        {
            if (_profilesProvider == null) return;
            List<Dictionary<string, object>> profiles = _profilesProvider();
            bool pinned = false;
            for (int i = 0; i < profiles.Count; i++)
            {
                if (JsonUtil.GetString(profiles[i], "id", "") == rowId)
                {
                    bool p;
                    pinned = JsonUtil.TryGetExactBool(profiles[i], "pinned", out p) && p;
                    break;
                }
            }
            MenuItem item = new MenuItem { Header = pinned ? "取消置顶" : "置顶此行" };
            item.Click += delegate { TogglePin(rowId); };
            menu.Items.Add(item);
            menu.Items.Add(new Separator());
        }

        // Inline choice & double-click editor
        public void CloseEditor()
        {
            if (_activeEditor != null)
            {
                _editorOverlay.Children.Clear();
                _editorOverlay.Visibility = Visibility.Collapsed;
                _activeEditor = null;
            }
        }

        private void OnMainMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_activeEditor != null)
            {
                CloseEditor();
            }
        }

        private void OnMainMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_choiceProvider == null || !_choiceAllowed()) return;
            DependencyObject dep = e.OriginalSource as DependencyObject;
            DataGridCell cell = FindParent<DataGridCell>(dep);
            if (cell == null) return;
            DataGridRow rowObj = FindParent<DataGridRow>(cell);
            if (rowObj == null) return;
            SoftwareTableRow row = rowObj.Item as SoftwareTableRow;
            if (row == null) return;
            int colIdx = cell.Column != null ? _mainGrid.Columns.IndexOf(cell.Column) : -1;
            if (colIdx < 0 || colIdx >= _columns.Length) return;
            string colKey = _columns[colIdx].Key;

            KeyValuePair<List<string>, string> choices = _choiceProvider(row.Id, colKey);
            if (choices.Key == null || choices.Key.Count == 0) return;

            Point pt = cell.TranslatePoint(new Point(0, 0), _mainGrid);
            ComboBox cb = new ComboBox();
            cb.Width = Math.Max(60, cell.ActualWidth);
            cb.Height = Math.Max(24, cell.ActualHeight);
            for (int i = 0; i < choices.Key.Count; i++) cb.Items.Add(choices.Key[i]);
            cb.SelectedItem = choices.Value;
            cb.IsDropDownOpen = true;
            bool committed = false;
            cb.SelectionChanged += delegate
            {
                committed = true;
                string val = cb.SelectedItem as string;
                CloseEditor();
                if (val != null && _choiceCommit != null) _choiceCommit(row.Id, colKey, val);
            };
            cb.DropDownClosed += delegate
            {
                if (!committed)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!committed) CloseEditor();
                    }));
                }
            };
            cb.PreviewKeyDown += delegate(object ks, KeyEventArgs ke)
            {
                if (ke.Key == Key.Escape) { CloseEditor(); ke.Handled = true; }
            };
            Canvas.SetLeft(cb, pt.X);
            Canvas.SetTop(cb, pt.Y);
            _editorOverlay.Children.Clear();
            _editorOverlay.Children.Add(cb);
            _editorOverlay.Visibility = Visibility.Visible;
            _activeEditor = cb;
            cb.Focus();
        }

        private void OnMainDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DependencyObject dep = e.OriginalSource as DependencyObject;
            DataGridCell cell = FindParent<DataGridCell>(dep);
            if (cell == null) return;
            DataGridRow rowObj = FindParent<DataGridRow>(cell);
            if (rowObj == null) return;
            SoftwareTableRow row = rowObj.Item as SoftwareTableRow;
            if (row == null) return;
            int colIdx = cell.Column != null ? _mainGrid.Columns.IndexOf(cell.Column) : -1;
            if (colIdx < 0 || colIdx >= _columns.Length) return;
            string colKey = _columns[colIdx].Key;

            if (CellDoubleClicked != null) CellDoubleClicked(row.Id, colKey);

            if (_textEditValueProvider == null || !_allowed()) return;
            string currentVal = _textEditValueProvider(row.Id, colKey);
            if (currentVal == null) return;

            CloseEditor();
            Point pt = cell.TranslatePoint(new Point(0, 0), _mainGrid);
            TextBox tb = new TextBox();
            tb.Text = currentVal;
            tb.Width = Math.Max(80, cell.ActualWidth);
            tb.Height = Math.Max(24, cell.ActualHeight);
            tb.HorizontalContentAlignment = HorizontalAlignment.Center;
            tb.LostKeyboardFocus += delegate { CloseEditor(); };
            tb.PreviewKeyDown += delegate(object ks, KeyEventArgs ke)
            {
                if (ke.Key == Key.Return)
                {
                    if (_textEditCommit != null && _textEditCommit(row.Id, colKey, tb.Text.Trim()))
                    {
                        CloseEditor();
                    }
                    ke.Handled = true;
                }
                else if (ke.Key == Key.Escape)
                {
                    CloseEditor();
                    ke.Handled = true;
                }
            };
            Canvas.SetLeft(tb, pt.X);
            Canvas.SetTop(tb, pt.Y);
            _editorOverlay.Children.Clear();
            _editorOverlay.Children.Add(tb);
            _editorOverlay.Visibility = Visibility.Visible;
            _activeEditor = tb;
            tb.Focus();
            tb.SelectAll();
        }

        private void OnMainRightClick(object sender, MouseButtonEventArgs e)
        {
            CloseEditor();
            DependencyObject dep = e.OriginalSource as DependencyObject;
            DataGridRow rowObj = FindParent<DataGridRow>(dep);
            string rowId = null;
            if (rowObj != null)
            {
                SoftwareTableRow row = rowObj.Item as SoftwareTableRow;
                if (row != null)
                {
                    rowId = row.Id;
                    SelectRow(rowId);
                }
            }
            if (RowRightClicked != null) RowRightClicked(rowId, e);
        }

        private static T FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject cur = child;
            while (cur != null)
            {
                T typed = cur as T;
                if (typed != null) return typed;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }
    }

    public sealed class TableResizerControl : UserControl
    {
        private readonly FrozenActionGrid _grid;
        private readonly Action<int> _saveHeight;
        private readonly Action<int, bool> _setRowHeight;
        private readonly Func<int> _getRowHeight;
        private readonly int _defaultRows;
        private readonly Border _bar;
        private readonly Border _handle;
        private bool _dragging;
        private double _startScreenY;
        private int _startRows;

        public TableResizerControl(FrozenActionGrid grid, Action<int> saveHeight, Action<int, bool> setRowHeight, Func<int> getRowHeight, int defaultRows)
        {
            _grid = grid;
            _saveHeight = saveHeight;
            _setRowHeight = setRowHeight;
            _getRowHeight = getRowHeight;
            _defaultRows = defaultRows;

            _bar = new Border();
            _bar.Height = 10;
            _bar.Background = AppTheme.Brush(AppTheme.WindowBgColor);
            _bar.Cursor = Cursors.SizeNS;
            _handle = new Border();
            _handle.Width = 38;
            _handle.Height = 3;
            _handle.CornerRadius = new CornerRadius(2);
            _handle.Background = AppTheme.Brush(AppTheme.BorderColor);
            _handle.HorizontalAlignment = HorizontalAlignment.Center;
            _handle.VerticalAlignment = VerticalAlignment.Center;
            _bar.Child = _handle;
            Content = _bar;

            HelpHintHelper.Attach(_bar, "上下拖动调整列表高度，双击自适应内容行数。");

            _bar.MouseEnter += delegate { if (!_dragging) { _handle.Background = AppTheme.Brush(AppTheme.PrimaryColor); _bar.Background = AppTheme.Brush(AppTheme.SurfaceWellColor); } };
            _bar.MouseLeave += delegate { if (!_dragging) { _handle.Background = AppTheme.Brush(AppTheme.BorderColor); _bar.Background = AppTheme.Brush(AppTheme.WindowBgColor); } };
            _bar.MouseLeftButtonDown += OnDown;
            _bar.MouseMove += OnMove;
            _bar.MouseLeftButtonUp += OnUp;
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                AutoFitRows();
                e.Handled = true;
                return;
            }
            _dragging = true;
            _startScreenY = PointToScreen(e.GetPosition(this)).Y;
            _startRows = _grid.VisibleRows;
            _handle.Background = AppTheme.Brush(AppTheme.PrimaryColor);
            _bar.CaptureMouse();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            double curY = PointToScreen(e.GetPosition(this)).Y;
            double dy = curY - _startScreenY;
            int rh = _getRowHeight != null ? _getRowHeight() : AppConfig.DefaultRowHeight;
            int deltaRows = (int)Math.Round(dy / Math.Max(1, rh));
            int target = Math.Max(AppConfig.MinTableRows, Math.Min(AppConfig.MaxTableRows, _startRows + deltaRows));
            if (target != _grid.VisibleRows)
            {
                _grid.SetVisibleRows(target);
            }
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _bar.ReleaseMouseCapture();
            _handle.Background = AppTheme.Brush(AppTheme.BorderColor);
            _bar.Background = AppTheme.Brush(AppTheme.WindowBgColor);
            if (_saveHeight != null) _saveHeight(_grid.VisibleRows);
        }

        public void AutoFitRows()
        {
            int count = _grid.Rows.Count;
            int target = count > 0 ? Math.Max(AppConfig.MinTableRows, Math.Min(AppConfig.MaxTableRows, count)) : _defaultRows;
            if (_grid.VisibleRows == target) target = _defaultRows;
            _grid.SetVisibleRows(target);
            if (_saveHeight != null) _saveHeight(target);
        }

        public void AdjustRows(int delta)
        {
            int target = Math.Max(AppConfig.MinTableRows, Math.Min(AppConfig.MaxTableRows, _grid.VisibleRows + delta));
            _grid.SetVisibleRows(target);
            if (_saveHeight != null) _saveHeight(target);
        }

        public void AddContextMenuItems(ContextMenu menu)
        {
            MenuItem heightMenu = new MenuItem { Header = "列表显示高度" };
            MenuItem autoItem = new MenuItem { Header = "自适应内容行数" };
            autoItem.Click += delegate { AutoFitRows(); };
            MenuItem incItem = new MenuItem { Header = "加高 (+2 行)" };
            incItem.Click += delegate { AdjustRows(2); };
            MenuItem decItem = new MenuItem { Header = "降低 (-2 行)" };
            decItem.Click += delegate { AdjustRows(-2); };
            MenuItem defItem = new MenuItem { Header = string.Format(CultureInfo.InvariantCulture, "恢复默认高度 ({0} 行)", _defaultRows) };
            defItem.Click += delegate { _grid.SetVisibleRows(_defaultRows); if (_saveHeight != null) _saveHeight(_defaultRows); };
            heightMenu.Items.Add(autoItem);
            heightMenu.Items.Add(incItem);
            heightMenu.Items.Add(decItem);
            heightMenu.Items.Add(defItem);
            menu.Items.Add(heightMenu);

            if (_setRowHeight != null)
            {
                MenuItem rowMenu = new MenuItem { Header = "表格行高间距" };
                int curRh = _getRowHeight != null ? _getRowHeight() : AppConfig.DefaultRowHeight;
                for (int i = 0; i < AppConfig.RowHeightPresets.Length; i++)
                {
                    int rh = AppConfig.RowHeightPresets[i].Key;
                    string label = AppConfig.RowHeightPresets[i].Value;
                    MenuItem preset = new MenuItem { Header = (curRh == rh ? "✓ " : "  ") + label };
                    preset.Click += delegate { _setRowHeight(rh, true); };
                    rowMenu.Items.Add(preset);
                }
                menu.Items.Add(rowMenu);
            }
        }
    }

    public sealed class AssociateInstalledWindow : Window
    {
        public AssociateInstalledWindow(Window owner, string profileName, List<InstalledRecord> snapshot, Func<InstalledRecord, bool> onConfirm)
        {
            Title = "关联已安装软件 — " + profileName;
            Owner = owner;
            Width = 850;
            Height = 440;
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            DialogPositioner.CenterToOwner(this, owner);

            Grid root = new Grid();
            root.Margin = new Thickness(14);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock tip = new TextBlock();
            tip.Text = "选择本机已安装的软件，关联后自动读取其版本和安装位置。名称不同也可以手动关联。";
            Grid.SetRow(tip, 0);
            root.Children.Add(tip);

            TextBox searchBox = new TextBox();
            searchBox.Margin = new Thickness(0, 8, 0, 8);
            Grid.SetRow(searchBox, 1);
            root.Children.Add(searchBox);

            ObservableCollection<SoftwareTableRow> rows = new ObservableCollection<SoftwareTableRow>();
            Dictionary<string, InstalledRecord> byId = new Dictionary<string, InstalledRecord>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Count; i++) byId[snapshot[i].Id] = snapshot[i];

            DataGrid grid = new DataGrid();
            grid.AutoGenerateColumns = false;
            grid.IsReadOnly = true;
            grid.SelectionMode = DataGridSelectionMode.Single;
            grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            grid.HorizontalGridLinesBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            grid.Background = AppTheme.Brush(AppTheme.CardBgColor);
            grid.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            grid.BorderThickness = new Thickness(1);
            grid.RowHeight = 30;
            grid.ItemsSource = rows;

            grid.Columns.Add(BuildTextColumn("已安装软件", "Col0", 240, false));
            grid.Columns.Add(BuildTextColumn("版本", "Col1", 110, false));
            grid.Columns.Add(BuildTextColumn("安装目录", "Col2", 420, true));

            Grid.SetRow(grid, 2);
            root.Children.Add(grid);

            Button confirmBtn = new Button();
            confirmBtn.Content = "关联所选软件";
            object pStyle = Application.Current != null ? Application.Current.TryFindResource("PrimaryButton") : null;
            if (pStyle is Style) confirmBtn.Style = (Style)pStyle;
            confirmBtn.HorizontalAlignment = HorizontalAlignment.Right;
            confirmBtn.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(confirmBtn, 3);
            root.Children.Add(confirmBtn);

            Content = root;

            Action populate = delegate
            {
                rows.Clear();
                string q = (searchBox.Text ?? "").Trim().ToLowerInvariant();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    InstalledRecord rec = snapshot[i];
                    if (string.IsNullOrEmpty(q) || rec.Name.ToLowerInvariant().Contains(q))
                    {
                        SoftwareTableRow r = new SoftwareTableRow();
                        r.Id = rec.Id;
                        r.Col0 = rec.Name;
                        r.Col1 = string.IsNullOrEmpty(rec.Version) ? "未知" : rec.Version;
                        r.Col2 = string.IsNullOrEmpty(rec.Directory) ? "未知" : rec.Directory;
                        rows.Add(r);
                    }
                }
            };

            Action confirm = delegate
            {
                SoftwareTableRow sel = grid.SelectedItem as SoftwareTableRow;
                if (sel == null) return;
                InstalledRecord rec;
                if (byId.TryGetValue(sel.Id, out rec) && onConfirm(rec))
                {
                    Close();
                }
            };

            populate();
            searchBox.TextChanged += delegate { populate(); };
            grid.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                if (grid.SelectedItem != null) confirm();
            };
            confirmBtn.Click += delegate { confirm(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
            Loaded += delegate { searchBox.Focus(); };
        }

        private static DataGridTemplateColumn BuildTextColumn(string header, string bindingPath, double width, bool star)
        {
            DataGridTemplateColumn col = new DataGridTemplateColumn();
            col.Header = header;
            col.Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width, DataGridLengthUnitType.Pixel);
            DataTemplate tpl = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(bindingPath));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tpl.VisualTree = tb;
            col.CellTemplate = tpl;
            return col;
        }
    }

    public sealed class SoftwareLibraryWindow : Window
    {
        private readonly Func<CatalogEntry, Window, bool> _addFunc;
        private readonly Func<string, bool> _containsFunc;
        private readonly Func<bool> _allowedFunc;
        private readonly Func<NetworkRoute> _routeProvider;
        private readonly bool _portable;
        private readonly string _targetName;

        private readonly List<CatalogEntry> _entries;
        private List<CatalogEntry> _remoteEntries = new List<CatalogEntry>();
        private int _remoteTotal = 0;
        private readonly Dictionary<string, SearchResult> _searchCache = new Dictionary<string, SearchResult>(StringComparer.Ordinal);
        private Dictionary<string, CatalogEntry> _byId = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);

        private int _searchToken = 0;
        private bool _searchRunning = false;
        private KeyValuePair<string, int>? _pendingSearch = null;
        private readonly DispatcherTimer _debounceTimer;

        private readonly ComboBox _categoryBox;
        private readonly TextBox _queryBox;
        private readonly CheckBox _githubCheck;
        private readonly Button _searchBtn;
        private readonly TextBlock _statusText;
        private readonly Button _addSelectedBtn;
        private readonly ObservableCollection<SoftwareTableRow> _rows = new ObservableCollection<SoftwareTableRow>();
        private readonly DataGrid _grid;

        public SoftwareLibraryWindow(
            Window owner,
            Func<CatalogEntry, Window, bool> addFunc,
            Func<string, bool> containsFunc,
            Func<bool> allowedFunc,
            Func<NetworkRoute> routeProvider,
            bool portable)
        {
            _addFunc = addFunc;
            _containsFunc = containsFunc;
            _allowedFunc = allowedFunc;
            _routeProvider = routeProvider;
            _portable = portable;
            _targetName = portable ? "免安装软件" : "安装向导软件";
            _entries = SoftwareCatalog.CatalogEntries();

            Title = "软件库";
            Owner = owner;
            Width = Math.Min(1080, SystemParameters.WorkArea.Width - 64);
            Height = Math.Min(640, SystemParameters.WorkArea.Height - 96);
            Background = AppTheme.Brush(AppTheme.WindowBgColor);
            AppTheme.ApplyWindowRendering(this);
            if (owner != null && owner.Icon != null) Icon = owner.Icon;
            DialogPositioner.CenterToOwner(this, owner);

            _debounceTimer = new DispatcherTimer();
            _debounceTimer.Interval = TimeSpan.FromSeconds(GitHubBackend.SearchIntervalSeconds);
            _debounceTimer.Tick += OnDebounceTick;

            Grid root = new Grid();
            root.Margin = new Thickness(16);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Toolbar
            Grid toolbar = new Grid();
            toolbar.Margin = new Thickness(0, 0, 0, 10);
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock catLbl = new TextBlock { Text = "分类：", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(catLbl, 0);
            toolbar.Children.Add(catLbl);

            _categoryBox = new ComboBox { Width = 150 };
            _categoryBox.Items.Add("全部");
            List<string> groups = SoftwareCatalog.GroupNames();
            for (int i = 0; i < groups.Count; i++) _categoryBox.Items.Add(groups[i]);
            _categoryBox.SelectedIndex = 0;
            Grid.SetColumn(_categoryBox, 1);
            toolbar.Children.Add(_categoryBox);

            TextBlock searchLbl = new TextBlock { Text = "搜索：", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(searchLbl, 2);
            toolbar.Children.Add(searchLbl);

            _queryBox = new TextBox { Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(_queryBox, 3);
            toolbar.Children.Add(_queryBox);

            _githubCheck = new CheckBox { Content = "搜索 GitHub", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
            Grid.SetColumn(_githubCheck, 4);
            toolbar.Children.Add(_githubCheck);

            _searchBtn = new Button { Content = "搜索", Padding = new Thickness(12, 4, 12, 4) };
            Grid.SetColumn(_searchBtn, 5);
            toolbar.Children.Add(_searchBtn);

            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            TextBlock descText = new TextBlock();
            descText.Text = portable
                ? "添加时选择安装目录，自动保存到免安装软件列表；点击检查获取附件。需要项目提供适用的 ZIP / 单文件 EXE 便携包。"
                : "添加后会保存到安装向导软件列表；点击检查获取附件。能否安装取决于项目是否提供 Windows EXE / MSI 安装包。";
            descText.TextWrapping = TextWrapping.Wrap;
            descText.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(descText, 1);
            root.Children.Add(descText);

            Border gridBorder = new Border();
            gridBorder.BorderBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            gridBorder.BorderThickness = new Thickness(1);
            gridBorder.CornerRadius = new CornerRadius(6);
            gridBorder.ClipToBounds = true;
            gridBorder.Background = AppTheme.Brush(AppTheme.CardBgColor);

            _grid = new DataGrid();
            _grid.AutoGenerateColumns = false;
            _grid.IsReadOnly = true;
            _grid.SelectionMode = DataGridSelectionMode.Single;
            _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            _grid.HorizontalGridLinesBrush = AppTheme.Brush(AppTheme.BorderLightColor);
            _grid.Background = AppTheme.Brush(AppTheme.CardBgColor);
            _grid.BorderThickness = new Thickness(0);
            _grid.RowHeight = 32;
            _grid.ItemsSource = _rows;
            BuildColumns();
            gridBorder.Child = _grid;
            Grid.SetRow(gridBorder, 2);
            root.Children.Add(gridBorder);

            _statusText = new TextBlock { Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(_statusText, 3);
            root.Children.Add(_statusText);

            Grid btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _addSelectedBtn = new Button { Content = "添加所选软件" };
            object pStyle = Application.Current != null ? Application.Current.TryFindResource("PrimaryButton") : null;
            if (pStyle is Style) _addSelectedBtn.Style = (Style)pStyle;
            _addSelectedBtn.Click += delegate
            {
                SoftwareTableRow r = _grid.SelectedItem as SoftwareTableRow;
                if (r != null) InvokeAdd(r.Id);
            };
            Grid.SetColumn(_addSelectedBtn, 0);
            btnRow.Children.Add(_addSelectedBtn);

            Button openPageBtn = new Button { Content = "打开项目页面", Margin = new Thickness(8, 0, 0, 0) };
            openPageBtn.Click += delegate
            {
                SoftwareTableRow r = _grid.SelectedItem as SoftwareTableRow;
                if (r != null && !string.IsNullOrEmpty(r.RepositoryUrl))
                {
                    OpenBrowser(r.RepositoryUrl);
                }
            };
            Grid.SetColumn(openPageBtn, 1);
            btnRow.Children.Add(openPageBtn);

            Button closeBtn = new Button { Content = "关闭" };
            closeBtn.Click += delegate { Close(); };
            Grid.SetColumn(closeBtn, 3);
            btnRow.Children.Add(closeBtn);

            Grid.SetRow(btnRow, 4);
            root.Children.Add(btnRow);

            Content = root;

            _categoryBox.SelectionChanged += delegate { Populate(); };
            _queryBox.TextChanged += delegate { SearchChanged(false); };
            _queryBox.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Return) { SearchChanged(true); e.Handled = true; }
            };
            _githubCheck.Checked += delegate { SearchChanged(false); };
            _githubCheck.Unchecked += delegate { SearchChanged(false); };
            _searchBtn.Click += delegate { SearchChanged(true); };
            _grid.SelectionChanged += delegate { OnSelectionChanged(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
            Closed += delegate
            {
                _searchToken++;
                _debounceTimer.Stop();
            };
            Loaded += delegate { _queryBox.Focus(); };

            Populate();
        }

        private void BuildColumns()
        {
            _grid.Columns.Add(BuildTextCol("软件名称", "Col0", 190, false));
            _grid.Columns.Add(BuildTextCol("说明", "Col1", 300, false));

            DataGridTemplateColumn repoCol = new DataGridTemplateColumn();
            repoCol.Header = "地址";
            repoCol.Width = new DataGridLength(420, DataGridLengthUnitType.Star);
            DataTemplate repoTpl = new DataTemplate();
            FrameworkElementFactory sp = new FrameworkElementFactory(typeof(StackPanel));
            sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            sp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            sp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding("Col2"));
            tb.SetBinding(TextBlock.ForegroundProperty, new Binding("RowTextBrush"));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            sp.AppendChild(tb);

            FrameworkElementFactory arrowBtn = new FrameworkElementFactory(typeof(Button));
            arrowBtn.SetValue(ContentControl.ContentProperty, "↗");
            arrowBtn.SetValue(Control.ForegroundProperty, AppTheme.Brush(AppTheme.PrimaryColor));
            arrowBtn.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            arrowBtn.SetValue(Control.BorderThicknessProperty, new Thickness(0));
            arrowBtn.SetValue(Control.PaddingProperty, new Thickness(4, 0, 4, 0));
            arrowBtn.SetValue(FrameworkElement.MinHeightProperty, 18.0);
            arrowBtn.SetValue(FrameworkElement.CursorProperty, Cursors.Hand);
            arrowBtn.SetBinding(UIElement.VisibilityProperty, new Binding("ActionVis1"));
            arrowBtn.AddHandler(Button.ClickEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e)
            {
                Button b = s as Button;
                SoftwareTableRow r = b != null ? b.DataContext as SoftwareTableRow : null;
                if (r != null && !string.IsNullOrEmpty(r.RepositoryUrl))
                {
                    OpenBrowser(r.RepositoryUrl);
                    e.Handled = true;
                }
            }));
            sp.AppendChild(arrowBtn);
            repoTpl.VisualTree = sp;
            repoCol.CellTemplate = repoTpl;
            _grid.Columns.Add(repoCol);

            DataGridTemplateColumn addCol = new DataGridTemplateColumn();
            addCol.Header = "添加";
            addCol.Width = new DataGridLength(82, DataGridLengthUnitType.Pixel);
            DataTemplate addTpl = new DataTemplate();
            FrameworkElementFactory addBtn = new FrameworkElementFactory(typeof(Button));
            object btnStyle = Application.Current != null ? Application.Current.TryFindResource("RowActionButton") : null;
            if (btnStyle is Style) addBtn.SetValue(FrameworkElement.StyleProperty, btnStyle);
            addBtn.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 3, 4, 3));
            addBtn.SetValue(ContentControl.ContentProperty, "添加");
            addBtn.SetBinding(UIElement.VisibilityProperty, new Binding("ActionVis0"));
            addBtn.SetBinding(UIElement.IsEnabledProperty, new Binding("ActionEnabled0"));
            addBtn.SetValue(Control.BackgroundProperty, AppTheme.Brush(AppTheme.SelectedBgColor));
            addBtn.SetValue(Control.ForegroundProperty, AppTheme.Brush(AppTheme.PrimaryDeepColor));
            addBtn.SetValue(Control.BorderBrushProperty, AppTheme.Brush(AppTheme.SelectedBorderColor));
            addBtn.AddHandler(Button.ClickEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e)
            {
                Button b = s as Button;
                SoftwareTableRow r = b != null ? b.DataContext as SoftwareTableRow : null;
                if (r != null) InvokeAdd(r.Id);
            }));
            addTpl.VisualTree = addBtn;
            addCol.CellTemplate = addTpl;
            _grid.Columns.Add(addCol);
        }

        private static DataGridTemplateColumn BuildTextCol(string header, string bindingPath, double width, bool star)
        {
            DataGridTemplateColumn col = new DataGridTemplateColumn();
            col.Header = header;
            col.Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width, DataGridLengthUnitType.Pixel);
            DataTemplate tpl = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(bindingPath));
            tb.SetBinding(TextBlock.ForegroundProperty, new Binding("RowTextBrush"));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tpl.VisualTree = tb;
            col.CellTemplate = tpl;
            return col;
        }

        private static bool Addable(CatalogEntry entry)
        {
            try
            {
                RepositoryUtil.Normalize(entry.Repository);
                return true;
            }
            catch { return false; }
        }

        private void Populate()
        {
            string prevId = (_grid.SelectedItem as SoftwareTableRow) != null ? ((SoftwareTableRow)_grid.SelectedItem).Id : null;
            _rows.Clear();
            bool gh = _githubCheck.IsChecked == true;
            string cat = _categoryBox.SelectedItem as string ?? "全部";
            List<CatalogEntry> list = gh ? _remoteEntries : SoftwareCatalog.FilterEntries(_entries, cat, _queryBox.Text ?? "");

            _byId = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
            for (int i = 0; i < _entries.Count; i++) _byId[_entries[i].Id] = _entries[i];
            for (int i = 0; i < _remoteEntries.Count; i++) _byId[_remoteEntries[i].Id] = _remoteEntries[i];

            SoftwareTableRow toSelect = null;
            for (int i = 0; i < list.Count; i++)
            {
                CatalogEntry entry = list[i];
                bool canAdd = Addable(entry);
                bool added = canAdd && _containsFunc(entry.Repository);
                SoftwareTableRow row = new SoftwareTableRow();
                row.Id = entry.Id;
                row.Col0 = entry.Name + (added ? "（已添加）" : "");
                row.Col1 = entry.Description;
                row.Col2 = string.IsNullOrEmpty(entry.Repository) ? "未提供" : entry.Repository;
                row.RepositoryUrl = entry.Repository;
                row.IsMutedRow = added || !canAdd;
                row.ActionBtnVisible[0] = (canAdd && !added) ? Visibility.Visible : Visibility.Collapsed;
                row.ActionBtnEnabled[0] = _allowedFunc();
                row.ActionBtnVisible[1] = string.IsNullOrEmpty(entry.Repository) ? Visibility.Collapsed : Visibility.Visible;
                _rows.Add(row);
                if (entry.Id == prevId) toSelect = row;
            }
            if (toSelect != null) _grid.SelectedItem = toSelect;

            if (gh)
            {
                string q = (_queryBox.Text ?? "").Trim();
                _statusText.Text = string.IsNullOrEmpty(q)
                    ? "请输入关键词搜索 GitHub 项目。"
                    : string.Format(CultureInfo.InvariantCulture, "GitHub 搜索找到 {0} 个项目，显示前 {1} 个；可细化关键词，已添加的项目不会重复加入。", _remoteTotal, list.Count);
            }
            else
            {
                _statusText.Text = string.Format(CultureInfo.InvariantCulture, "显示 {0} / {1} 款软件；已添加的软件不会重复添加。", list.Count, _entries.Count);
            }
            OnSelectionChanged();
        }

        private void SearchChanged(bool immediate)
        {
            _searchToken++;
            _pendingSearch = null;
            _debounceTimer.Stop();
            bool gh = _githubCheck.IsChecked == true;
            _categoryBox.IsEnabled = !gh;
            string q = (_queryBox.Text ?? "").Trim();
            _remoteEntries = new List<CatalogEntry>();
            _remoteTotal = 0;

            if (!gh || string.IsNullOrEmpty(q))
            {
                Populate();
                return;
            }
            SearchResult cached;
            if (!immediate && _searchCache.TryGetValue(q, out cached))
            {
                _remoteEntries = cached.Entries;
                _remoteTotal = cached.TotalCount;
                Populate();
                return;
            }
            Populate();
            _statusText.Text = "正在搜索 GitHub 项目…";
            int token = _searchToken;
            if (immediate)
            {
                StartSearch(q, token);
            }
            else
            {
                _pendingSearch = new KeyValuePair<string, int>(q, token);
                _debounceTimer.Tag = _pendingSearch;
                _debounceTimer.Start();
            }
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            _debounceTimer.Stop();
            if (_debounceTimer.Tag is KeyValuePair<string, int>)
            {
                KeyValuePair<string, int> p = (KeyValuePair<string, int>)_debounceTimer.Tag;
                _pendingSearch = null;
                StartSearch(p.Key, p.Value);
            }
        }

        private void StartSearch(string query, int token)
        {
            if (token != _searchToken) return;
            if (_searchRunning)
            {
                _pendingSearch = new KeyValuePair<string, int>(query, token);
                return;
            }
            _searchRunning = true;
            NetworkRoute route = _routeProvider();
            Thread t = new Thread(delegate()
            {
                SearchResult res = null;
                string err = null;
                try
                {
                    res = GitHubBackend.SearchRepositories(query, route);
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                }
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    _searchRunning = false;
                    if (token == _searchToken && _githubCheck.IsChecked == true)
                    {
                        if (!string.IsNullOrEmpty(err))
                        {
                            _statusText.Text = "GitHub 搜索失败：" + err;
                        }
                        else if (res != null)
                        {
                            _searchCache[query] = res;
                            _remoteEntries = res.Entries;
                            _remoteTotal = res.TotalCount;
                            Populate();
                        }
                    }
                    if (_pendingSearch.HasValue)
                    {
                        KeyValuePair<string, int> next = _pendingSearch.Value;
                        _pendingSearch = null;
                        StartSearch(next.Key, next.Value);
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnSelectionChanged()
        {
            SoftwareTableRow row = _grid.SelectedItem as SoftwareTableRow;
            CatalogEntry entry = null;
            if (row != null) _byId.TryGetValue(row.Id, out entry);
            bool enabled = entry != null && Addable(entry) && !_containsFunc(entry.Repository) && _allowedFunc();
            _addSelectedBtn.IsEnabled = enabled;
            if (entry != null && !Addable(entry))
            {
                _statusText.Text = entry.Name + "：没有可用的 GitHub 仓库地址，可打开项目页面查看。";
            }
        }

        private void InvokeAdd(string id)
        {
            if (!_allowedFunc()) return;
            CatalogEntry entry;
            if (!_byId.TryGetValue(id, out entry)) return;
            if (!Addable(entry) || _containsFunc(entry.Repository)) return;
            if (_addFunc(entry, this))
            {
                Populate();
                _statusText.Text = entry.Name + "已添加到" + _targetName + "列表，点击检查获取附件。";
            }
            else
            {
                _statusText.Text = "添加未成功，请查看主窗口提示后重试。";
            }
        }

        private static void OpenBrowser(string url)
        {
            AppTheme.SafeShellOpen(url);
        }
    }
}
