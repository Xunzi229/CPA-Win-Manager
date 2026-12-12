using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CpaManager
{
    public sealed partial class PortablePage
    {
        private Dictionary<string, object> FindProfileById(string id)
        {
            return SoftwareProfiles.FindById(_app.CustomProfiles, id);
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
            return SoftwareProfiles.FindByRepository(_app.CustomProfiles, address) != null;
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
            SetSaveStatus("正在等待自动保存…");
            _autoSave.Schedule();
        }

        public bool Persist(bool quiet)
        {
            _autoSave.Stop();
            if (_profile != null)
            {
                string repo = _repoEntry.Text.Trim();
                if (!string.IsNullOrEmpty(repo))
                {
                    Dictionary<string, object> duplicate;
                    try
                    {
                        duplicate = SoftwareProfiles.FindByRepository(_app.CustomProfiles, repo, _profile);
                    }
                    catch (Exception ex)
                    {
                        SetStatus(ex.Message);
                        SetSaveStatus("未保存：请填写有效的 GitHub 地址");
                        return false;
                    }
                    if (duplicate != null)
                    {
                        SetStatus("该 GitHub 软件源已存在，请使用对应的软件记录；安装根目录可以重复。");
                        SetSaveStatus("未保存：GitHub 软件源重复");
                        return false;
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
                if (!ProfilesEqual(_app.CustomProfiles, _savedProfilesSnapshot))
                {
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
