using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CpaManager
{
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
