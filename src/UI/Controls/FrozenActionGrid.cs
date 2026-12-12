using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
}
