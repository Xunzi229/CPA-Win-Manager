using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed class InstallerPage : IManagerPage
    {
        private sealed class PageEvent
        {
            public string Kind;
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
        private readonly DispatcherTimer _saveTimer;
        private DispatcherTimer _uninstallTimer;
        private readonly Stopwatch _mono = Stopwatch.StartNew();
        private double _lastDownloadLogSec = -10.0;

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
        public bool Checking { get { return _tasks.HasPage(PageKey, "check"); } }
        public bool PendingDownloads { get { return _tasks.HasPage(PageKey, "download"); } }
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
            AddToolbarButton(toolbar, "全部检查", false, delegate { Run("check", true); });
            AddToolbarButton(toolbar, "刷新本地版本", false, delegate { RefreshInstalled(false); });
            AddToolbarButton(toolbar, "下载全部待更新", true, delegate { Run("download", true); });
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
            _toolbarWidgets.Add(_repoInput);
            Grid.SetColumn(_repoInput, 1);
            addRow.Children.Add(_repoInput);

            Button addBtn = new Button { Content = "添加软件", Margin = new Thickness(8, 0, 0, 0) };
            ApplyStyle(addBtn, "PrimaryButton");
            addBtn.Click += delegate { Add(null, null, true); };
            _toolbarWidgets.Add(addBtn);
            Grid.SetColumn(addBtn, 2);
            addRow.Children.Add(addBtn);

            Button libBtn = new Button { Content = "软件库", Margin = new Thickness(8, 0, 0, 0) };
            ApplyStyle(libBtn, "SoftAccentButton");
            libBtn.Click += delegate { OpenSoftwareLibrary(); };
            _toolbarWidgets.Add(libBtn);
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

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                if (_clearing || _app.ManagerBusy) { _saveTimer.Start(); return; }
                Persist(true);
            };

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
            for (int i = 0; i < _app.InstallerProfiles.Count; i++)
            {
                if (JsonUtil.GetString(_app.InstallerProfiles[i], "id", "") == id) return _app.InstallerProfiles[i];
            }
            return null;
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
            if (job != null && action == (job.Kind == "check" ? "check" : "install"))
            {
                return job.Kind == "check" ? "检查中" : (job.Started ? "下载中" : "排队中");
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
            Run(action, false);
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
                    checkItem.Click += delegate { Run("check", false); };
                    menu.Items.Add(checkItem);

                    MenuItem installItem = new MenuItem { Header = ActionLabel(rowId, "install", "安装") };
                    installItem.Click += delegate { Run("install", false); };
                    menu.Items.Add(installItem);

                    object dangerMenuStyle = Application.Current != null ? Application.Current.TryFindResource("MenuItemDanger") : null;
                    if (RowActionVisible(rowId, "uninstall"))
                    {
                        MenuItem uninstItem = new MenuItem { Header = "卸载" };
                        if (dangerMenuStyle is Style) uninstItem.Style = (Style)dangerMenuStyle;
                        uninstItem.Click += delegate { Run("uninstall", false); };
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

        public void RefreshInstalled(bool silent)
        {
            if (_localScanning || _app.IsClosing) return;
            _localScanning = true;
            bool isFirst = !_localScanned;
            if (!silent || isFirst)
            {
                Write("正在扫描 Windows 已安装软件记录…");
            }
            Thread t = new Thread(delegate()
            {
                try
                {
                    List<InstalledRecord> records = InstalledSoftware.ScanInstalled();
                    _events.Enqueue(new PageEvent { Kind = "installed", Records = records, Silent = silent });
                }
                catch (Exception ex)
                {
                    _events.Enqueue(new PageEvent { Kind = "installed_error", Text = ex.Message });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void AssociateInstalled()
        {
            Dictionary<string, object> prof = CurrentProfile();
            if (prof == null || Busy || _app.ManagerBusy) return;
            if (!_localScanned)
            {
                RefreshInstalled(false);
                _statusText.Text = "正在读取系统软件列表，请稍后再选择关联。";
                return;
            }
            List<InstalledRecord> snapshot = new List<InstalledRecord>(_installedRecords);
            AssociateInstalledWindow dlg = new AssociateInstalledWindow(_app, JsonUtil.GetString(prof, "name", ""), snapshot,
                delegate(InstalledRecord rec) { return BindInstalled(prof, rec); });
            dlg.ShowDialog();
        }

        private bool BindInstalled(Dictionary<string, object> prof, InstalledRecord record)
        {
            string oldId = JsonUtil.GetString(prof, "installed_id", "");
            object oldAuto;
            bool hasOldAuto = prof.TryGetValue("installed_auto", out oldAuto);
            prof["installed_id"] = record.Id;
            prof["installed_auto"] = true;
            if (!Persist(false))
            {
                prof["installed_id"] = oldId;
                if (hasOldAuto) prof["installed_auto"] = oldAuto;
                else prof.Remove("installed_auto");
                return false;
            }
            UpdateRow(prof);
            string msg = JsonUtil.GetString(prof, "name", "") + "：已关联 " + record.Name;
            _statusText.Text = msg;
            Write(msg);
            return true;
        }

        private void UnbindInstalled()
        {
            Dictionary<string, object> prof = CurrentProfile();
            if (prof == null || Busy || _app.ManagerBusy) return;
            Dictionary<string, object> previous = (Dictionary<string, object>)JsonUtil.DeepClone(prof);
            prof["installed_id"] = "";
            prof["installed_auto"] = false;
            if (!Persist(false))
            {
                prof.Clear();
                foreach (KeyValuePair<string, object> kv in previous) prof[kv.Key] = kv.Value;
                return;
            }
            UpdateRow(prof);
            string name = JsonUtil.GetString(prof, "name", "");
            _statusText.Text = name + "：已取消关联，需要时可重新手动关联。";
            Write(name + "：已取消关联。");
        }

        private void OpenInstalledFolder()
        {
            Dictionary<string, object> prof = CurrentProfile();
            InstalledRecord installed = prof != null ? InstalledSoftware.MatchInstalled(prof, _installedIndex) : null;
            string dir = installed != null ? installed.Directory : null;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                _statusText.Text = "未找到安装目录，请刷新本地版本或手动关联已安装软件。";
                return;
            }
            if (!AppTheme.SafeShellOpen(dir)) _statusText.Text = "打开安装目录失败：" + dir;
        }

        private void CopyInstalledFolder()
        {
            Dictionary<string, object> prof = CurrentProfile();
            InstalledRecord installed = prof != null ? InstalledSoftware.MatchInstalled(prof, _installedIndex) : null;
            string dir = installed != null ? installed.Directory : null;
            if (string.IsNullOrEmpty(dir))
            {
                _statusText.Text = "系统记录中未提供安装目录。";
                return;
            }
            Clipboard.SetText(dir);
            _statusText.Text = "安装目录已复制：" + dir;
        }

        private void UninstallSelected()
        {
            Dictionary<string, object> prof = CurrentProfile();
            if (prof != null && RowPending(JsonUtil.GetString(prof, "id", ""))) return;
            InstalledRecord installed = prof != null ? InstalledSoftware.MatchInstalled(prof, _installedIndex) : null;
            if (installed == null)
            {
                _statusText.Text = "请先关联已安装软件，再执行卸载。";
                return;
            }
            if (!PromptHelper.Confirm(_app, "卸载软件", "打开“" + installed.Name + "”的系统卸载程序？", false)) return;
            try
            {
                InstalledSoftware.LaunchUninstaller(installed);
                _statusText.Text = JsonUtil.GetString(prof, "name", "") + "：已打开卸载程序，完成后自动刷新本地版本。";
                if (_uninstallTimer != null) _uninstallTimer.Stop();
                _uninstallTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _uninstallTimer.Tick += delegate
                {
                    if (_uninstallTimer != null) _uninstallTimer.Stop();
                    RefreshInstalled(false);
                };
                _uninstallTimer.Start();
            }
            catch (Exception ex)
            {
                _statusText.Text = "卸载失败：" + ex.Message;
            }
        }

        private string AddressValue(string rowId, string colKey)
        {
            if (colKey != "repository" || Busy || RowPending(rowId) || _app.ManagerBusy) return null;
            _grid.SelectRow(rowId);
            Dictionary<string, object> prof = CurrentProfile();
            return prof != null ? JsonUtil.GetString(prof, "repository", "") : null;
        }

        private bool AddressCommit(string rowId, string colKey, string value)
        {
            Dictionary<string, object> prof = CurrentProfile();
            if (Busy || RowPending(rowId) || prof == null || JsonUtil.GetString(prof, "id", "") != rowId) return false;
            string repo;
            try { repo = RepositoryUtil.Normalize(value); }
            catch (Exception ex) { _statusText.Text = ex.Message; return false; }

            for (int i = 0; i < _app.InstallerProfiles.Count; i++)
            {
                Dictionary<string, object> p = _app.InstallerProfiles[i];
                if (!ReferenceEquals(p, prof) && InstallerBackend.RepoKey(JsonUtil.GetString(p, "repository", "")) == InstallerBackend.RepoKey(repo))
                {
                    _statusText.Text = "该 GitHub 软件源已存在，请使用对应的软件记录。";
                    return false;
                }
            }
            Dictionary<string, object> previous = (Dictionary<string, object>)JsonUtil.DeepClone(prof);
            if (InstallerBackend.RepoKey(JsonUtil.GetString(prof, "repository", "")) != InstallerBackend.RepoKey(repo))
            {
                List<object> hist = JsonUtil.GetList(prof, "history");
                if (hist != null)
                {
                    string prevRepo = JsonUtil.GetString(prof, "repository", "");
                    for (int i = 0; i < hist.Count; i++)
                    {
                        Dictionary<string, object> rec = hist[i] as Dictionary<string, object>;
                        if (rec != null && !rec.ContainsKey("repository")) rec["repository"] = prevRepo;
                    }
                }
                prof["repository"] = repo;
                prof["release"] = null;
                prof["release_catalog"] = new List<object>();
                prof["selected_asset"] = "";
                prof["preferred_asset"] = "";
                prof.Remove("preferred_asset_tag");
                prof.Remove("installed_id");
                prof.Remove("installed_auto");
            }
            else
            {
                prof["repository"] = repo;
            }
            if (!Persist(false))
            {
                prof.Clear();
                foreach (KeyValuePair<string, object> kv in previous) prof[kv.Key] = kv.Value;
                return false;
            }
            UpdateRow(prof);
            _statusText.Text = "GitHub 地址已保存，请检查此行获取新软件源的附件。";
            return true;
        }

        private void ScheduleSave()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public bool Persist(bool quiet)
        {
            _saveTimer.Stop();
            try
            {
                _app.Save();
                return true;
            }
            catch (Exception ex)
            {
                _statusText.Text = "保存失败：" + ex.Message;
                return false;
            }
        }

        private void UpdateRow(Dictionary<string, object> prof)
        {
            UpdateRow(prof, false);
        }

        private void UpdateRow(Dictionary<string, object> prof, bool deferOrder)
        {
            string id = JsonUtil.GetString(prof, "id", "");
            Dictionary<string, object> release = JsonUtil.GetDict(prof, "release");
            Dictionary<string, object> asset = InstallerBackend.SelectedAsset(prof);
            string pkg = asset != null ? JsonUtil.GetString(asset, "name", "—") :
                (string.IsNullOrEmpty(JsonUtil.GetString(prof, "preferred_asset", "")) ? "—" : "未找到同类型附件");
            InstalledRecord installed = InstalledSoftware.MatchInstalled(prof, _installedIndex);
            string local;
            if (!_localScanned) local = "检测中…";
            else if (installed != null) local = !string.IsNullOrEmpty(installed.Version) ? installed.Version : "版本未知";
            else local = !string.IsNullOrEmpty(JsonUtil.GetString(prof, "installed_id", "")) ? "未检测到" : "未关联";

            string[] values = new string[]
            {
                JsonUtil.GetString(prof, "name", ""),
                JsonUtil.GetString(prof, "repository", ""),
                local,
                release != null ? JsonUtil.GetString(release, "tag", "—") : "—",
                pkg,
                asset != null ? DownloadEngine.SizeText(JsonUtil.GetLong(asset, "size")) : "—"
            };

            List<Dictionary<string, object>> cat = InstallerBackend.Catalog(prof);
            Dictionary<string, object> latest = cat.Count > 0 ? cat[0] : release;
            bool hasNewer = installed != null && latest != null &&
                            VersionUtil.InstalledUpdateAvailable(installed.Version, JsonUtil.GetString(latest, "tag", ""));
            bool pinned;
            bool isPinned = JsonUtil.TryGetExactBool(prof, "pinned", out pinned) && pinned;
            bool isPreview = release != null && GitHubBackend.IsReleasePreview(release, JsonUtil.GetString(release, "tag", ""));
            _grid.UpsertRow(id, values, installed != null, isPinned, hasNewer, isPreview, deferOrder);
            if (!deferOrder) _grid.ApplyOrder();
        }

        private KeyValuePair<List<string>, string> InlineChoices(string rowId, string colKey)
        {
            if ((colKey != "version" && colKey != "package") || RowPending(rowId))
            {
                return new KeyValuePair<List<string>, string>(null, "");
            }
            _grid.SelectRow(rowId);
            Dictionary<string, object> prof = CurrentProfile();
            if (prof == null) return new KeyValuePair<List<string>, string>(null, "");

            if (colKey == "version")
            {
                List<Dictionary<string, object>> cat = InstallerBackend.Catalog(prof);
                List<string> tags = new List<string>(cat.Count);
                for (int i = 0; i < cat.Count; i++) tags.Add(JsonUtil.GetString(cat[i], "tag", ""));
                Dictionary<string, object> rel = JsonUtil.GetDict(prof, "release");
                return new KeyValuePair<List<string>, string>(tags, rel != null ? JsonUtil.GetString(rel, "tag", "") : "");
            }
            Dictionary<string, object> curRel = JsonUtil.GetDict(prof, "release") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            List<Dictionary<string, object>> assets = GitHubBackend.Candidates(curRel, "安装器");
            List<string> names = new List<string>(assets.Count);
            for (int i = 0; i < assets.Count; i++) names.Add(JsonUtil.GetString(assets[i], "name", ""));
            return new KeyValuePair<List<string>, string>(names, JsonUtil.GetString(prof, "selected_asset", ""));
        }

        private void InlineCommit(string rowId, string colKey, string value)
        {
            if (Busy || RowPending(rowId) || _app.ManagerBusy) return;
            _grid.SelectRow(rowId);
            Dictionary<string, object> prof = CurrentProfile();
            if (prof == null) return;

            if (colKey == "version")
            {
                List<Dictionary<string, object>> cat = InstallerBackend.Catalog(prof);
                Dictionary<string, object> rel = null;
                for (int i = 0; i < cat.Count; i++)
                {
                    if (JsonUtil.GetString(cat[i], "tag", "") == value) { rel = cat[i]; break; }
                }
                if (rel == null) return;
                Dictionary<string, object> prev = (Dictionary<string, object>)JsonUtil.DeepClone(prof);
                List<Dictionary<string, object>> assets = GitHubBackend.Candidates(rel, "安装器");
                Dictionary<string, object> chosen = GitHubBackend.SelectAsset(prof, rel, assets, "安装器");
                prof["release"] = JsonUtil.DeepClone(rel);
                prof["selected_asset"] = chosen != null ? JsonUtil.GetString(chosen, "name", "") : "";
                if (!Persist(false))
                {
                    prof.Clear();
                    foreach (KeyValuePair<string, object> kv in prev) prof[kv.Key] = kv.Value;
                    return;
                }
                _progressBar.Value = 0;
                UpdateRow(prof);
                return;
            }
            if (colKey == "package")
            {
                GitHubBackend.RememberAsset(prof, value ?? "", JsonUtil.GetString(JsonUtil.GetDict(prof, "release"), "tag", ""));
                _progressBar.Value = 0;
                UpdateRow(prof);
                Persist(false);
            }
        }

        private void OpenSoftwareLibrary()
        {
            if (Busy || _app.ManagerBusy) return;
            if (_libraryWindow != null && _libraryWindow.IsVisible)
            {
                _libraryWindow.Activate();
                return;
            }
            _libraryWindow = new SoftwareLibraryWindow(
                _app,
                delegate(CatalogEntry entry, Window w) { return Add(entry.Repository, entry.Name, false); },
                delegate(string address)
                {
                    string key = InstallerBackend.RepoKey(address);
                    for (int i = 0; i < _app.InstallerProfiles.Count; i++)
                    {
                        if (InstallerBackend.RepoKey(JsonUtil.GetString(_app.InstallerProfiles[i], "repository", "")) == key) return true;
                    }
                    return false;
                },
                delegate { return !Busy && !_app.ManagerBusy && !_app.IsClosing; },
                delegate { return _app.BuildNetworkRoute(); },
                false);
            _libraryWindow.Closed += delegate { _libraryWindow = null; };
            _libraryWindow.ShowDialog();
        }

        private bool Add(string address, string name, bool check)
        {
            if (Busy || _app.ManagerBusy) return false;
            string repo;
            try
            {
                repo = RepositoryUtil.Normalize(address ?? _repoInput.Text);
            }
            catch (Exception ex)
            {
                _statusText.Text = ex.Message;
                return false;
            }
            Dictionary<string, object> prof = null;
            for (int i = 0; i < _app.InstallerProfiles.Count; i++)
            {
                if (InstallerBackend.RepoKey(JsonUtil.GetString(_app.InstallerProfiles[i], "repository", "")) == InstallerBackend.RepoKey(repo))
                {
                    prof = _app.InstallerProfiles[i];
                    break;
                }
            }
            bool created = prof == null;
            if (created)
            {
                int slash = repo.LastIndexOf('/');
                string fallbackName = slash >= 0 ? repo.Substring(slash + 1) : repo;
                prof = new Dictionary<string, object>(StringComparer.Ordinal);
                prof["id"] = Guid.NewGuid().ToString("N");
                prof["name"] = !string.IsNullOrEmpty(name) ? name : fallbackName;
                prof["repository"] = repo;
                prof["release"] = null;
                prof["selected_asset"] = "";
                prof["preferred_asset"] = "";
                prof["history"] = new List<object>();
                _app.InstallerProfiles.Add(prof);
                UpdateRow(prof);
            }
            string id = JsonUtil.GetString(prof, "id", "");
            _grid.SelectRow(id);
            _repoInput.Text = "";
            if (Persist(false))
            {
                if (check) Run("check", false);
                return true;
            }
            if (created)
            {
                _app.InstallerProfiles.Remove(prof);
                _grid.RemoveRow(id);
            }
            return false;
        }

        private void RenameSelected()
        {
            if (Busy) return;
            Dictionary<string, object> prof = CurrentProfile();
            if (prof == null || RowPending(JsonUtil.GetString(prof, "id", ""))) return;
            string newName = PromptHelper.AskString(_app, "软件名称", "自定义软件名称：", JsonUtil.GetString(prof, "name", ""), false);
            if (!string.IsNullOrWhiteSpace(newName))
            {
                prof["name"] = newName.Trim();
                UpdateRow(prof);
                Persist(false);
            }
        }

        private void Remove()
        {
            Dictionary<string, object> prof = CurrentProfile();
            if (Busy || prof == null || RowPending(JsonUtil.GetString(prof, "id", ""))) return;
            List<object> hist = JsonUtil.GetList(prof, "history");
            if (hist != null && hist.Count > 0)
            {
                _statusText.Text = "请先清空此行下载包，再移除记录。";
                return;
            }
            string id = JsonUtil.GetString(prof, "id", "");
            _app.InstallerProfiles.Remove(prof);
            _grid.RemoveRow(id);
            Persist(false);
        }

        public void TogglePause()
        {
            if (!CanPause) return;
            if (_control.IsPaused)
            {
                _control.Resume();
                _pauseBtn.Content = "⏸";
                _statusText.Text = "正在继续下载…";
            }
            else
            {
                _control.Pause();
                _pauseBtn.Content = "▶";
                _progressBar.IsIndeterminate = false;
                _statusText.Text = "已暂停下载，点击 ▶ 继续。";
            }
            _app.RefreshLogTaskControls();
        }

        private void Run(string action, bool allRows)
        {
            if (Busy || _app.ManagerBusy || _app.IsClosing)
            {
                _statusText.Text = "请等待当前操作结束。";
                return;
            }
            if (action == "uninstall")
            {
                UninstallSelected();
                return;
            }
            List<Dictionary<string, object>> rows;
            if (allRows)
            {
                rows = new List<Dictionary<string, object>>(_app.InstallerProfiles);
            }
            else
            {
                Dictionary<string, object> cur = CurrentProfile();
                rows = cur != null ? new List<Dictionary<string, object>> { cur } : new List<Dictionary<string, object>>();
            }
            if (rows.Count == 0)
            {
                _statusText.Text = "请先添加软件或选择一行。";
                return;
            }

            if (allRows && action == "download")
            {
                List<Dictionary<string, object>> filtered = new List<Dictionary<string, object>>();
                List<Dictionary<string, object>> skipped = new List<Dictionary<string, object>>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (InstalledSoftware.IsProfileUpToDate(rows[i], _installedRecords)) skipped.Add(rows[i]);
                    else filtered.Add(rows[i]);
                }
                for (int i = 0; i < skipped.Count; i++)
                {
                    Dictionary<string, object> p = skipped[i];
                    InstalledRecord rec = InstalledSoftware.MatchInstalled(p, _installedIndex);
                    string ver = rec != null ? rec.Version : "";
                    Dictionary<string, object> rel = JsonUtil.GetDict(p, "release");
                    string latest = JsonUtil.GetString(rel, "tag", "");
                    Write(string.Format(CultureInfo.InvariantCulture, "{0}：当前本地安装版本 ({1}) 大于等于最新版本 ({2})，跳过安装。",
                        JsonUtil.GetString(p, "name", ""), ver, latest));
                }
                if (filtered.Count == 0)
                {
                    string msg = "所有软件当前本地安装版本均已大于等于最新版本，跳过安装。";
                    _statusText.Text = msg;
                    Write(msg);
                    return;
                }
                rows = filtered;
            }

            if (allRows)
            {
                string actionDesc = action == "check" ? "检查" : (action == "download" ? "下载" : "安装/更新");
                Write(string.Format(CultureInfo.InvariantCulture, "开始批量{0}共 {1} 款安装向导软件…", actionDesc, rows.Count));
            }

            NetworkRoute route = _app.BuildNetworkRoute();
            string directory = TargetDirectory();
            int workers = _app.DownloadWorkers;
            bool prerelease = _app.IncludePrerelease;
            List<InstalledRecord> installedSnapshot = new List<InstalledRecord>(_installedRecords);

            for (int i = 0; i < rows.Count; i++)
            {
                Dictionary<string, object> snap = (Dictionary<string, object>)JsonUtil.DeepClone(rows[i]);
                string snapId = JsonUtil.GetString(snap, "id", "");
                string snapRepo = JsonUtil.GetString(snap, "repository", "");
                string snapName = JsonUtil.GetString(snap, "name", "");
                bool forceRefresh = (action == "check" && !allRows);

                _tasks.Submit(PageKey, snapId, action == "check" ? "check" : "download",
                    delegate(Action<string, object> emit, DownloadControl ctrl)
                    {
                        Dictionary<string, object> profile = snap;
                        NetworkRoute logged = GitHubMirrorUtil.LoggedRoute(route, delegate(double? p, string txt) { emit("log", snapName + "：" + txt); });
                        ctrl.CheckCancel();
                        if (action == "check" || action == "update" || action == "download" || JsonUtil.GetDict(profile, "release") == null)
                        {
                            profile = InstallerBackend.Refresh(profile, logged, prerelease, forceRefresh);
                            ctrl.CheckCancel();
                            emit("profile", profile);
                        }
                        if (action == "check") return;
                        if (action == "download" && InstalledSoftware.IsProfileUpToDate(profile, installedSnapshot))
                        {
                            emit("skip_installed", profile);
                            return;
                        }
                        if (action == "download" && (InstallerBackend.SelectedAsset(profile) == null || InstallerBackend.CachedDownload(profile, true) != null))
                        {
                            return;
                        }
                        emit("transfer", null);
                        string path;
                        profile = InstallerBackend.Prepare(profile, directory, logged,
                            delegate(double? p, string txt) { emit("progress", new KeyValuePair<double?, string>(p, snapName + "：" + txt)); },
                            ctrl, workers, out path);
                        emit("downloaded", new object[] { profile, path, action == "install" || action == "update" });
                    },
                    delegate(SoftwareJob job, string ev, object val)
                    {
                        HandleTaskEvent(job, ev, val, snapRepo);
                    });
            }
        }

        private void HandleTaskEvent(SoftwareJob job, string ev, object val, string repository)
        {
            string identifier = job.RowId;
            Dictionary<string, object> prof = FindProfileById(identifier);
            if (prof != null && JsonUtil.GetString(prof, "repository", "") != repository) prof = null;

            _app.UpdateSoftwareDownload(job, ev, val, prof == null ? identifier : JsonUtil.GetString(prof, "name", ""));

            if (ev == "done")
            {
                _grid.RefreshRowActionsById(identifier);
                if (!_tasks.HasPage(PageKey, null))
                {
                    _cancelBtn.Visibility = Visibility.Collapsed;
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                }
                if (job.Kind == "download" && job.Started)
                {
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                    _control = new DownloadControl();
                    _ownsControl = true;
                }
                return;
            }
            if (prof == null) return;
            string profName = JsonUtil.GetString(prof, "name", "");

            if (ev == "queued" || ev == "started")
            {
                string st = job.Kind == "check" ? "检查中" : (job.Started ? "下载中" : "排队中");
                _grid.RefreshRowActionsById(identifier);
                _cancelBtn.Visibility = Visibility.Visible;
                _statusText.Text = profName + "：" + st;
                if (ev == "started")
                {
                    if (job.Kind == "check" || JsonUtil.GetDict(prof, "release") == null)
                    {
                        Write(profName + "：开始检查更新…");
                    }
                    else
                    {
                        Write(profName + "：正在准备安装包…");
                    }
                }
                if (ev == "started" && job.Kind == "download")
                {
                    if (_ownsControl && _control != null) { try { _control.Dispose(); } catch { } }
                    _control = job.Control;
                    _ownsControl = false;
                    _progressBar.IsIndeterminate = false;
                    _progressBar.Value = 0;
                }
            }
            else if (ev == "skip_installed")
            {
                Dictionary<string, object> v = val as Dictionary<string, object>;
                InstalledRecord rec = InstalledSoftware.MatchInstalled(v, _installedIndex);
                string ver = rec != null ? rec.Version : "";
                string latest = JsonUtil.GetString(JsonUtil.GetDict(v, "release"), "tag", "");
                string msg = string.Format(CultureInfo.InvariantCulture, "{0}：当前本地安装版本 ({1}) 大于等于最新版本 ({2})，跳过安装。",
                    JsonUtil.GetString(v, "name", ""), ver, latest);
                _statusText.Text = msg;
                Write(msg);
            }
            else if (ev == "profile")
            {
                Dictionary<string, object> v = val as Dictionary<string, object>;
                if (v != null)
                {
                    object relObj, catObj;
                    v.TryGetValue("release", out relObj);
                    v.TryGetValue("release_catalog", out catObj);
                    prof["release"] = relObj;
                    prof["release_catalog"] = catObj ?? new List<object>();
                    prof["selected_asset"] = JsonUtil.GetString(v, "selected_asset", "");
                    UpdateRow(prof);
                    ScheduleSave();
                    if (job.Kind == "check")
                    {
                        string msg = profName + "：检查完成。";
                        _statusText.Text = msg;
                        Write(msg);
                    }
                }
            }
            else if (ev == "downloaded")
            {
                object[] tuple = val as object[];
                if (tuple != null && tuple.Length >= 3)
                {
                    Dictionary<string, object> updated = tuple[0] as Dictionary<string, object>;
                    string path = tuple[1] as string;
                    bool launch = (bool)tuple[2];
                    ReplaceProfile(updated);
                    string updatedName = JsonUtil.GetString(updated, "name", "");
                    Write(updatedName + "：安装包已就绪。");
                    if (Persist(true) && launch && !job.Control.IsCancelled && !job.CancelRequested && !_app.IsClosing && !string.IsNullOrEmpty(path))
                    {
                        if (AppTheme.SafeShellOpen(path))
                        {
                            string msg = updatedName + "：已打开安装向导。";
                            _statusText.Text = msg;
                            Write(msg);
                        }
                        else
                        {
                            string msg = "打开安装器失败：" + path;
                            _statusText.Text = msg;
                            Write(msg);
                        }
                    }
                }
            }
            else if (ev == "transfer")
            {
                _pauseBtn.Content = "⏸";
                _pauseBtn.Visibility = Visibility.Visible;
                if (JsonUtil.GetDict(prof, "release") == null) Write(profName + "：开始下载安装包…");
            }
            else if (ev == "progress")
            {
                KeyValuePair<double?, string> p = (KeyValuePair<double?, string>)val;
                if (!job.Control.IsPaused)
                {
                    string pText = p.Value ?? "";
                    _statusText.Text = pText;
                    if (!p.Key.HasValue)
                    {
                        _progressBar.IsIndeterminate = true;
                    }
                    else
                    {
                        _progressBar.IsIndeterminate = false;
                        _progressBar.Value = p.Key.Value;
                        if (job.Control.Phase == "committing" || p.Key.Value >= 75.0) _pauseBtn.Visibility = Visibility.Collapsed;
                    }
                    bool throttle = (job.Control.Phase != "committing") &&
                                    (!p.Key.HasValue || p.Key.Value < 75.0) &&
                                    (pText.IndexOf("正在下载", StringComparison.Ordinal) >= 0 || pText.IndexOf("下载：", StringComparison.Ordinal) >= 0);
                    if (throttle)
                    {
                        double now = _mono.Elapsed.TotalSeconds;
                        if (now - _lastDownloadLogSec < 1.5) return;
                        _lastDownloadLogSec = now;
                    }
                    Write(pText);
                }
            }
            else if (ev == "log")
            {
                Write(val != null ? val.ToString() : "");
            }
            else if (ev == "error" || ev == "cancelled")
            {
                string msg = profName + "：" + (val != null ? val.ToString() : "");
                _statusText.Text = msg;
                Write(msg);
            }
        }

        public void RequestStop()
        {
            _tasks.CancelPage(PageKey);
            _app.RefreshLogTaskControls();
        }

        private void Clear(bool allRows)
        {
            if (Busy || _app.ManagerBusy || _app.IsClosing) return;
            List<Dictionary<string, object>> rows;
            if (allRows)
            {
                rows = new List<Dictionary<string, object>>(_app.InstallerProfiles);
            }
            else
            {
                Dictionary<string, object> cur = CurrentProfile();
                rows = cur != null ? new List<Dictionary<string, object>> { cur } : new List<Dictionary<string, object>>();
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (RowPending(JsonUtil.GetString(rows[i], "id", "")))
                {
                    _statusText.Text = "所选软件仍有检查或下载任务，请完成或取消后再清理。";
                    return;
                }
            }
            if (rows.Count == 0) return;
            int count = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                List<object> h = JsonUtil.GetList(rows[i], "history");
                if (h != null) count += h.Count;
            }
            if (!PromptHelper.Confirm(_app, "清空下载包",
                string.Format(CultureInfo.InvariantCulture, "删除所选范围内的 {0} 个已记录安装包及当前附件缓存？\n已安装的软件不会被删除。", count),
                false))
            {
                return;
            }
            _clearing = true;
            _statusText.Text = "正在清理安装包及下载缓存…";
            List<Dictionary<string, object>> snapshots = new List<Dictionary<string, object>>(rows.Count);
            for (int i = 0; i < rows.Count; i++) snapshots.Add((Dictionary<string, object>)JsonUtil.DeepClone(rows[i]));
            Thread t = new Thread(delegate()
            {
                List<Dictionary<string, object>> updatedProfiles = new List<Dictionary<string, object>>(snapshots.Count);
                List<string> allErrors = new List<string>();
                try
                {
                    for (int i = 0; i < snapshots.Count; i++)
                    {
                        List<string> errs;
                        Dictionary<string, object> updated = InstallerBackend.ClearHistory(snapshots[i], out errs);
                        updatedProfiles.Add(updated);
                        if (errs != null && errs.Count > 0) allErrors.AddRange(errs);
                    }
                    _events.Enqueue(new PageEvent { Kind = "cleared", Profiles = updatedProfiles, Errors = allErrors });
                }
                catch (Exception ex)
                {
                    allErrors.Add(ex.Message);
                    _events.Enqueue(new PageEvent { Kind = "cleared", Profiles = updatedProfiles, Errors = allErrors });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ReplaceProfile(Dictionary<string, object> prof)
        {
            ReplaceProfile(prof, false);
        }

        private void ReplaceProfile(Dictionary<string, object> prof, bool deferOrder)
        {
            string id = JsonUtil.GetString(prof, "id", "");
            for (int i = 0; i < _app.InstallerProfiles.Count; i++)
            {
                Dictionary<string, object> existing = _app.InstallerProfiles[i];
                if (JsonUtil.GetString(existing, "id", "") == id)
                {
                    prof["installed_id"] = JsonUtil.GetString(existing, "installed_id", "");
                    object autoObj;
                    prof["installed_auto"] = !existing.TryGetValue("installed_auto", out autoObj) || !(autoObj is bool) || (bool)autoObj;
                    bool existingPinned;
                    if (JsonUtil.TryGetExactBool(existing, "pinned", out existingPinned)) prof["pinned"] = existingPinned;
                    else prof.Remove("pinned");
                    string existingName = JsonUtil.GetString(existing, "name", "");
                    if (!string.IsNullOrEmpty(existingName)) prof["name"] = existingName;
                    _app.InstallerProfiles[i] = prof;
                    UpdateRow(prof, deferOrder);
                    return;
                }
            }
        }

        private void OpenFolder()
        {
            string dir = TargetDirectory();
            try
            {
                Directory.CreateDirectory(dir);
                if (!AppTheme.SafeShellOpen(dir)) _statusText.Text = "打开目录失败：" + dir;
            }
            catch (Exception ex)
            {
                _statusText.Text = "打开目录失败：" + ex.Message;
            }
        }

        private void Poll()
        {
            PageEvent ev;
            while (_events.TryDequeue(out ev))
            {
                if (ev.Kind == "cleared")
                {
                    _clearing = false;
                    if (ev.Profiles != null)
                    {
                        for (int i = 0; i < ev.Profiles.Count; i++)
                        {
                            ReplaceProfile(ev.Profiles[i], true);
                        }
                        _grid.ApplyOrder();
                    }
                    if (ev.Errors != null && ev.Errors.Count > 0)
                    {
                        string msg = "清理失败：" + string.Join("；", ev.Errors);
                        _statusText.Text = msg;
                        Write(msg);
                    }
                    else
                    {
                        _statusText.Text = "下载包清理完成。";
                    }
                    Persist(false);
                    if (!PendingDownloads)
                    {
                        _progressBar.Value = 0;
                        _pauseBtn.Visibility = Visibility.Collapsed;
                    }
                    continue;
                }
                if (ev.Kind == "installed")
                {
                    _localScanning = false;
                    bool firstScan = !_localScanned;
                    _localScanned = true;
                    List<InstalledRecord> records = ev.Records ?? new List<InstalledRecord>();
                    System.Text.StringBuilder sigSb = new System.Text.StringBuilder();
                    for (int i = 0; i < records.Count; i++)
                    {
                        sigSb.Append(records[i].Id).Append('|').Append(records[i].Version).Append('|').Append(records[i].Name).Append('\n');
                    }
                    string newSig = sigSb.ToString();
                    bool recordsChanged = _installedSignature != null && _installedSignature != newSig;
                    _installedSignature = newSig;
                    _installedRecords = records;
                    _installedIndex = InstalledSoftware.BuildIndex(records);

                    bool changed = false;
                    for (int i = 0; i < _app.InstallerProfiles.Count; i++)
                    {
                        Dictionary<string, object> prof = _app.InstallerProfiles[i];
                        InstalledRecord matched = InstalledSoftware.MatchInstalled(prof, _installedIndex);
                        if (matched != null && string.IsNullOrEmpty(JsonUtil.GetString(prof, "installed_id", "")))
                        {
                            prof["installed_id"] = matched.Id;
                            changed = true;
                        }
                        UpdateRow(prof, true);
                    }
                    _grid.ApplyOrder();
                    if (changed) Persist(true);
                    if (firstScan || recordsChanged || !ev.Silent)
                    {
                        Write(string.Format(CultureInfo.InvariantCulture, "Windows 已安装软件扫描完成，已加载 {0} 条记录。", records.Count));
                    }
                }
                else if (ev.Kind == "installed_error")
                {
                    _localScanning = false;
                    string msg = "读取已安装软件失败：" + ev.Text;
                    _statusText.Text = msg;
                    Write(msg);
                }
            }
        }

        public void DisposeResources()
        {
            try { _saveTimer.Stop(); } catch { }
            try { _pollTimer.Stop(); } catch { }
            try { _installedPollTimer.Stop(); } catch { }
            try { if (_initScanTimer != null) _initScanTimer.Stop(); } catch { }
            try { if (_uninstallTimer != null) _uninstallTimer.Stop(); } catch { }
            if (_ownsControl && _control != null)
            {
                try { _control.Dispose(); } catch { }
            }
        }

        public void Write(string text)
        {
            _app.WriteLog(text);
        }
    }
}
