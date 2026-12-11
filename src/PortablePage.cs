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
    public sealed class PortablePage : IManagerPage
    {
        private sealed class LocalCacheItem
        {
            public string Signature;
            public string Version;
        }

        private sealed class PageEvent
        {
            public string Kind;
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
        private readonly Dictionary<string, List<Dictionary<string, object>>> _rowCatalogs = new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, LocalCacheItem> _localVersions = new Dictionary<string, LocalCacheItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rowBackupLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _anyBackupAvailable;
        private int _backupScanGen;
        private readonly Stopwatch _mono = Stopwatch.StartNew();
        private double _lastDownloadLogSec = -10.0;
        private List<Dictionary<string, object>> _savedProfilesSnapshot;
        private readonly DispatcherTimer _saveTimer;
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
        private List<Dictionary<string, object>> _catalog = new List<Dictionary<string, object>>();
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
        public bool Checking { get { return _tasks.HasPage(PageKey, "check"); } }
        public bool PendingDownloads { get { return _tasks.HasPage(PageKey, "download"); } }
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

        public void ClearRowCatalogs()
        {
            _rowCatalogs.Clear();
        }

        public PortablePage(MainWindow app, string root)
        {
            _app = app;
            _root = root;
            _tasks = app.SharedTasks;
            _cache = app.SharedReleaseCache;

            AppConfig.EnsureIds(app.CustomProfiles);
            bool prerelease = app.IncludePrerelease;
            for (int i = 0; i < app.CustomProfiles.Count; i++)
            {
                Dictionary<string, object> prof = app.CustomProfiles[i];
                if (!prof.ContainsKey("directory") || !(prof["directory"] is string)) prof["directory"] = "";
                if (!prof.ContainsKey("repository") || !(prof["repository"] is string)) prof["repository"] = "";
                if (!prof.ContainsKey("preserve") || !(prof["preserve"] is string)) prof["preserve"] = "";
                if (!prof.ContainsKey("preferred_asset"))
                    GitHubBackend.RememberAsset(prof, JsonUtil.GetString(prof, "selected_asset", ""), JsonUtil.GetString(prof, "selected_version", ""));
                object cachedObj;
                if (prof.TryGetValue("release_catalog", out cachedObj) && GitHubBackend.ValidCatalog(cachedObj, JsonUtil.GetString(prof, "repository", "")))
                {
                    List<object> rawList = cachedObj as List<object>;
                    if (rawList != null)
                    {
                        List<Dictionary<string, object>> catList = new List<Dictionary<string, object>>(rawList.Count);
                        for (int c = 0; c < rawList.Count; c++) catList.Add((Dictionary<string, object>)rawList[c]);
                        _cache.Put(JsonUtil.GetString(prof, "repository", ""), catList, prerelease, null);
                    }
                }
                prof.Remove("release_catalog");
                List<Dictionary<string, object>> cached = _cache.Get(JsonUtil.GetString(prof, "repository", ""), prerelease, null);
                if (cached.Count > 0)
                {
                    _rowCatalogs[JsonUtil.GetString(prof, "id", "")] = cached;
                    prof["latest_version"] = JsonUtil.GetString(GitHubBackend.SelectPreferredRelease(cached, "便携安装", prof), "tag", "");
                }
            }
            _savedProfilesSnapshot = CloneProfiles(app.CustomProfiles);

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                if (_busy || _app.ManagerBusy) { _saveTimer.Start(); return; }
                Persist(true);
            };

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

        public void SetTableHeight(int rows) { _grid.SetVisibleRows(rows); }
        public void SetRowHeight(int height) { _grid.SetRowHeight(height); }

        private Dictionary<string, object> FindProfileById(string id)
        {
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                if (JsonUtil.GetString(_app.CustomProfiles[i], "id", "") == id) return _app.CustomProfiles[i];
            }
            return null;
        }

        private static string ProfileLabel(Dictionary<string, object> profile)
        {
            string dir = JsonUtil.GetString(profile, "directory", "");
            return !string.IsNullOrEmpty(dir) ? dir : JsonUtil.GetString(profile, "name", "");
        }

        private void SetStatus(string text)
        {
            _statusText.Text = text ?? "";
            bool showAdmin = (text != null) &&
                ((text.Contains("无法结束占用安装目录的进程") && text.Contains("请以相同权限运行管理器")) ||
                 (text.Contains("无法停止占用安装目录的服务") && text.Contains("请以管理员身份运行管理器")));
            _restartAdminBtn.Visibility = showAdmin ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetSaveStatus(string text)
        {
            _saveNoticeText.Text = text ?? "";
            bool show = text != null && (text.StartsWith("未保存", StringComparison.Ordinal) || text.StartsWith("自动保存失败", StringComparison.Ordinal));
            _saveNoticeText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RestartAsAdmin()
        {
            try
            {
                Elevation.LaunchElevatedManager();
            }
            catch (Exception ex)
            {
                Write("[免安装软件] 以管理员身份启动失败：" + ex.Message);
                PromptHelper.Error(_app, "管理员重启失败", ex.Message);
                return;
            }
            _app.Close();
        }

        public void UpdateLabels(Dictionary<string, object> only)
        {
            HashSet<string> desired = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _app.CustomProfiles.Count; i++) desired.Add(JsonUtil.GetString(_app.CustomProfiles[i], "id", ""));
            _grid.RemoveMissingRows(desired);

            List<Dictionary<string, object>> targets = only != null ? new List<Dictionary<string, object>> { only } : _app.CustomProfiles;
            for (int i = 0; i < targets.Count; i++)
            {
                Dictionary<string, object> prof = targets[i];
                string id = JsonUtil.GetString(prof, "id", "");
                string directory = JsonUtil.GetString(prof, "directory", "");
                string repo = JsonUtil.GetString(prof, "repository", "");

                string sig = "";
                if (!string.IsNullOrEmpty(directory))
                {
                    try
                    {
                        string metaFile = Path.Combine(directory, PortableBackend.MetadataFilename);
                        if (File.Exists(metaFile))
                        {
                            FileInfo fi = new FileInfo(metaFile);
                            sig = fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + fi.Length.ToString(CultureInfo.InvariantCulture);
                        }
                    }
                    catch { }
                }
                string cacheKey = directory + "\0" + repo + "\0" + sig;
                LocalCacheItem cached;
                string local;
                if (!_localVersions.TryGetValue(id, out cached) || cached.Signature != cacheKey)
                {
                    local = (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(repo))
                        ? PortableBackend.LocalVersion(directory, repo)
                        : JsonUtil.GetString(prof, "local_version", null);
                    _localVersions[id] = new LocalCacheItem { Signature = cacheKey, Version = local };
                }
                else
                {
                    local = cached.Version;
                }

                string[] values = new string[]
                {
                    string.IsNullOrEmpty(directory) ? "—" : directory,
                    repo,
                    string.IsNullOrEmpty(local) ? "尚无记录" : local,
                    NonEmpty(JsonUtil.GetString(prof, "selected_version", ""), "—"),
                    NonEmpty(JsonUtil.GetString(prof, "selected_asset", ""),
                        string.IsNullOrEmpty(JsonUtil.GetString(prof, "preferred_asset", "")) ? "—" : "未找到同类型附件"),
                    PackageSize(prof)
                };

                List<Dictionary<string, object>> cat;
                if (!_rowCatalogs.TryGetValue(id, out cat))
                {
                    cat = _cache.Get(repo, _app.IncludePrerelease, null);
                }
                string latest = JsonUtil.GetString(prof, "latest_version", null)
                                ?? (cat != null && cat.Count > 0 ? JsonUtil.GetString(cat[0], "tag", null) : null)
                                ?? JsonUtil.GetString(prof, "selected_version", null);
                string selVer = JsonUtil.GetString(prof, "selected_version", "");
                bool hasNewer = !string.IsNullOrEmpty(local) &&
                                (VersionUtil.InstalledUpdateAvailable(local, latest) ||
                                 (!string.IsNullOrEmpty(selVer) && VersionUtil.InstalledUpdateAvailable(local, selVer)));
                bool pinned;
                bool isPinned = JsonUtil.TryGetExactBool(prof, "pinned", out pinned) && pinned;
                bool isPreview = false;
                if (!string.IsNullOrEmpty(selVer))
                {
                    Dictionary<string, object> matchedRel = null;
                    if (cat != null)
                    {
                        for (int c = 0; c < cat.Count; c++)
                        {
                            if (JsonUtil.GetString(cat[c], "tag", "") == selVer)
                            {
                                matchedRel = cat[c];
                                break;
                            }
                        }
                    }
                    if (matchedRel != null)
                    {
                        isPreview = GitHubBackend.IsReleasePreview(matchedRel, selVer);
                    }
                    else
                    {
                        bool savedPre;
                        isPreview = (JsonUtil.TryGetExactBool(prof, "selected_prerelease", out savedPre) && savedPre) ||
                                    GitHubBackend.IsReleasePreview(null, selVer);
                    }
                }
                _grid.UpsertRow(id, values, !string.IsNullOrEmpty(local), isPinned, hasNewer, isPreview, true);
            }
            _grid.ApplyOrder();
            RefreshClearAllButton();
        }

        private void RefreshBackupCacheAsync()
        {
            int gen = ++_backupScanGen;
            List<KeyValuePair<string, KeyValuePair<string, string>>> snapshot = new List<KeyValuePair<string, KeyValuePair<string, string>>>();
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                Dictionary<string, object> prof = _app.CustomProfiles[i];
                string id = JsonUtil.GetString(prof, "id", "");
                string dir = JsonUtil.GetString(prof, "directory", "");
                string repo = JsonUtil.GetString(prof, "repository", "");
                snapshot.Add(new KeyValuePair<string, KeyValuePair<string, string>>(id, new KeyValuePair<string, string>(dir, repo)));
            }
            Thread t = new Thread(delegate()
            {
                Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
                bool any = false;
                HashSet<string> scannedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    string id = snapshot[i].Key;
                    string dir = snapshot[i].Value.Key;
                    string repo = snapshot[i].Value.Value;
                    string text = "清空安装备份";
                    if (!string.IsNullOrEmpty(dir))
                    {
                        try
                        {
                            bool legacy;
                            List<string> backups = RowBackups(dir, repo, null, out legacy);
                            if (backups.Count > 0)
                            {
                                string lbl = legacy ? "清理旧版共用备份" : "清空安装备份";
                                text = string.Format(CultureInfo.InvariantCulture, "{0} ({1})", lbl, backups.Count);
                                any = true;
                            }
                            else if (!any)
                            {
                                string full = Path.GetFullPath(dir);
                                if (scannedDirs.Add(full) && BackupManager.BackupDirectories(full, "portable", null, false).Count > 0)
                                {
                                    any = true;
                                }
                            }
                        }
                        catch { }
                    }
                    labels[id] = text;
                }
                _events.Enqueue(new PageEvent { Kind = "backups", Token = gen, BackupLabels = labels, AnyBackup = any });
            });
            t.IsBackground = true;
            t.Start();
        }

        private static string NonEmpty(string a, string fallback)
        {
            return string.IsNullOrEmpty(a) ? fallback : a;
        }

        private string PackageSize(Dictionary<string, object> profile)
        {
            string id = JsonUtil.GetString(profile, "id", "");
            List<Dictionary<string, object>> cat;
            if (!_rowCatalogs.TryGetValue(id, out cat) || cat == null) return "—";
            string selVer = JsonUtil.GetString(profile, "selected_version", "");
            string selAsset = JsonUtil.GetString(profile, "selected_asset", "");
            for (int i = 0; i < cat.Count; i++)
            {
                if (JsonUtil.GetString(cat[i], "tag", "") == selVer)
                {
                    List<object> assets = JsonUtil.GetList(cat[i], "assets");
                    if (assets != null)
                    {
                        for (int j = 0; j < assets.Count; j++)
                        {
                            Dictionary<string, object> a = assets[j] as Dictionary<string, object>;
                            if (a != null && JsonUtil.GetString(a, "name", "") == selAsset)
                            {
                                return DownloadEngine.SizeText(JsonUtil.GetLong(a, "size"));
                            }
                        }
                    }
                    break;
                }
            }
            return "—";
        }

        private KeyValuePair<List<string>, string> InlineChoices(string rowId, string colKey)
        {
            if ((colKey != "version" && colKey != "package") || RowPending(rowId))
            {
                return new KeyValuePair<List<string>, string>(null, "");
            }
            _grid.SelectRow(rowId);
            OnTableSelected(rowId);
            if (_profile == null || JsonUtil.GetString(_profile, "id", "") != rowId)
            {
                return new KeyValuePair<List<string>, string>(null, "");
            }
            if (colKey == "version")
            {
                return new KeyValuePair<List<string>, string>(_versionChoices, _selectedVersionTag);
            }
            List<string> assetNames = new List<string>();
            for (int i = 0; i < _assets.Count; i++) assetNames.Add(JsonUtil.GetString(_assets[i], "name", ""));
            return new KeyValuePair<List<string>, string>(assetNames, _assetCombo.SelectedItem as string ?? "");
        }

        private void InlineCommit(string rowId, string colKey, string value)
        {
            if (RowPending(rowId) || _profile == null || JsonUtil.GetString(_profile, "id", "") != rowId) return;
            if (_busy && !_cancelEvent.RequestCancel()) return;
            if (colKey == "version")
            {
                _selectedVersionTag = value;
                VersionChanged();
            }
            else
            {
                _suppressAssetChanged = true;
                _assetCombo.SelectedItem = value;
                _suppressAssetChanged = false;
                AssetChanged();
            }
        }

        private string AddressValue(string rowId, string colKey)
        {
            if ((colKey != "repository" && colKey != "directory") || _busy || RowPending(rowId) || _app.ManagerBusy) return null;
            _grid.SelectRow(rowId);
            OnTableSelected(rowId);
            if (_profile == null || JsonUtil.GetString(_profile, "id", "") != rowId) return null;
            return colKey == "repository" ? _repoEntry.Text : JsonUtil.GetString(_profile, "directory", "");
        }

        private bool AddressCommit(string rowId, string colKey, string value)
        {
            if ((colKey != "repository" && colKey != "directory") || _busy || RowPending(rowId) || _app.ManagerBusy ||
                _profile == null || JsonUtil.GetString(_profile, "id", "") != rowId)
            {
                return false;
            }
            if (colKey == "directory") return ChangeDirectory(value);

            Dictionary<string, object> previous = (Dictionary<string, object>)JsonUtil.DeepClone(_profile);
            List<Dictionary<string, object>> cached;
            _rowCatalogs.TryGetValue(rowId, out cached);
            _repoEntry.Text = value;
            if (Persist(false))
            {
                SetStatus("GitHub 地址已保存，请手动获取该软件的版本和附件。");
                return true;
            }
            _profile.Clear();
            foreach (KeyValuePair<string, object> kv in previous) _profile[kv.Key] = kv.Value;
            if (cached != null) _rowCatalogs[rowId] = cached;
            _loadingProfile = true;
            _repoEntry.Text = JsonUtil.GetString(previous, "repository", "");
            _loadingProfile = false;
            UpdateLabels(null);
            return false;
        }

        private void UpdateEntryStates()
        {
            UpdateOneEntryState(_repoEntry, _repositoryEditing);
            UpdateOneEntryState(_preserveEntry, _preserveEditing);
        }

        private void UpdateOneEntryState(TextBox tb, bool editing)
        {
            if (_profile == null || _busy || RowPending(JsonUtil.GetString(_profile, "id", "")) || _app.ManagerBusy)
            {
                tb.IsEnabled = false;
                return;
            }
            tb.IsEnabled = true;
            tb.IsReadOnly = !editing && !string.IsNullOrWhiteSpace(tb.Text);
        }

        private void FocusEntry(string key)
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing || _profile == null) return;
            TextBox tb = key == "repository" ? _repoEntry : _preserveEntry;
            if (string.IsNullOrWhiteSpace(tb.Text))
            {
                if (key == "repository") _repositoryEditing = true;
                else _preserveEditing = true;
                tb.IsReadOnly = false;
            }
        }

        private void EditEntry(string key)
        {
            if (_profile == null || _busy || RowPending(JsonUtil.GetString(_profile, "id", "")) || _app.ManagerBusy || _app.IsClosing) return;
            if (key == "repository") _repositoryEditing = true;
            else _preserveEditing = true;
            TextBox tb = key == "repository" ? _repoEntry : _preserveEntry;
            tb.IsReadOnly = false;
            tb.Focus();
            tb.SelectAll();
        }

        private void FinishEntryEdit(string key)
        {
            TextBox tb = key == "repository" ? _repoEntry : _preserveEntry;
            if (tb.IsEnabled && !tb.IsReadOnly)
            {
                if (Persist(true))
                {
                    if (key == "repository") _repositoryEditing = false;
                    else _preserveEditing = false;
                    UpdateEntryStates();
                }
                else
                {
                    if (key == "repository") _repositoryEditing = true;
                    else _preserveEditing = true;
                    tb.IsReadOnly = false;
                }
            }
            else
            {
                if (key == "repository") _repositoryEditing = false;
                else _preserveEditing = false;
                UpdateEntryStates();
            }
        }

        private bool ChangeDirectory(string value)
        {
            if (_profile == null || _busy || RowPending(JsonUtil.GetString(_profile, "id", "")) || _app.ManagerBusy) return false;
            string resolved;
            try
            {
                if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("安装目录不能为空。");
                resolved = Path.GetFullPath(value.Trim());
                if (File.Exists(resolved)) throw new ArgumentException("安装目录不能是文件，请选择文件夹。");
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message);
                return false;
            }
            Dictionary<string, object> previous = (Dictionary<string, object>)JsonUtil.DeepClone(_profile);
            _profile["directory"] = resolved;
            if (!Persist(false))
            {
                _profile.Clear();
                foreach (KeyValuePair<string, object> kv in previous) _profile[kv.Key] = kv.Value;
                UpdateLabels(_profile);
                return false;
            }
            ClearDownloadState();
            SetStatus("安装目录已保存，后续安装使用新目录；原目录文件未移动。");
            return true;
        }

        private void ChooseDirectory()
        {
            if (_profile == null || _busy || _app.ManagerBusy) return;
            string t = TargetDirectory();
            string initial = Directory.Exists(t) ? t : _root;
            string picked = FolderPicker.PickFolder(_app, "更改软件安装目录", initial);
            if (!string.IsNullOrEmpty(picked)) ChangeDirectory(picked);
        }

        private void OnTableSelected(string rowId)
        {
            if (string.IsNullOrEmpty(rowId)) return;
            int idx = -1;
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                if (JsonUtil.GetString(_app.CustomProfiles[i], "id", "") == rowId) { idx = i; break; }
            }
            if (idx < 0) return;
            if (ReferenceEquals(_profile, _app.CustomProfiles[idx])) return;
            if (_busy && (!_downloading || _cancelEvent.Phase == "committing"))
            {
                if (_profile != null) _grid.SelectRow(JsonUtil.GetString(_profile, "id", ""));
                return;
            }
            SelectIndex(idx);
        }

        private void RunRowAction(string rowId, string action)
        {
            if (_busy || (action != "open" && RowPending(rowId)) || _app.ManagerBusy || _app.IsClosing) return;
            _grid.SelectRow(rowId);
            OnTableSelected(rowId);
            if (_profile == null || JsonUtil.GetString(_profile, "id", "") != rowId) return;
            if (action == "check") Check(false);
            else if (action == "install") Install();
            else if (action == "open") OpenFolder();
            else if (action == "clear") ClearBackups(null);
        }

        private void OnContextMenu(string rowId, MouseButtonEventArgs e)
        {
            if (_busy || _app.ManagerBusy) return;
            ContextMenu menu = new ContextMenu();
            if (!string.IsNullOrEmpty(rowId))
            {
                _grid.SelectRow(rowId);
                OnTableSelected(rowId);
                _grid.AddPinMenuItem(menu, rowId);

                MenuItem checkItem = new MenuItem { Header = "检查更新 / 获取版本" };
                checkItem.Click += delegate { Check(false); };
                menu.Items.Add(checkItem);

                MenuItem installItem = new MenuItem
                {
                    Header = "安装所选版本",
                    IsEnabled = _release != null && _assetCombo.SelectedItem != null && !string.IsNullOrEmpty(_assetCombo.SelectedItem.ToString())
                };
                installItem.Click += delegate { Install(); };
                menu.Items.Add(installItem);

                MenuItem latestItem = new MenuItem
                {
                    Header = "选择最新版本",
                    IsEnabled = _catalog.Count > 0
                };
                latestItem.Click += delegate { ChooseLatest(); };
                menu.Items.Add(latestItem);

                menu.Items.Add(new Separator());

                MenuItem chgDirItem = new MenuItem { Header = "更改安装目录" };
                chgDirItem.Click += delegate { ChooseDirectory(); };
                menu.Items.Add(chgDirItem);

                MenuItem openDirItem = new MenuItem { Header = "打开安装目录" };
                openDirItem.Click += delegate { OpenFolder(); };
                menu.Items.Add(openDirItem);

                object dangerMenuStyle = Application.Current != null ? Application.Current.TryFindResource("MenuItemDanger") : null;
                string curDir = _profile != null ? JsonUtil.GetString(_profile, "directory", "") : "";
                string curRepo = _repoEntry.Text.Trim();
                MenuItem clearBakItem = new MenuItem { Header = BackupManager.BackupButtonText(curDir, "portable", curRepo) };
                if (dangerMenuStyle is Style) clearBakItem.Style = (Style)dangerMenuStyle;
                clearBakItem.Click += delegate { ClearBackups(false); };
                menu.Items.Add(clearBakItem);

                MenuItem clearLegItem = new MenuItem { Header = "清理旧版共用备份…" };
                if (dangerMenuStyle is Style) clearLegItem.Style = (Style)dangerMenuStyle;
                clearLegItem.Click += delegate { ClearBackups(true); };
                menu.Items.Add(clearLegItem);

                MenuItem copyDirItem = new MenuItem { Header = "复制安装目录" };
                copyDirItem.Click += delegate { Clipboard.SetText(TargetDirectory()); };
                menu.Items.Add(copyDirItem);

                MenuItem copyRepoItem = new MenuItem { Header = "复制 GitHub 地址" };
                copyRepoItem.Click += delegate { Clipboard.SetText(_repoEntry.Text ?? ""); };
                menu.Items.Add(copyRepoItem);

                MenuItem relPageItem = new MenuItem { Header = "查看发布页面", IsEnabled = !string.IsNullOrWhiteSpace(_repoEntry.Text) };
                relPageItem.Click += delegate { OpenReleases(); };
                menu.Items.Add(relPageItem);

                menu.Items.Add(new Separator());

                MenuItem remItem = new MenuItem { Header = "移除记录" };
                if (dangerMenuStyle is Style) remItem.Style = (Style)dangerMenuStyle;
                remItem.Click += delegate { Remove(); };
                menu.Items.Add(remItem);

                menu.Items.Add(new Separator());
            }
            _resizer.AddContextMenuItems(menu);
            menu.PlacementTarget = _grid;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ChooseLatest()
        {
            if (_catalog.Count > 0)
            {
                _selectedVersionTag = JsonUtil.GetString(GitHubBackend.SelectPreferredRelease(_catalog, "便携安装", _profile), "tag", "");
                VersionChanged();
            }
        }

        private void OpenReleases()
        {
            try
            {
                string url = RepositoryUtil.Normalize(_repoEntry.Text) + "/releases";
                AppTheme.SafeShellOpen(url);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message);
            }
        }

        private void RefreshNames()
        {
            UpdateLabels(null);
            if (_app.CustomProfiles.Count > 0)
            {
                SelectIndex(0);
            }
            else
            {
                _profile = null;
                _loadingProfile = true;
                _repoEntry.Text = "";
                _preserveEntry.Text = "";
                _loadingProfile = false;
                InvalidateSelection();
                SetWidgetStates(false);
            }
        }

        private void SelectIndex(int index)
        {
            if (_busy && !_cancelEvent.RequestCancel())
            {
                if (_profile != null) _grid.SelectRow(JsonUtil.GetString(_profile, "id", ""));
                return;
            }
            if (_profile != null && !Persist(true))
            {
                if (_app.CustomProfiles.Contains(_profile))
                {
                    _grid.SelectRow(JsonUtil.GetString(_profile, "id", ""));
                }
                return;
            }
            _profile = (index >= 0 && index < _app.CustomProfiles.Count) ? _app.CustomProfiles[index] : null;
            _repositoryEditing = false;
            _preserveEditing = false;

            if (_profile != null)
            {
                _loadingProfile = true;
                try
                {
                    _repoEntry.Text = JsonUtil.GetString(_profile, "repository", "");
                    _preserveEntry.Text = JsonUtil.GetString(_profile, "preserve", "");
                }
                finally { _loadingProfile = false; }
                _grid.SelectRow(JsonUtil.GetString(_profile, "id", ""));
            }

            InvalidateSelection();
            if (_profile != null)
            {
                string id = JsonUtil.GetString(_profile, "id", "");
                List<Dictionary<string, object>> cat;
                if (!_rowCatalogs.TryGetValue(id, out cat) || cat == null || cat.Count == 0)
                {
                    cat = _cache.Get(JsonUtil.GetString(_profile, "repository", ""), _app.IncludePrerelease, null);
                }
                _catalog = cat ?? new List<Dictionary<string, object>>();
                if (_catalog.Count > 0)
                {
                    _versionChoices = new List<string>(_catalog.Count);
                    for (int i = 0; i < _catalog.Count; i++) _versionChoices.Add(JsonUtil.GetString(_catalog[i], "tag", ""));
                    string selVer = JsonUtil.GetString(_profile, "selected_version", "");
                    Dictionary<string, object> selected = null;
                    for (int i = 0; i < _catalog.Count; i++)
                    {
                        if (JsonUtil.GetString(_catalog[i], "tag", "") == selVer) { selected = _catalog[i]; break; }
                    }
                    DisplayRelease(selected ?? GitHubBackend.SelectPreferredRelease(_catalog, "便携安装", _profile));
                    SetStatus("");
                }
            }
            SetWidgetStates(false);
        }

        private void ChoosePortable(string directory)
        {
            string resolved = Path.GetFullPath(directory);
            List<string> excluded = new List<string>();
            for (int i = 0; i < _app.CustomProfiles.Count; i++) excluded.Add(JsonUtil.GetString(_app.CustomProfiles[i], "repository", ""));
            Dictionary<string, string> meta = PortableBackend.ReadInstalledMetadata(resolved, excluded);
            string repo = meta != null ? meta["repository"] : "";
            string version = meta != null ? meta["version"] : "";
            string asset = meta != null ? meta["asset"] : "";

            Dictionary<string, object> prof = new Dictionary<string, object>(StringComparer.Ordinal);
            prof["name"] = Path.GetFileName(resolved);
            prof["mode"] = "便携安装";
            prof["repository"] = repo;
            prof["directory"] = resolved;
            prof["preserve"] = "";
            prof["preferred_asset"] = "";
            if (!string.IsNullOrEmpty(version)) prof["local_version"] = version;
            if (!string.IsNullOrEmpty(asset)) GitHubBackend.RememberAsset(prof, asset, version);
            AddProfile(prof);

            if (meta != null && (!string.IsNullOrEmpty(repo) || !string.IsNullOrEmpty(version)))
            {
                List<string> details = new List<string>();
                if (!string.IsNullOrEmpty(repo)) details.Add("GitHub: " + repo);
                if (!string.IsNullOrEmpty(version)) details.Add("本地版本: " + version);
                SetStatus(string.Format(CultureInfo.InvariantCulture, "已从 {0} 自动录入（{1}）。", PortableBackend.MetadataFilename, string.Join("，", details)));
            }
        }

        private bool ContainsRepository(string address)
        {
            string source = RepositoryUtil.Normalize(address).ToLowerInvariant();
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                try
                {
                    if (RepositoryUtil.Normalize(JsonUtil.GetString(_app.CustomProfiles[i], "repository", "")).ToLowerInvariant() == source)
                    {
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private void OpenSoftwareLibrary()
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing) return;
            if (_libraryWindow != null && _libraryWindow.IsVisible)
            {
                _libraryWindow.Activate();
                return;
            }
            _libraryWindow = new SoftwareLibraryWindow(
                _app,
                AddLibraryEntry,
                ContainsRepository,
                delegate { return !_busy && !_app.ManagerBusy && !_app.IsClosing; },
                delegate { return _app.BuildNetworkRoute(); },
                true);
            _libraryWindow.Closed += delegate { _libraryWindow = null; };
            _libraryWindow.ShowDialog();
        }

        private bool AddLibraryEntry(CatalogEntry entry, Window libWin)
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing) return false;
            if (ContainsRepository(entry.Repository) || !Persist(true)) return false;
            string directory = FolderPicker.PickFolder(libWin, "选择该软件的安装目录", _root);
            if (string.IsNullOrEmpty(directory)) return false;

            Dictionary<string, object> previous = _profile;
            Dictionary<string, object> profile = new Dictionary<string, object>(StringComparer.Ordinal);
            profile["name"] = entry.Name;
            profile["mode"] = "便携安装";
            profile["repository"] = RepositoryUtil.Normalize(entry.Repository);
            profile["directory"] = Path.GetFullPath(directory);
            profile["preserve"] = "";
            profile["preferred_asset"] = "";

            _app.CustomProfiles.Add(profile);
            AppConfig.EnsureIds(_app.CustomProfiles);
            _profile = null;
            UpdateLabels(null);
            SelectIndex(_app.CustomProfiles.Count - 1);
            if (Persist(true)) return true;

            _app.CustomProfiles.Remove(profile);
            string pid = JsonUtil.GetString(profile, "id", "");
            _rowCatalogs.Remove(pid);
            _localVersions.Remove(pid);
            _profile = null;
            UpdateLabels(null);
            int prevIdx = previous != null ? _app.CustomProfiles.IndexOf(previous) : -1;
            if (prevIdx >= 0) SelectIndex(prevIdx);
            else RefreshNames();
            SetSaveStatus("自动保存失败：软件库添加未保存，请重试。");
            return false;
        }

        private void AddProfile(Dictionary<string, object> profile)
        {
            _app.CustomProfiles.Add(profile);
            AppConfig.EnsureIds(_app.CustomProfiles);
            _profile = null;
            UpdateLabels(null);
            SelectIndex(_app.CustomProfiles.Count - 1);
            Persist(false);
        }

        private void Add()
        {
            if (!Persist(false)) return;
            string directory = FolderPicker.PickFolder(_app, "选择解压安装根目录", _root);
            if (!string.IsNullOrEmpty(directory)) ChoosePortable(directory);
        }

        private void Remove()
        {
            if (_profile == null || RowPending(JsonUtil.GetString(_profile, "id", ""))) return;
            if (!PromptHelper.Confirm(_app, "移除记录", "仅移除软件配置，保留已安装文件。", false)) return;
            _app.CustomProfiles.Remove(_profile);
            _profile = null;
            RefreshNames();
            Persist(false);
        }

        private void ScheduleSave()
        {
            if (_loadingProfile || _profile == null) return;
            _saveTimer.Stop();
            SetSaveStatus("正在等待自动保存…");
            _saveTimer.Start();
        }

        public bool Persist(bool quiet)
        {
            _saveTimer.Stop();
            if (_profile != null)
            {
                string repo = _repoEntry.Text.Trim();
                if (!string.IsNullOrEmpty(repo))
                {
                    string key;
                    try
                    {
                        key = RepositoryUtil.Normalize(repo).ToLowerInvariant();
                    }
                    catch (Exception ex)
                    {
                        SetStatus(ex.Message);
                        SetSaveStatus("未保存：请填写有效的 GitHub 地址");
                        return false;
                    }
                    for (int i = 0; i < _app.CustomProfiles.Count; i++)
                    {
                        Dictionary<string, object> other = _app.CustomProfiles[i];
                        if (ReferenceEquals(other, _profile)) continue;
                        try
                        {
                            if (RepositoryUtil.Normalize(JsonUtil.GetString(other, "repository", "")).ToLowerInvariant() == key)
                            {
                                SetStatus("该 GitHub 软件源已存在，请使用对应的软件记录；安装根目录可以重复。");
                                SetSaveStatus("未保存：GitHub 软件源重复");
                                return false;
                            }
                        }
                        catch { }
                    }
                }
                _profile.Remove("pattern");
                if (JsonUtil.GetString(_profile, "repository", "") != repo)
                {
                    _rowCatalogs.Remove(JsonUtil.GetString(_profile, "id", ""));
                    _profile.Remove("latest_version");
                    _profile.Remove("selected_version");
                    _profile.Remove("selected_asset");
                    _profile["preferred_asset"] = "";
                    _profile.Remove("preferred_asset_tag");
                    _profile.Remove("release_catalog");
                }
                _profile["repository"] = repo;
                _profile["preserve"] = _preserveEntry.Text.Trim();
            }
            try
            {
                if (!ProfilesEqual(_app.CustomProfiles, _savedProfilesSnapshot) || _cache.IsDirty)
                {
                    _cache.Flush();
                    _app.Save();
                    _savedProfilesSnapshot = CloneProfiles(_app.CustomProfiles);
                }
                UpdateLabels(_profile);
                SetSaveStatus("配置已自动保存");
                return true;
            }
            catch (Exception ex)
            {
                SetSaveStatus("自动保存失败：" + ex.Message);
                if (!quiet) PromptHelper.Error(_app, "保存失败", ex.Message);
                return false;
            }
        }

        private void OpenFolder()
        {
            string t = TargetDirectory();
            if (Directory.Exists(t))
            {
                AppTheme.SafeShellOpen(t);
            }
            else
            {
                SetStatus("目录尚未创建，请先安装或选择已有目录。");
            }
        }

        private static List<string> RowBackups(string directory, string repository, bool? legacyOnly, out bool legacy)
        {
            if (legacyOnly != true)
            {
                List<string> backups = BackupManager.BackupDirectories(directory, "portable", repository, false);
                if (backups.Count > 0 || legacyOnly == false)
                {
                    legacy = false;
                    return backups;
                }
            }
            legacy = true;
            return BackupManager.BackupDirectories(directory, "portable", null, true);
        }

        private void ClearBackups(bool? legacyOnly)
        {
            if (_profile == null || _busy || _app.ManagerBusy || _app.IsClosing) return;
            if (PendingDownloads)
            {
                SetStatus("请等待下载队列完成或取消任务后，再清理安装备份。");
                return;
            }
            string repo = _repoEntry.Text.Trim();
            string dir = JsonUtil.GetString(_profile, "directory", "");
            if (string.IsNullOrEmpty(dir))
            {
                SetStatus("没有可清理的安装备份。");
                return;
            }
            string target = TargetDirectory();
            List<string> backups;
            bool legacy;
            try
            {
                backups = RowBackups(target, repo, legacyOnly, out legacy);
            }
            catch (Exception ex)
            {
                SetStatus("读取安装备份失败：" + ex.Message);
                return;
            }
            if (backups.Count == 0)
            {
                SetStatus(legacyOnly == true ? "没有可清理的旧版共用备份。" : "该软件没有可清理的安装备份。");
                return;
            }
            string scope = legacy
                ? "旧版备份无法可靠区分所属软件，本次将清理此目录中所有旧版共用备份。"
                : string.Format(CultureInfo.InvariantCulture, "仅清理软件 {0} 的安装备份。", repo);
            string title = legacy ? "清理旧版共用备份" : "清空安装备份";
            if (PromptHelper.Confirm(_app, title,
                string.Format(CultureInfo.InvariantCulture, "删除以下安装目录中的 {0} 个安装备份？\n{1}\n\n{2}\n清空后无法使用它们恢复旧文件。", backups.Count, target, scope),
                true))
            {
                HashSet<string> confirmed = new HashSet<string>(backups, StringComparer.OrdinalIgnoreCase);
                StartSingleTask(delegate(Action<string, object> emit, DownloadControl ctrl)
                {
                    BackupManager.ClearBackups(target, "portable", delegate(double? p, string text)
                    {
                        emit("progress", new KeyValuePair<double?, string>(p, text));
                    }, ctrl, repo, legacy, confirmed);
                });
            }
        }

        private Dictionary<string, HashSet<string>> CollectAllBackups()
        {
            Dictionary<string, HashSet<string>> planned = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                string dir = JsonUtil.GetString(_app.CustomProfiles[i], "directory", "");
                if (string.IsNullOrEmpty(dir)) continue;
                string full = Path.GetFullPath(dir);
                if (planned.ContainsKey(full)) continue;
                List<string> backups = BackupManager.BackupDirectories(full, "portable", null, false);
                if (backups.Count > 0) planned[full] = new HashSet<string>(backups, StringComparer.OrdinalIgnoreCase);
            }
            return planned;
        }

        public void RefreshClearAllButton()
        {
            _clearAllBtn.IsEnabled = !_busy && !PendingDownloads && _anyBackupAvailable;
        }

        private void ClearAllBackups()
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing) return;
            if (PendingDownloads)
            {
                SetStatus("请等待下载队列完成或取消任务后，再清理安装备份。");
                return;
            }
            Dictionary<string, HashSet<string>> planned;
            try { planned = CollectAllBackups(); }
            catch (Exception ex)
            {
                SetStatus("读取安装备份失败：" + ex.Message);
                return;
            }
            if (planned.Count == 0)
            {
                _clearAllBtn.IsEnabled = false;
                SetStatus("没有可清理的安装备份。");
                return;
            }
            int count = 0;
            List<string> dirsText = new List<string>();
            foreach (KeyValuePair<string, HashSet<string>> kv in planned)
            {
                count += kv.Value.Count;
                if (dirsText.Count < 8) dirsText.Add(string.Format(CultureInfo.InvariantCulture, "{0}（{1} 个）", kv.Key, kv.Value.Count));
            }
            string preview = string.Join("\n", dirsText);
            if (planned.Count > 8) preview += string.Format(CultureInfo.InvariantCulture, "\n另有 {0} 个目录。", planned.Count - 8);

            if (!PromptHelper.Confirm(_app, "清理所有备份",
                string.Format(CultureInfo.InvariantCulture, "清理 {0} 个安装目录中的 {1} 个备份？\n\n{2}\n\n包含旧版共用备份。清理后无法使用这些备份恢复旧文件。", planned.Count, count, preview),
                true))
            {
                return;
            }
            StartSingleTask(delegate(Action<string, object> emit, DownloadControl ctrl)
            {
                ctrl.BeginCommit();
                int deleted = 0;
                List<string> errors = new List<string>();
                int idx = 0;
                foreach (KeyValuePair<string, HashSet<string>> kv in planned)
                {
                    emit("progress", new KeyValuePair<double?, string>(100.0 * idx / planned.Count, "正在清理安装备份：" + kv.Key));
                    try
                    {
                        deleted += BackupManager.ClearBackups(kv.Key, "portable", null, null, null, false, kv.Value);
                    }
                    catch (BackupCleanupError bce)
                    {
                        deleted += bce.Deleted;
                        errors.Add(kv.Key + "：" + bce.Message);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(kv.Key + "：" + ex.Message);
                    }
                    idx++;
                }
                if (errors.Count > 0) throw new BackupCleanupError(deleted, errors);
                emit("progress", new KeyValuePair<double?, string>(100.0, string.Format(CultureInfo.InvariantCulture, "已清理 {0} 个安装备份。", deleted)));
            });
        }

        private void InvalidateSelection()
        {
            ClearDownloadState();
            _release = null;
            _assets = new List<Dictionary<string, object>>();
            _catalog = new List<Dictionary<string, object>>();
            _versionChoices = new List<string>();
            _selectedVersionTag = "";
            _suppressAssetChanged = true;
            _assetCombo.Items.Clear();
            _assetCombo.SelectedIndex = -1;
            _suppressAssetChanged = false;
            SetStatus("");
        }

        private bool ClearDownloadState()
        {
            if (PendingDownloads) return true;
            if (_busy && !_cancelEvent.RequestCancel()) return false;
            _generation++;
            _cancelEvent.SetCancelled();
            _cancelEvent.Resume();
            _downloading = false;
            _progressBar.IsIndeterminate = false;
            _progressBar.Value = 0;
            _pauseBtn.Visibility = Visibility.Collapsed;
            _pauseBtn.Content = "⏸";
            return true;
        }

        private void OnAssetComboChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressAssetChanged) return;
            AssetChanged();
        }

        private void AssetChanged()
        {
            if (_profile != null && RowPending(JsonUtil.GetString(_profile, "id", "")))
            {
                _suppressAssetChanged = true;
                _assetCombo.SelectedItem = JsonUtil.GetString(_profile, "selected_asset", "");
                _suppressAssetChanged = false;
                return;
            }
            if (!ClearDownloadState())
            {
                _suppressAssetChanged = true;
                _assetCombo.SelectedItem = _profile != null ? JsonUtil.GetString(_profile, "selected_asset", "") : "";
                _suppressAssetChanged = false;
                return;
            }
            int idx = _assetCombo.SelectedIndex;
            if (_profile != null && idx >= 0 && idx < _assets.Count)
            {
                GitHubBackend.RememberAsset(_profile, JsonUtil.GetString(_assets[idx], "name", ""), _selectedVersionTag);
                Persist(true);
            }
            SetStatus("已切换附件，可安装所选包。");
        }

        private void VersionChanged()
        {
            if (_profile != null && RowPending(JsonUtil.GetString(_profile, "id", "")))
            {
                _selectedVersionTag = JsonUtil.GetString(_profile, "selected_version", "");
                return;
            }
            if (!ClearDownloadState()) return;
            Dictionary<string, object> rel = null;
            for (int i = 0; i < _catalog.Count; i++)
            {
                if (JsonUtil.GetString(_catalog[i], "tag", "") == _selectedVersionTag) { rel = _catalog[i]; break; }
            }
            if (rel != null)
            {
                DisplayRelease(rel);
                Persist(true);
            }
        }

        private void DisplayRelease(Dictionary<string, object> release)
        {
            _release = release;
            string tag = JsonUtil.GetString(release, "tag", "");
            _selectedVersionTag = tag;
            _assets = GitHubBackend.Candidates(release, "便携安装");
            _suppressAssetChanged = true;
            _assetCombo.Items.Clear();
            for (int i = 0; i < _assets.Count; i++) _assetCombo.Items.Add(JsonUtil.GetString(_assets[i], "name", ""));
            Dictionary<string, object> selected = GitHubBackend.SelectAsset(_profile, release, _assets, "便携安装");
            _assetCombo.SelectedIndex = selected != null ? _assets.IndexOf(selected) : -1;
            _suppressAssetChanged = false;

            if (_profile != null)
            {
                _profile["selected_version"] = tag;
                _profile["selected_prerelease"] = GitHubBackend.IsReleasePreview(release, tag);
                _profile["selected_asset"] = selected != null ? JsonUtil.GetString(selected, "name", "") : "";
                UpdateLabels(_profile);
            }
            SetStatus(_assets.Count > 0
                ? ("已选择版本 " + tag + "，请选择对应附件安装。")
                : "此版本没有支持的 ZIP / EXE 附件。");
        }

        public void TogglePause()
        {
            if (!CanPause) return;
            if (_cancelEvent.IsPaused)
            {
                _cancelEvent.Resume();
                _pauseBtn.Content = "⏸";
                SetStatus("正在继续下载…");
            }
            else
            {
                _cancelEvent.Pause();
                _progressBar.IsIndeterminate = false;
                _pauseBtn.Content = "▶";
                SetStatus("已暂停下载，点击 ▶ 继续。");
            }
            _app.RefreshLogTaskControls();
        }

        public void RequestStop()
        {
            _tasks.CancelPage(PageKey);
            if (_busy)
            {
                bool cancelled = _cancelEvent.RequestCancel();
                SetStatus(cancelled ? "正在取消任务，保留下载缓存…" : "正在写入安装文件，完成后即可退出。");
            }
            _app.RefreshLogTaskControls();
        }

        private void SetWidgetStates(bool downloading)
        {
            _grid.RefreshAllActions();
            if (_busy) _grid.CloseEditor();

            bool globalOk = !_busy;
            _addBtn.IsEnabled = globalOk;
            _checkAllBtn.IsEnabled = globalOk;
            _removeBtn.IsEnabled = globalOk;
            _libraryBtn.IsEnabled = globalOk;

            bool locked = _profile != null && RowPending(JsonUtil.GetString(_profile, "id", ""));
            _assetCombo.IsEnabled = (!_busy || downloading) && !locked;
            _checkBtn.IsEnabled = !_busy && !locked;

            RefreshClearAllButton();
            UpdateEntryStates();
        }

        private void StartSingleTask(Action<Action<string, object>, DownloadControl> task)
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing)
            {
                SetStatus("请等待当前操作完成。");
                return;
            }
            _busy = true;
            if (_ownsCancelEvent && _cancelEvent != null) { try { _cancelEvent.Dispose(); } catch { } }
            _cancelEvent = new DownloadControl();
            _ownsCancelEvent = true;
            _downloading = false;
            _cancelBtn.Visibility = Visibility.Visible;
            int token = _generation;
            DownloadControl control = _cancelEvent;
            SetWidgetStates(false);

            Thread t = new Thread(delegate()
            {
                Action<string, object> emit = delegate(string kind, object val)
                {
                    if (kind == "progress" && val is KeyValuePair<double?, string>)
                    {
                        KeyValuePair<double?, string> kv = (KeyValuePair<double?, string>)val;
                        _events.Enqueue(new PageEvent { Kind = "progress", Token = token, Progress = kv.Key, Text = kv.Value });
                    }
                    else
                    {
                        _events.Enqueue(new PageEvent { Kind = kind, Token = token, Text = val != null ? val.ToString() : "" });
                    }
                };
                try
                {
                    task(emit, control);
                }
                catch (DownloadCancelled dc)
                {
                    emit("cancelled", dc.Message);
                }
                catch (Exception ex)
                {
                    emit("error", ex.Message);
                }
                finally
                {
                    control.Finish();
                    emit("done", null);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Check(bool allRows)
        {
            if (_busy || _app.ManagerBusy || _app.IsClosing)
            {
                SetStatus("请等待当前操作完成。");
                return;
            }
            if (_app.CustomProfiles.Count == 0 || (!allRows && _profile == null))
            {
                SetStatus("请先添加软件。");
                return;
            }
            if (!Persist(false)) return;

            NetworkRoute route = _app.BuildNetworkRoute();
            bool prerelease = _app.IncludePrerelease;
            List<Dictionary<string, object>> rows = allRows
                ? new List<Dictionary<string, object>>(_app.CustomProfiles)
                : new List<Dictionary<string, object>> { _profile };

            int pending = 0, success = 0, failed = 0, skipped = 0, cancelled = 0;

            for (int i = 0; i < rows.Count; i++)
            {
                Dictionary<string, object> prof = rows[i];
                string repo = JsonUtil.GetString(prof, "repository", "");
                try { RepositoryUtil.Normalize(repo); }
                catch
                {
                    skipped++;
                    SetStatus("请先填写有效的 GitHub 地址。");
                    continue;
                }
                string id = JsonUtil.GetString(prof, "id", "");
                if (RowPending(id))
                {
                    skipped++;
                    continue;
                }
                bool forceRefresh = !allRows;
                if (_tasks.Submit(PageKey, id, "check",
                    delegate(Action<string, object> emit, DownloadControl ctrl)
                    {
                        NetworkRoute logged = GitHubMirrorUtil.LoggedRoute(route, delegate(double? p, string txt) { emit("log", txt); });
                        List<Dictionary<string, object>> cat = GitHubBackend.ReleaseCatalog(repo, logged, prerelease, GitHubBackend.CatalogCacheTtlSeconds, forceRefresh);
                        if (ctrl.IsCancelled) throw new DownloadCancelled("版本检查已取消。");
                        emit("catalog", new KeyValuePair<bool, List<Dictionary<string, object>>>(prerelease, cat));
                    },
                    delegate(SoftwareJob job, string ev, object val)
                    {
                        HandleTaskEvent(job, ev, val, repo);
                        if (ev == "catalog") success++;
                        else if (ev == "error") failed++;
                        else if (ev == "cancelled") cancelled++;
                        else if (ev == "done")
                        {
                            pending--;
                            if (allRows && pending == 0)
                            {
                                string text = string.Format(CultureInfo.InvariantCulture, "全部检查完成：成功 {0}，失败 {1}，跳过 {2}。", success, failed, skipped);
                                if (cancelled > 0) text += string.Format(CultureInfo.InvariantCulture, "已取消 {0} 项。", cancelled);
                                SetStatus(text);
                                Write(text);
                            }
                        }
                    }))
                {
                    pending++;
                }
                else
                {
                    skipped++;
                }
            }
        }

        private void ApplyCatalog(Dictionary<string, object> prof, List<Dictionary<string, object>> catalog, bool prerelease)
        {
            string id = JsonUtil.GetString(prof, "id", "");
            string repo = JsonUtil.GetString(prof, "repository", "");
            _rowCatalogs[id] = catalog;
            _cache.Put(repo, catalog, prerelease, null);
            _localVersions.Remove(id);
            Dictionary<string, object> selected = GitHubBackend.SelectPreferredRelease(catalog, "便携安装", prof) ?? catalog[0];
            prof["latest_version"] = JsonUtil.GetString(selected, "tag", "");

            if (ReferenceEquals(prof, _profile))
            {
                _catalog = catalog;
                _versionChoices = new List<string>(catalog.Count);
                for (int i = 0; i < catalog.Count; i++) _versionChoices.Add(JsonUtil.GetString(catalog[i], "tag", ""));
                DisplayRelease(selected);
            }
            else
            {
                List<Dictionary<string, object>> assets = GitHubBackend.Candidates(selected, "便携安装");
                Dictionary<string, object> asset = GitHubBackend.SelectAsset(prof, selected, assets, "便携安装");
                string selectedTag = JsonUtil.GetString(selected, "tag", "");
                prof["selected_version"] = selectedTag;
                prof["selected_prerelease"] = GitHubBackend.IsReleasePreview(selected, selectedTag);
                prof["selected_asset"] = asset != null ? JsonUtil.GetString(asset, "name", "") : "";
                UpdateLabels(prof);
            }
            ScheduleSave();
        }

        private void Install()
        {
            if (_busy)
            {
                SetStatus("请等待当前下载或安装操作结束。");
                return;
            }
            if (_release == null || _assetCombo.SelectedIndex < 0 || _assetCombo.SelectedIndex >= _assets.Count)
            {
                SetStatus("请先获取附件并选择安装包。");
                return;
            }
            if (_profile == null || string.IsNullOrWhiteSpace(JsonUtil.GetString(_profile, "directory", "")))
            {
                SetStatus("请选择独立的软件安装目录。");
                return;
            }
            Dictionary<string, object> asset = _assets[_assetCombo.SelectedIndex];
            string target = TargetDirectory();
            string confirmMsg = string.Format(CultureInfo.InvariantCulture,
                "{0} · {1}\n附件：{2}\n大小：{3}\n目录：{4}\n\n仅覆盖安装包内同名文件，包外文件不删除。安装前会关闭本次更新文件对应的程序；额外保留路径不会覆盖。与同目录其他软件已登记的文件冲突时会停止安装。",
                JsonUtil.GetString(_profile, "name", ""), JsonUtil.GetString(_release, "tag", ""),
                JsonUtil.GetString(asset, "name", ""), DownloadEngine.SizeText(JsonUtil.GetLong(asset, "size")), target);
            if (!PromptHelper.Confirm(_app, "确认安装", confirmMsg, false)) return;
            if (!Persist(false)) return;

            string id = JsonUtil.GetString(_profile, "id", "");
            if (RowPending(id) || _app.ManagerBusy || _app.IsClosing)
            {
                SetStatus("该软件已有检查或下载任务。");
                return;
            }

            Dictionary<string, object> relSnap = (Dictionary<string, object>)JsonUtil.DeepClone(_release);
            Dictionary<string, object> assetSnap = (Dictionary<string, object>)JsonUtil.DeepClone(asset);
            string preserve = _preserveEntry.Text;
            NetworkRoute route = _app.BuildNetworkRoute();
            int workers = _app.DownloadWorkers;
            string repo = JsonUtil.GetString(_profile, "repository", "");

            _tasks.Submit(PageKey, id, "download",
                delegate(Action<string, object> emit, DownloadControl ctrl)
                {
                    NetworkRoute logged = GitHubMirrorUtil.LoggedRoute(route, delegate(double? p, string txt) { emit("log", txt); });
                    PortableBackend.Install(relSnap, assetSnap, target, preserve, logged,
                        delegate(double? p, string txt) { emit("progress", new KeyValuePair<double?, string>(p, txt)); },
                        ctrl, workers);
                    emit("installed", null);
                },
                delegate(SoftwareJob job, string ev, object val)
                {
                    HandleTaskEvent(job, ev, val, repo);
                });
        }

        private void HandleTaskEvent(SoftwareJob job, string ev, object val, string repository)
        {
            string identity = job.RowId;
            Dictionary<string, object> prof = null;
            Dictionary<string, object> found = FindProfileById(identity);
            if (found != null && JsonUtil.GetString(found, "repository", "") == repository) prof = found;

            _app.UpdateSoftwareDownload(job, ev, val, prof == null ? identity : ProfileLabel(prof));

            if (ev == "done")
            {
                _grid.RefreshRowActionsById(identity);
                SetWidgetStates(false);
                if (!_tasks.HasPage(PageKey, null))
                {
                    _cancelBtn.Visibility = Visibility.Collapsed;
                }
                if (job.Kind == "download" && job.Started)
                {
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _downloading = false;
                    _progressBar.IsIndeterminate = false;
                    _cancelEvent = new DownloadControl();
                    _ownsCancelEvent = true;
                }
                return;
            }
            if (prof == null) return;
            string label = ProfileLabel(prof);

            if (ev == "queued" || ev == "started")
            {
                _grid.RefreshRowActionsById(identity);
                SetWidgetStates(false);
                _cancelBtn.Visibility = Visibility.Visible;
                SetStatus(label + "：" + (job.Kind == "check" ? "检查中" : (job.Started ? "下载中" : "排队中")));
                if (ev == "started" && job.Kind == "download")
                {
                    if (_ownsCancelEvent && _cancelEvent != null) { try { _cancelEvent.Dispose(); } catch { } }
                    _cancelEvent = job.Control;
                    _ownsCancelEvent = false;
                    _downloading = true;
                    _progressBar.IsIndeterminate = false;
                    _progressBar.Value = 0;
                    _pauseBtn.Content = "⏸";
                    _pauseBtn.Visibility = Visibility.Visible;
                }
            }
            else if (ev == "catalog")
            {
                if (val is KeyValuePair<bool, List<Dictionary<string, object>>>)
                {
                    KeyValuePair<bool, List<Dictionary<string, object>>> pair = (KeyValuePair<bool, List<Dictionary<string, object>>>)val;
                    if (pair.Value != null)
                    {
                        ApplyCatalog(prof, pair.Value, pair.Key);
                        SetStatus(label + "：检查完成。");
                        Write(label + "：检查完成。");
                    }
                }
                else
                {
                    List<Dictionary<string, object>> cat = val as List<Dictionary<string, object>>;
                    if (cat != null)
                    {
                        ApplyCatalog(prof, cat, _app.IncludePrerelease);
                        SetStatus(label + "：检查完成。");
                        Write(label + "：检查完成。");
                    }
                }
            }
            else if (ev == "progress")
            {
                KeyValuePair<double?, string> p = (KeyValuePair<double?, string>)val;
                if (!job.Control.IsPaused)
                {
                    string pText = p.Value ?? "";
                    SetStatus(label + "：" + pText);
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
                                    (pText.StartsWith("正在下载", StringComparison.Ordinal) || pText.StartsWith("下载：", StringComparison.Ordinal));
                    if (throttle)
                    {
                        double now = _mono.Elapsed.TotalSeconds;
                        if (now - _lastDownloadLogSec < 1.5) return;
                        _lastDownloadLogSec = now;
                    }
                    Write(label + "：" + pText);
                }
            }
            else if (ev == "installed")
            {
                _localVersions.Remove(identity);
                UpdateLabels(prof);
                RefreshBackupCacheAsync();
                Persist(true);
                SetStatus(label + "：安装完成。");
            }
            else if (ev == "log")
            {
                Write(label + "：" + (val != null ? val.ToString() : ""));
            }
            else if (ev == "error" || ev == "cancelled")
            {
                string msg = label + "：" + (val != null ? val.ToString() : "");
                SetStatus(msg);
                Write(msg);
            }
        }

        private void Poll()
        {
            PageEvent ev;
            while (_events.TryDequeue(out ev))
            {
                if (ev.Kind == "backups")
                {
                    if (ev.Token == _backupScanGen && ev.BackupLabels != null)
                    {
                        _rowBackupLabels.Clear();
                        foreach (KeyValuePair<string, string> kv in ev.BackupLabels) _rowBackupLabels[kv.Key] = kv.Value;
                        _anyBackupAvailable = ev.AnyBackup;
                        _grid.RefreshAllActions();
                        RefreshClearAllButton();
                    }
                    continue;
                }
                if (ev.Kind == "done")
                {
                    _busy = false;
                    _downloading = false;
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _cancelBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                    SetWidgetStates(false);
                    UpdateLabels(null);
                    RefreshBackupCacheAsync();
                }
                else if (ev.Token != _generation)
                {
                    continue;
                }
                else if (ev.Kind == "progress")
                {
                    if (_cancelEvent.IsCancelled || _cancelEvent.IsPaused) continue;
                    if (_cancelEvent.Phase == "committing" || (ev.Progress.HasValue && ev.Progress.Value >= 75.0))
                    {
                        _downloading = false;
                        _pauseBtn.Visibility = Visibility.Collapsed;
                        SetWidgetStates(false);
                    }
                    SetStatus(ev.Text);
                    if (!ev.Progress.HasValue)
                    {
                        _progressBar.IsIndeterminate = true;
                    }
                    else
                    {
                        _progressBar.IsIndeterminate = false;
                        _progressBar.Value = ev.Progress.Value;
                    }
                    string txt = ev.Text ?? "";
                    bool throttle = (_cancelEvent.Phase != "committing") &&
                                    (!ev.Progress.HasValue || ev.Progress.Value < 75.0) &&
                                    (txt.StartsWith("正在下载", StringComparison.Ordinal) || txt.StartsWith("下载：", StringComparison.Ordinal));
                    if (throttle)
                    {
                        double now = _mono.Elapsed.TotalSeconds;
                        if (now - _lastDownloadLogSec < 1.5) continue;
                        _lastDownloadLogSec = now;
                    }
                    Write(txt);
                }
                else if (ev.Kind == "error" || ev.Kind == "cancelled")
                {
                    SetStatus(ev.Text);
                    Write(ev.Text);
                }
            }
        }

        public void DisposeResources()
        {
            try { _saveTimer.Stop(); } catch { }
            try { _pollTimer.Stop(); } catch { }
            if (_ownsCancelEvent && _cancelEvent != null)
            {
                try { _cancelEvent.Dispose(); } catch { }
            }
        }

        public void Write(string text)
        {
            _app.WriteLog(text);
        }

        private static List<Dictionary<string, object>> CloneProfiles(List<Dictionary<string, object>> list)
        {
            List<Dictionary<string, object>> res = new List<Dictionary<string, object>>(list.Count);
            for (int i = 0; i < list.Count; i++) res.Add((Dictionary<string, object>)JsonUtil.DeepClone(list[i]));
            return res;
        }

        private static bool ProfilesEqual(List<Dictionary<string, object>> a, List<Dictionary<string, object>> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!JsonUtil.JsonEquals(a[i], b[i])) return false;
            }
            return true;
        }
    }
}
