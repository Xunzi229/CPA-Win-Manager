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
    public sealed partial class PortablePage : IManagerPage
    {
        private sealed class LocalCacheItem
        {
            public string Signature;
            public string Version;
        }

        private enum PageEventKind { Backups, Progress, Cancelled, Error, Done }

        private sealed class PageEvent
        {
            public PageEventKind Kind;
            public int Token;
            public double? Progress;
            public string Text;
            public Dictionary<string, string> BackupLabels;
            public bool AnyBackup;
        }

        private readonly MainWindow _app;
        private readonly string _root;
        private readonly SoftwareTasks _tasks;
        private readonly ReleaseCache _cache;
        private readonly ConcurrentQueue<PageEvent> _events = new ConcurrentQueue<PageEvent>();
        private readonly Dictionary<string, ReleaseCatalog> _rowCatalogs = new Dictionary<string, ReleaseCatalog>(StringComparer.Ordinal);
        private readonly Dictionary<string, LocalCacheItem> _localVersions = new Dictionary<string, LocalCacheItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rowBackupLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _anyBackupAvailable;
        private int _backupScanGen;
        private readonly SoftwarePageProgress _progress;
        private List<Dictionary<string, object>> _savedProfilesSnapshot;
        private readonly ProfileAutoSave _autoSave;
        private readonly DispatcherTimer _pollTimer;

        private readonly StackPanel _rootPanel;
        private readonly Button _addBtn;
        private readonly Button _checkAllBtn;
        private readonly Button _removeBtn;
        private readonly Button _clearAllBtn;
        private readonly Button _libraryBtn;
        private readonly FrozenActionGrid _grid;
        private readonly TableResizerControl _resizer;
        private readonly TextBox _repoEntry;
        private readonly TextBox _preserveEntry;
        private readonly ComboBox _assetCombo;
        private readonly Button _checkBtn;
        private readonly TextBlock _saveNoticeText;
        private readonly TextBlock _statusText;
        private readonly Button _restartAdminBtn;
        private readonly ProgressBar _progressBar;
        private readonly Button _pauseBtn;
        private readonly Button _cancelBtn;

        private Dictionary<string, object> _profile;
        private ReleaseCatalog _catalog = new ReleaseCatalog(new List<Dictionary<string, object>>());
        private Dictionary<string, object> _release;
        private List<Dictionary<string, object>> _assets = new List<Dictionary<string, object>>();
        private string _selectedVersionTag = "";
        private List<string> _versionChoices = new List<string>();
        private bool _busy;
        private bool _downloading;
        private bool _loadingProfile = true;
        private bool _repositoryEditing;
        private bool _preserveEditing;
        private bool _suppressAssetChanged;
        private int _generation;
        private DownloadControl _cancelEvent = new DownloadControl();
        private bool _ownsCancelEvent = true;
        private SoftwareLibraryWindow _libraryWindow;

        public string PageKey { get { return "custom"; } }
        public bool Busy { get { return _busy; } }
        public bool Checking { get { return _tasks.HasPage(PageKey, SoftwareJobKind.Check); } }
        public bool PendingDownloads { get { return _tasks.HasPage(PageKey, SoftwareJobKind.Download); } }
        public bool CanPause { get { return _downloading && _pauseBtn.Visibility == Visibility.Visible && _cancelEvent.Phase != "committing"; } }
        public bool IsPaused { get { return _cancelEvent.IsPaused; } }
        public bool CanCancel { get { return _cancelBtn.Visibility == Visibility.Visible; } }
        public UIElement RootElement { get { return _rootPanel; } }

        public string TargetDirectory()
        {
            string dir = _profile != null ? JsonUtil.GetString(_profile, "directory", "") : "";
            if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(_root, "CustomApps");
            return Path.GetFullPath(dir);
        }

        public void ResetRemoteVersions()
        {
            _grid.CloseEditor();
            _rowCatalogs.Clear();
            ResetSelection();
            UpdateLabels(null);
            SetWidgetStates(false);
        }

        public PortablePage(MainWindow app, string root)
        {
            _app = app;
            _root = root;
            _tasks = app.SharedTasks;
            _cache = app.ProfileStore.Portable;

            AppConfig.EnsureIds(app.CustomProfiles);
            bool prerelease = app.IncludePrerelease;
            for (int i = 0; i < app.CustomProfiles.Count; i++)
            {
                Dictionary<string, object> prof = app.CustomProfiles[i];
                if (!prof.ContainsKey("directory") || !(prof["directory"] is string)) prof["directory"] = "";
                if (!prof.ContainsKey("repository") || !(prof["repository"] is string)) prof["repository"] = "";
                if (!prof.ContainsKey("preserve") || !(prof["preserve"] is string)) prof["preserve"] = "";
                SoftwareProfile profile = new SoftwareProfile(prof);
                if (!prof.ContainsKey("preferred_asset"))
                    GitHubBackend.RememberAsset(prof, profile.SelectedAsset, profile.SelectedVersion);
                ReleaseCatalog cached = new ReleaseCatalog(_cache.Get(profile.Repository, prerelease, null));
                if (cached.Count > 0)
                {
                    _rowCatalogs[profile.Id] = cached;
                    profile.LatestVersion = JsonUtil.GetString(cached.PreferredPortable(profile), "tag", "");
                }
            }
            _savedProfilesSnapshot = CloneProfiles(app.CustomProfiles);

            _autoSave = new ProfileAutoSave(() => Busy || _app.ManagerBusy, () => Persist(true));

            _rootPanel = new StackPanel { Margin = new Thickness(16, 12, 16, 6) };
            _rootPanel.IsVisibleChanged += delegate(object s, DependencyPropertyChangedEventArgs e)
            {
                if (e.NewValue is bool && (bool)e.NewValue) RefreshClearAllButton();
            };

            // Toolbar
            Grid toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _addBtn = new Button { Content = "选择解压目录添加" };
            ApplyStyle(_addBtn, "PrimaryButton");
            _addBtn.Click += delegate { Add(); };
            HelpHintHelper.Attach(_addBtn, "选择免安装软件的解压目录并添加一条软件记录，ZIP 解压或单文件 EXE 保存到此目录。双击表格中的安装目录可修改，右键也可选择目录。\nEXE / MSI 安装器请使用安装向导软件页，下载目录在设置中统一配置。");
            Grid.SetColumn(_addBtn, 0);
            toolbar.Children.Add(_addBtn);

            _checkAllBtn = new Button { Content = "全部检查", Margin = new Thickness(8, 0, 0, 0) };
            _checkAllBtn.Click += delegate { Check(true); };
            HelpHintHelper.Attach(_checkAllBtn, "手动检查所有软件的最新版本和附件。选中软件只使用缓存，不会自动联网检查。检查时其他软件行仍可操作。");
            Grid.SetColumn(_checkAllBtn, 1);
            toolbar.Children.Add(_checkAllBtn);

            _removeBtn = new Button { Content = "移除记录", Margin = new Thickness(8, 0, 0, 0) };
            _removeBtn.Click += delegate { Remove(); };
            HelpHintHelper.Attach(_removeBtn, "仅移除软件配置记录，保留已安装文件。");
            Grid.SetColumn(_removeBtn, 2);
            toolbar.Children.Add(_removeBtn);

            _clearAllBtn = new Button { Content = "清理所有备份", Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
            ApplyStyle(_clearAllBtn, "DangerButton");
            _clearAllBtn.Click += delegate { ClearAllBackups(); };
            HelpHintHelper.Attach(_clearAllBtn, "清理免安装软件列表中所有安装目录的安装备份，包括旧版共用备份。");
            Grid.SetColumn(_clearAllBtn, 3);
            toolbar.Children.Add(_clearAllBtn);

            _libraryBtn = new Button { Content = "软件库" };
            ApplyStyle(_libraryBtn, "SoftAccentButton");
            _libraryBtn.Click += delegate { OpenSoftwareLibrary(); };
            HelpHintHelper.Attach(_libraryBtn, "从软件库或 GitHub 搜索选择项目，选择安装目录后添加到免安装软件列表。");
            Grid.SetColumn(_libraryBtn, 5);
            toolbar.Children.Add(_libraryBtn);
            _rootPanel.Children.Add(toolbar);

            // Table
            TableColumnDef[] cols = new TableColumnDef[]
            {
                new TableColumnDef("directory", "软件安装目录", 210, true),
                new TableColumnDef("repository", "GitHub 地址", 230, true),
                new TableColumnDef("local", "本地版本", 92, false) { HasUpdateBadge = true },
                new TableColumnDef("version", "选择安装版本 ▾", 136, false) { HasPreviewBadge = true },
                new TableColumnDef("package", "对应包 ▾", 200, true),
                new TableColumnDef("size", "包大小", 86, false)
            };
            ActionColumnDef[] acts = new ActionColumnDef[]
            {
                new ActionColumnDef("check", "检查", 52),
                new ActionColumnDef("install", "安装 / 更新", 88),
                new ActionColumnDef("open", "打开目录", 76),
                new ActionColumnDef("clear", "清空安装备份", 136)
            };
            Dictionary<string, string> actHelp = new Dictionary<string, string>
            {
                { "check", "手动获取该软件的最新版本和附件。选中软件行不会自动检查。" },
                { "install", "安装所选版本和附件到此行的软件目录。仅替换包内同名文件，包外文件不删除；额外保留的文件和目录不会被覆盖。任务按下载队列顺序执行。" },
                { "open", "打开此行软件的安装目录。" },
                { "clear", "清理当前软件的安装备份。仅有旧版共用备份时，按钮会显示旧版备份数量。清理前会确认范围。" }
            };

            _grid = new FrozenActionGrid(
                cols, acts,
                app.TableHeightPortable, app.TableRowHeight,
                RunRowAction,
                delegate { return !_busy && !_app.ManagerBusy && !_app.IsClosing; },
                delegate { return true; },
                delegate(string row, string action) { return action == "open" || !RowPending(row); },
                ActionMuted,
                ActionLabel,
                actHelp,
                InlineChoices,
                InlineCommit,
                delegate { return !_busy || (_downloading && _cancelEvent.Phase != "committing"); },
                AddressValue,
                AddressCommit,
                delegate { return _app.CustomProfiles; },
                delegate { return Persist(true); });

            _grid.SetRowPendingCheck(RowPending);
            _grid.SelectionChanged += OnTableSelected;
            _grid.RowRightClicked += OnContextMenu;
            _rootPanel.Children.Add(_grid);

            _resizer = new TableResizerControl(
                _grid,
                delegate(int h) { _app.SetTableHeight("portable", h); },
                delegate(int rh, bool p) { _app.SetTableRowHeight(rh, p); },
                delegate { return _app.TableRowHeight; },
                AppConfig.DefaultPortableRows);
            _resizer.Margin = new Thickness(0, 2, 0, 6);
            _rootPanel.Children.Add(_resizer);

            // Editor fields
            _repoEntry = AddLabeledEntry("GitHub 地址：",
                "GitHub 地址为空时可直接填写；已有地址双击输入框或表格可修改，回车保存；表格编辑可按 Esc 取消。软件源地址必须唯一。配置修改后自动保存，无需手动保存。",
                "repository");
            _repoEntry.TextChanged += delegate
            {
                if (!_loadingProfile) InvalidateSelection();
            };

            _preserveEntry = AddLabeledEntry("额外保留文件 / 目录：",
                "默认留空。填写安装包内需要避免覆盖的配置或数据的相对路径，用分号分隔，例如 config.yaml;data。已有内容双击可修改。配置修改后自动保存，无需手动保存。",
                "preserve");

            // Package selector row
            Grid pkgRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            pkgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            pkgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pkgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock pkgLbl = new TextBlock { Text = "对应包：", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pkgLbl, 0);
            pkgRow.Children.Add(pkgLbl);

            _assetCombo = new ComboBox();
            _assetCombo.SelectionChanged += OnAssetComboChanged;
            Grid.SetColumn(_assetCombo, 1);
            pkgRow.Children.Add(_assetCombo);

            _checkBtn = new Button { Content = "检查 / 获取附件", Margin = new Thickness(8, 0, 0, 0) };
            ApplyStyle(_checkBtn, "PrimaryButton");
            _checkBtn.Click += delegate { Check(false); };
            HelpHintHelper.Attach(_checkBtn, "手动检查当前软件的版本和附件，替换已有缓存。点击表格中的安装版本或对应包可以选择，也可以在此下拉框选择附件。配置会自动保存。");
            Grid.SetColumn(_checkBtn, 2);
            pkgRow.Children.Add(_checkBtn);
            _rootPanel.Children.Add(pkgRow);

            _saveNoticeText = new TextBlock
            {
                Foreground = AppTheme.Brush(AppTheme.WarningColor),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _rootPanel.Children.Add(_saveNoticeText);

            _statusText = new TextBlock
            {
                Text = "添加软件，填写 GitHub 地址后获取发布附件。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8)
            };
            _rootPanel.Children.Add(_statusText);

            _restartAdminBtn = new Button
            {
                Content = "以管理员身份重启",
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };
            _restartAdminBtn.Click += delegate { RestartAsAdmin(); };
            _rootPanel.Children.Add(_restartAdminBtn);

            Grid progRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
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
            _progress = new SoftwarePageProgress(_progressBar, _pauseBtn, SetStatus, Write);

            _cancelBtn = new Button { Content = "取消任务", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            _cancelBtn.Click += delegate { RequestStop(); };
            Grid.SetColumn(_cancelBtn, 2);
            progRow.Children.Add(_cancelBtn);
            _rootPanel.Children.Add(progRow);

            RefreshNames();
            RefreshBackupCacheAsync();
            Write("[免安装软件] 管理页面已就绪。");
            _loadingProfile = false;

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _pollTimer.Tick += delegate { Poll(); };
            _pollTimer.Start();
        }

        private TextBox AddLabeledEntry(string label, string hint, string key)
        {
            Grid row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0);
            row.Children.Add(lbl);

            TextBox tb = new TextBox();
            HelpHintHelper.Attach(tb, hint);
            tb.MouseDoubleClick += delegate { EditEntry(key); };
            tb.GotFocus += delegate { FocusEntry(key); };
            tb.LostFocus += delegate { FinishEntryEdit(key); };
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Return) { FinishEntryEdit(key); e.Handled = true; }
            };
            tb.TextChanged += delegate { ScheduleSave(); };
            Grid.SetColumn(tb, 1);
            row.Children.Add(tb);
            _rootPanel.Children.Add(row);
            return tb;
        }

        private static void ApplyStyle(Button btn, string key)
        {
            AppTheme.ApplyStyle(btn, key);
        }

        private bool RowPending(string rowId)
        {
            return _tasks.Contains(PageKey, rowId);
        }

        private void GetInstallState(string rowId, out bool installed, out bool hasNewer)
        {
            installed = false;
            hasNewer = false;
            Dictionary<string, object> prof = FindProfileById(rowId);
            if (prof == null) return;
            LocalCacheItem cached;
            string local = (_localVersions.TryGetValue(rowId, out cached) ? cached.Version : null) ?? JsonUtil.GetString(prof, "local_version", null);
            if (string.IsNullOrEmpty(local)) return;
            installed = true;
            string selected = JsonUtil.GetString(prof, "selected_version", "");
            hasNewer = !string.IsNullOrEmpty(selected) && VersionUtil.InstalledUpdateAvailable(local, selected);
        }

        private bool ActionMuted(string rowId, string action)
        {
            if (action == "install")
            {
                bool installed, hasNewer;
                GetInstallState(rowId, out installed, out hasNewer);
                return installed && !hasNewer;
            }
            return false;
        }

        private string ActionLabel(string rowId, string action, string defaultLabel)
        {
            if (action == "clear")
            {
                string cachedLabel;
                return _rowBackupLabels.TryGetValue(rowId, out cachedLabel) ? cachedLabel : "清空安装备份";
            }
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

        public void SetTableHeight(int rows) { _grid.SetVisibleRows(rows); }
        public void SetRowHeight(int height) { _grid.SetRowHeight(height); }
    }
}
