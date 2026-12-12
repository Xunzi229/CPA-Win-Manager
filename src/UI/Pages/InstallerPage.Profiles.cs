using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace CpaManager
{
    public sealed partial class InstallerPage
    {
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

            if (SoftwareProfiles.FindByRepository(_app.InstallerProfiles, repo, prof) != null)
            {
                _statusText.Text = "该 GitHub 软件源已存在，请使用对应的软件记录。";
                return false;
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
                prof.Remove("selected_version");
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

        public bool Persist(bool quiet)
        {
            _autoSave.Stop();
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

        public void ResetRemoteVersions()
        {
            _grid.CloseEditor();
            foreach (Dictionary<string, object> profile in _app.InstallerProfiles) UpdateRow(profile, true);
            _grid.ApplyOrder();
            _grid.RefreshAllActions();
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

            List<Dictionary<string, object>> cat = _app.ProfileStore.InstallerCatalog(prof, _app.IncludePrerelease);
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
                List<Dictionary<string, object>> cat = _app.ProfileStore.InstallerCatalog(prof, _app.IncludePrerelease);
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
                List<Dictionary<string, object>> cat = _app.ProfileStore.InstallerCatalog(prof, _app.IncludePrerelease);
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
                prof["selected_version"] = value;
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
                address => SoftwareProfiles.FindByRepository(_app.InstallerProfiles, address) != null,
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
            Dictionary<string, object> prof = SoftwareProfiles.FindByRepository(_app.InstallerProfiles, repo);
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
    }
}
