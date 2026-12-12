using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CpaManager
{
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
}
