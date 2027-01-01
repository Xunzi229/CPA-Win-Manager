using System;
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
            public OperationFailure Failure;
            public List<Dictionary<string, object>> Profiles;
        }

        private readonly IWindowInteractions _windows;
        private readonly IPageRuntime _runtime;
        private readonly ManagerSettings _settings;
        private readonly OperationLog _log;
        private readonly InstallerTasksViewModel _tasks;
        private readonly TaskEventQueue<PageEvent> _events;
        private readonly DispatcherTimer _installedPollTimer;
        private readonly DispatcherTimer _initScanTimer;
        private readonly ProfileAutoSave _autoSave;
        private DispatcherTimer _uninstallTimer;

        private readonly StackPanel _rootPanel;
        private readonly TextBox _repoInput;
        private readonly FrozenActionGrid _grid;
        private readonly TableResizerControl _resizer;
        private bool _localScanning;
        private bool _clearing;

        public string PageKey { get { return _tasks.PageKey; } }
        public bool Busy { get { return _clearing; } }
        public bool Checking { get { return _tasks.Checking; } }
        public bool PendingDownloads { get { return _tasks.PendingDownloads; } }
        public bool CanPause { get { return _tasks.CanPause; } }
        public bool IsPaused { get { return _tasks.IsPaused; } }
        public bool CanCancel { get { return _tasks.CanCancel; } }
        public void TogglePause() { _tasks.PauseCommand.Execute(null); }
        public void RequestStop() { _tasks.RequestStop(); }
        public UIElement RootElement { get { return _rootPanel; } }

        public string TargetDirectory()
        {
            return Path.GetFullPath(_settings.InstallerDownloadDirectory);
        }

        internal InstallerPage(IWindowInteractions windows, IPageRuntime runtime, ManagerSettings settings, InstallerTasksViewModel tasks)
        {
            _windows = windows;
            _runtime = runtime;
            _settings = settings;
            _tasks = tasks;
            _tasks.CurrentDirectory = TargetDirectory;
            _tasks.RetryReady = () => !Busy && !_runtime.Blocked;
            _log = tasks.Log;
            _events = new TaskEventQueue<PageEvent>(runtime.PostTaskEvents, HandlePageEvent);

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
                settings.TableHeightInstaller, settings.TableRowHeight,
                RunRowAction,
                delegate { return !Busy && !_runtime.Blocked; },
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
                delegate { return _tasks.Profiles; },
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
                rows => _settings.SetTableHeight(false, rows, _log),
                (height, persist) => _settings.SetTableRowHeight(height, persist, _log),
                delegate { return _settings.TableRowHeight; },
                AppConfig.DefaultInstallerRows);
            _resizer.Margin = new Thickness(0, 2, 0, 6);
            _rootPanel.Children.Add(_resizer);
            _settings.TableRowHeightChanged += _grid.SetRowHeight;
            _settings.PreferencesChanged += OnPreferencesChanged;

            _rootPanel.Children.Add(new TextBlock
            {
                Text = "右侧操作列固定显示，点击即可操作该行；底部横向滚动条可查看软件信息，点击对应包可选择附件。",
                Margin = new Thickness(0, 4, 0, 4),
                TextWrapping = TextWrapping.Wrap
            });

            _rootPanel.Children.Add(new TaskProgressPanel(tasks, 6));
            tasks.RowChanged += _grid.RefreshRowActionsById;
            tasks.Refreshed += ApplyRefresh;
            tasks.SaveHistory = SaveDownloadHistory;
            tasks.LaunchRequested += LaunchInstaller;

            _log.Info("管理页面已就绪。");
            for (int i = 0; i < _tasks.Profiles.Count; i++)
            {
                UpdateRow(_tasks.Profiles[i], true);
            }
            _grid.ApplyOrder();

            _autoSave = new ProfileAutoSave(() => Busy || _runtime.Blocked, () => Persist(true));

            _initScanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _initScanTimer.Tick += delegate { _initScanTimer.Stop(); RefreshInstalled(_tasks.Scanned); };
            _initScanTimer.Start();
            _installedPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _installedPollTimer.Tick += delegate { RefreshInstalled(true); };
        }

        private void OnPreferencesChanged(bool prereleaseChanged)
        {
            if (prereleaseChanged) ResetRemoteVersions();
        }

        public void SetActive(bool active)
        {
            if (active)
            {
                _initScanTimer.Start();
                _installedPollTimer.Start();
            }
            else
            {
                if (_tasks.Scanned) _initScanTimer.Stop();
                _installedPollTimer.Stop();
            }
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

        private bool RowPending(string rowId) { return _tasks.RowPending(rowId); }

        private Dictionary<string, object> FindProfileById(string id)
        {
            return SoftwareProfiles.FindById(_tasks.Profiles, id);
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
            InstalledRecord rec = _tasks.MatchInstalled(prof);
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
            return prof != null && _tasks.MatchInstalled(prof) != null;
        }

        private string ActionLabel(string rowId, string action, string defaultLabel)
        {
            string taskLabel = _tasks.ActionLabel(rowId, action);
            if (taskLabel != null) return taskLabel;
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
            if (Busy || RowPending(rowId) || _runtime.Blocked) return;
            if (FindProfileById(rowId) == null) return;
            _grid.SelectRow(rowId);
            if (action == "check") Run(InstallerAction.Check, false);
            else if (action == "install") Run(InstallerAction.Install, false);
            else if (action == "uninstall") Run(InstallerAction.Uninstall, false);
        }

        private void OnContextMenu(string rowId, MouseButtonEventArgs e)
        {
            if (Busy || _runtime.Blocked) return;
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

                    MenuItem prereleaseItem = new MenuItem { Header = "获取预发布版（仅本次）", IsEnabled = !RowPending(rowId) };
                    prereleaseItem.Click += delegate { Run(InstallerAction.Check, false, prereleaseOnce: true); };
                    menu.Items.Add(prereleaseItem);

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
                        if (p != null) _windows.Copy(_log, JsonUtil.GetString(p, "repository", ""));
                    };
                    menu.Items.Add(copyRepoItem);

                    MenuItem relPageItem = new MenuItem { Header = "查看发布页面" };
                    relPageItem.Click += delegate
                    {
                        Dictionary<string, object> p = CurrentProfile();
                        if (p != null)
                        {
                            _windows.Open(_log, JsonUtil.GetString(p, "repository", "") + "/releases", "打开发布页失败");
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
