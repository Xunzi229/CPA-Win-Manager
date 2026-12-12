using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed partial class InstallerPage : IManagerPage
    {
        private enum PageEventKind { Installed, InstalledError, Cleared }

        private sealed class PageEvent
        {
            public PageEventKind Kind;
            public List<InstalledRecord> Records;
            public bool Silent;
            public string Text;
            public List<Dictionary<string, object>> Profiles;
            public List<string> Errors;
        }

        private readonly MainWindow _app;
        private readonly SoftwareTasks _tasks;
        private readonly ConcurrentQueue<PageEvent> _events = new ConcurrentQueue<PageEvent>();
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _installedPollTimer;
        private readonly DispatcherTimer _initScanTimer;
        private readonly ProfileAutoSave _autoSave;
        private DispatcherTimer _uninstallTimer;
        private readonly SoftwarePageProgress _progress;

        private readonly StackPanel _rootPanel;
        private readonly TextBox _repoInput;
        private readonly FrozenActionGrid _grid;
        private readonly TableResizerControl _resizer;
        private readonly TextBlock _statusText;
        private readonly ProgressBar _progressBar;
        private readonly Button _pauseBtn;
        private readonly Button _cancelBtn;

        private List<InstalledRecord> _installedRecords = new List<InstalledRecord>();
        private InstalledSoftware.InstalledIndex _installedIndex = InstalledSoftware.BuildIndex(new List<InstalledRecord>());
        private string _installedSignature;
        private bool _localScanning;
        private bool _localScanned;
        private bool _clearing;
        private DownloadControl _control = new DownloadControl();
        private bool _ownsControl = true;
        private SoftwareLibraryWindow _libraryWindow;

        public string PageKey { get { return "installers"; } }
        public bool Busy { get { return _clearing; } }
        public bool Checking { get { return _tasks.HasPage(PageKey, SoftwareJobKind.Check); } }
        public bool PendingDownloads { get { return _tasks.HasPage(PageKey, SoftwareJobKind.Download); } }
        public bool CanPause { get { return _pauseBtn.Visibility == Visibility.Visible && _control.Phase != "committing"; } }
        public bool IsPaused { get { return _control.IsPaused; } }
        public bool CanCancel { get { return _cancelBtn.Visibility == Visibility.Visible; } }
        public UIElement RootElement { get { return _rootPanel; } }

        public string TargetDirectory()
        {
            return Path.GetFullPath(_app.InstallerDownloadDirectory);
        }

        public InstallerPage(MainWindow app)
        {
            _app = app;
            _tasks = app.SharedTasks;

            _rootPanel = new StackPanel { Margin = new Thickness(16, 12, 16, 6) };

            // Toolbar
            WrapPanel toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            AddToolbarButton(toolbar, "全部检查", false, delegate { Run(InstallerAction.Check, true); });
            AddToolbarButton(toolbar, "刷新本地版本", false, delegate { RefreshInstalled(false); });
            AddToolbarButton(toolbar, "下载全部待更新", true, delegate { Run(InstallerAction.Download, true); });
            AddToolbarButton(toolbar, "清空全部下载包", false, delegate { Clear(true); });
            AddToolbarButton(toolbar, "打开下载目录", false, delegate { OpenFolder(); });
            AddToolbarButton(toolbar, "移除记录", false, delegate { Remove(); });
            _rootPanel.Children.Add(toolbar);

            // Add row
            Grid addRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock repoLbl = new TextBlock { Text = "GitHub 地址：", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(repoLbl, 0);
            addRow.Children.Add(repoLbl);

            _repoInput = new TextBox();
            _repoInput.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Return) { Add(null, null, true); e.Handled = true; }
            };
            Grid.SetColumn(_repoInput, 1);
            addRow.Children.Add(_repoInput);

            Button addBtn = new Button { Content = "添加软件", Margin = new Thickness(8, 0, 0, 0) };
            ApplyStyle(addBtn, "PrimaryButton");
            addBtn.Click += delegate { Add(null, null, true); };
            Grid.SetColumn(addBtn, 2);
            addRow.Children.Add(addBtn);

            Button libBtn = new Button { Content = "软件库", Margin = new Thickness(8, 0, 0, 0) };
            ApplyStyle(libBtn, "SoftAccentButton");
            libBtn.Click += delegate { OpenSoftwareLibrary(); };
            Grid.SetColumn(libBtn, 3);
            addRow.Children.Add(libBtn);
            _rootPanel.Children.Add(addRow);

            TextBlock topHint = new TextBlock
            {
                Text = "本地版本来自 Windows 已安装软件记录；右键可关联软件、查看安装目录。双击名称或 GitHub 地址可编辑。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _rootPanel.Children.Add(topHint);

            // Table
            TableColumnDef[] cols = new TableColumnDef[]
            {
                new TableColumnDef("name", "软件", 120, false),
                new TableColumnDef("repository", "GitHub 地址", 230, true),
                new TableColumnDef("local", "本地安装版本", 110, false) { HasUpdateBadge = true },
                new TableColumnDef("version", "选择安装版本 ▾", 136, false) { HasPreviewBadge = true },
                new TableColumnDef("package", "对应包 ▾", 200, true),
                new TableColumnDef("size", "包大小", 86, false)
            };
            ActionColumnDef[] acts = new ActionColumnDef[]
            {
                new ActionColumnDef("check", "检查", 54),
                new ActionColumnDef("install", "安装", 54),
                new ActionColumnDef("uninstall", "卸载", 54)
            };

            _grid = new FrozenActionGrid(
                cols, acts,
                app.TableHeightInstaller, app.TableRowHeight,
                RunRowAction,
                delegate { return !Busy && !_app.ManagerBusy && !_app.IsClosing; },
                RowActionVisible,
                delegate(string row, string action) { return !RowPending(row); },
                ActionMuted,
                ActionLabel,
                null,
                InlineChoices,
                InlineCommit,
                delegate { return !Busy; },
                AddressValue,
                AddressCommit,
                delegate { return _app.InstallerProfiles; },
                delegate { return Persist(true); });

            _grid.SetRowPendingCheck(RowPending);
            _grid.CellDoubleClicked += delegate(string rowId, string colKey)
            {
                if (!Busy && colKey == "name") RenameSelected();
            };
            _grid.RowRightClicked += OnContextMenu;
            _rootPanel.Children.Add(_grid);

            _resizer = new TableResizerControl(
                _grid,
                delegate(int h) { _app.SetTableHeight("installer", h); },
                delegate(int rh, bool p) { _app.SetTableRowHeight(rh, p); },
                delegate { return _app.TableRowHeight; },
                AppConfig.DefaultInstallerRows);
            _resizer.Margin = new Thickness(0, 2, 0, 6);
            _rootPanel.Children.Add(_resizer);

            _rootPanel.Children.Add(new TextBlock
            {
                Text = "右侧操作列固定显示，点击即可操作该行；底部横向滚动条可查看软件信息，点击对应包可选择附件。",
                Margin = new Thickness(0, 4, 0, 4),
                TextWrapping = TextWrapping.Wrap
            });

            _statusText = new TextBlock
            {
                Text = "填写 GitHub 地址添加软件，或选择一行检查、安装、更新。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 8)
            };
            _rootPanel.Children.Add(_statusText);

            Grid progRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _progressBar = new ProgressBar { Maximum = 100, Minimum = 0, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_progressBar, 0);
            progRow.Children.Add(_progressBar);

            _pauseBtn = new Button { Content = "⏸", Width = 34, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            _pauseBtn.Click += delegate { TogglePause(); };
            Grid.SetColumn(_pauseBtn, 1);
            progRow.Children.Add(_pauseBtn);
            _progress = new SoftwarePageProgress(_progressBar, _pauseBtn, text => _statusText.Text = text, Write);

            _cancelBtn = new Button { Content = "取消任务", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            _cancelBtn.Click += delegate { RequestStop(); };
            Grid.SetColumn(_cancelBtn, 2);
            progRow.Children.Add(_cancelBtn);
            _rootPanel.Children.Add(progRow);

            Write("[安装向导软件] 管理页面已就绪。");
            for (int i = 0; i < app.InstallerProfiles.Count; i++)
            {
                UpdateRow(app.InstallerProfiles[i], true);
            }
            _grid.ApplyOrder();

            _autoSave = new ProfileAutoSave(() => Busy || _app.ManagerBusy, () => Persist(true));

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _pollTimer.Tick += delegate { Poll(); };
            _pollTimer.Start();

            _initScanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _initScanTimer.Tick += delegate { _initScanTimer.Stop(); RefreshInstalled(false); };
            _initScanTimer.Start();

            _installedPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _installedPollTimer.Tick += delegate
            {
                if (_app.IsClosing) { _installedPollTimer.Stop(); return; }
                RefreshInstalled(true);
            };
            _installedPollTimer.Start();
        }

        private void AddToolbarButton(Panel parent, string text, bool primary, Action onClick)
        {
            Button btn = new Button
            {
                Content = text,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 4)
            };
            if (primary) ApplyStyle(btn, "PrimaryButton");
            btn.Click += delegate { onClick(); };
            parent.Children.Add(btn);
        }

        private static void ApplyStyle(Button btn, string key)
        {
            AppTheme.ApplyStyle(btn, key);
        }

        public void SetTableHeight(int rows) { _grid.SetVisibleRows(rows); }
        public void SetRowHeight(int height) { _grid.SetRowHeight(height); }

        private bool RowPending(string rowId) { return _tasks.Contains(PageKey, rowId); }

        private Dictionary<string, object> FindProfileById(string id)
        {
            return SoftwareProfiles.FindById(_app.InstallerProfiles, id);
        }

        private Dictionary<string, object> CurrentProfile()
        {
            string sel = _grid.SelectedId;
            return !string.IsNullOrEmpty(sel) ? FindProfileById(sel) : null;
        }

        private void GetInstallState(string rowId, out bool installed, out bool hasNewer)
        {
            installed = false;
            hasNewer = false;
            Dictionary<string, object> prof = FindProfileById(rowId);
            if (prof == null) return;
            InstalledRecord rec = InstalledSoftware.MatchInstalled(prof, _installedIndex);
            if (rec == null) return;
            installed = true;
            Dictionary<string, object> release = JsonUtil.GetDict(prof, "release");
            string selected = JsonUtil.GetString(release, "tag", "");
            hasNewer = !string.IsNullOrEmpty(rec.Version) && !string.IsNullOrEmpty(selected) &&
                       VersionUtil.InstalledUpdateAvailable(rec.Version, selected);
        }

        private bool ActionMuted(string rowId, string action)
        {
            if (action != "install") return false;
            bool installed, hasNewer;
            GetInstallState(rowId, out installed, out hasNewer);
            return installed && !hasNewer;
        }

        private bool RowActionVisible(string rowId, string action)
        {
            if (action != "uninstall") return true;
            Dictionary<string, object> prof = FindProfileById(rowId);
            return prof != null && InstalledSoftware.MatchInstalled(prof, _installedIndex) != null;
        }

        private string ActionLabel(string rowId, string action, string defaultLabel)
        {
            SoftwareJob job = _tasks.GetJob(PageKey, rowId);
            if (job != null && action == (job.Kind == SoftwareJobKind.Check ? "check" : "install"))
            {
                return job.Kind == SoftwareJobKind.Check ? "检查中" : (job.Started ? "下载中" : "排队中");
            }
            if (action == "install")
            {
                bool installed, hasNewer;
                GetInstallState(rowId, out installed, out hasNewer);
                if (installed) return hasNewer ? "升级" : "重装";
                return "安装";
            }
            return defaultLabel;
        }

        private void RunRowAction(string rowId, string action)
        {
            if (Busy || RowPending(rowId) || _app.ManagerBusy || _app.IsClosing) return;
            if (FindProfileById(rowId) == null) return;
            _grid.SelectRow(rowId);
            if (action == "check") Run(InstallerAction.Check, false);
            else if (action == "install") Run(InstallerAction.Install, false);
            else if (action == "uninstall") Run(InstallerAction.Uninstall, false);
        }

        private void OnContextMenu(string rowId, MouseButtonEventArgs e)
        {
            if (Busy || _app.ManagerBusy) return;
            ContextMenu menu = new ContextMenu();
            if (!string.IsNullOrEmpty(rowId))
            {
                _grid.SelectRow(rowId);
                Dictionary<string, object> prof = CurrentProfile();
                if (prof != null)
                {
                    _grid.AddPinMenuItem(menu, rowId);

                    MenuItem checkItem = new MenuItem { Header = "检查此行" };
                    checkItem.Click += delegate { Run(InstallerAction.Check, false); };
                    menu.Items.Add(checkItem);

                    MenuItem installItem = new MenuItem { Header = ActionLabel(rowId, "install", "安装") };
                    installItem.Click += delegate { Run(InstallerAction.Install, false); };
                    menu.Items.Add(installItem);

                    object dangerMenuStyle = Application.Current != null ? Application.Current.TryFindResource("MenuItemDanger") : null;
                    if (RowActionVisible(rowId, "uninstall"))
                    {
                        MenuItem uninstItem = new MenuItem { Header = "卸载" };
                        if (dangerMenuStyle is Style) uninstItem.Style = (Style)dangerMenuStyle;
                        uninstItem.Click += delegate { Run(InstallerAction.Uninstall, false); };
                        menu.Items.Add(uninstItem);
                    }

                    menu.Items.Add(new Separator());

                    MenuItem openDlItem = new MenuItem { Header = "打开下载目录" };
                    openDlItem.Click += delegate { OpenFolder(); };
                    menu.Items.Add(openDlItem);

                    MenuItem assocItem = new MenuItem { Header = "关联已安装软件" };
                    assocItem.Click += delegate { AssociateInstalled(); };
                    menu.Items.Add(assocItem);

                    if (!string.IsNullOrEmpty(JsonUtil.GetString(prof, "installed_id", "")) || RowActionVisible(rowId, "uninstall"))
                    {
                        MenuItem unbindItem = new MenuItem { Header = "取消关联" };
                        unbindItem.Click += delegate { UnbindInstalled(); };
                        menu.Items.Add(unbindItem);
                    }

                    MenuItem refreshItem = new MenuItem { Header = "刷新本地版本" };
                    refreshItem.Click += delegate { RefreshInstalled(false); };
                    menu.Items.Add(refreshItem);

                    MenuItem openInstDirItem = new MenuItem { Header = "打开安装目录" };
                    openInstDirItem.Click += delegate { OpenInstalledFolder(); };
                    menu.Items.Add(openInstDirItem);

                    MenuItem copyInstDirItem = new MenuItem { Header = "复制安装目录" };
                    copyInstDirItem.Click += delegate { CopyInstalledFolder(); };
                    menu.Items.Add(copyInstDirItem);

                    MenuItem copyRepoItem = new MenuItem { Header = "复制 GitHub 地址" };
                    copyRepoItem.Click += delegate
                    {
                        Dictionary<string, object> p = CurrentProfile();
                        if (p != null) Clipboard.SetText(JsonUtil.GetString(p, "repository", ""));
                    };
                    menu.Items.Add(copyRepoItem);

                    MenuItem relPageItem = new MenuItem { Header = "查看发布页面" };
                    relPageItem.Click += delegate
                    {
                        Dictionary<string, object> p = CurrentProfile();
                        if (p != null)
                        {
                            AppTheme.SafeShellOpen(JsonUtil.GetString(p, "repository", "") + "/releases");
                        }
                    };
                    menu.Items.Add(relPageItem);

                    menu.Items.Add(new Separator());

                    MenuItem renItem = new MenuItem { Header = "重命名软件" };
                    renItem.Click += delegate { RenameSelected(); };
                    menu.Items.Add(renItem);

                    MenuItem clrItem = new MenuItem { Header = "清空此行下载包" };
                    if (dangerMenuStyle is Style) clrItem.Style = (Style)dangerMenuStyle;
                    clrItem.Click += delegate { Clear(false); };
                    menu.Items.Add(clrItem);

                    MenuItem remItem = new MenuItem { Header = "移除记录" };
                    if (dangerMenuStyle is Style) remItem.Style = (Style)dangerMenuStyle;
                    remItem.Click += delegate { Remove(); };
                    menu.Items.Add(remItem);

                    menu.Items.Add(new Separator());
                }
            }
            _resizer.AddContextMenuItems(menu);
            menu.PlacementTarget = _grid;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }
}
