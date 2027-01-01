using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Controls;

namespace CpaManager
{
    public sealed partial class PortablePage
    {
        private void InvalidateSelection()
        {
            ClearDownloadState();
            ResetSelection();
        }

        private void ResetSelection()
        {
            _release = null;
            _assets = new List<Dictionary<string, object>>();
            _catalog = new ReleaseCatalog(new List<Dictionary<string, object>>());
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
            if (!_tasks.CancelCleanup()) return false;
            _generation++;
            _tasks.ResetProgress();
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
                string name = JsonUtil.GetString(_assets[idx], "name", "");
                if (_catalog.TemporaryPrerelease) _profile["selected_asset"] = name;
                else GitHubBackend.RememberAsset(_profile, name, _selectedVersionTag);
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
            Dictionary<string, object> rel = _catalog.Find(_selectedVersionTag);
            if (rel != null)
            {
                DisplayRelease(rel);
                Persist(true);
            }
        }

        private void DisplayRelease(Dictionary<string, object> release)
        {
            if (_profile == null || release == null) return;
            SoftwareProfile profile = new SoftwareProfile(_profile);
            ReleaseSelection selection = ReleaseSelection.Portable(profile, release);
            _release = selection.Release;
            _selectedVersionTag = selection.Tag;
            _assets = selection.Candidates;
            _suppressAssetChanged = true;
            _assetCombo.Items.Clear();
            for (int i = 0; i < _assets.Count; i++) _assetCombo.Items.Add(JsonUtil.GetString(_assets[i], "name", ""));
            _assetCombo.SelectedIndex = selection.AssetIndex;
            _suppressAssetChanged = false;

            profile.SelectPortable(selection.Tag, GitHubBackend.IsReleasePreview(release, selection.Tag), selection.AssetName);
            UpdateLabels(_profile);
            SetStatus(_assets.Count > 0
                ? ("已选择版本 " + selection.Tag + "，请选择对应附件安装。")
                : "此版本没有支持的 ZIP / EXE 附件。");
        }

        private void SetWidgetStates()
        {
            _grid.RefreshAllActions();
            if (Busy) _grid.CloseEditor();

            bool globalOk = !Busy;
            _addBtn.IsEnabled = globalOk;
            _checkAllBtn.IsEnabled = globalOk;
            _removeBtn.IsEnabled = globalOk;
            _libraryBtn.IsEnabled = globalOk;

            bool locked = _profile != null && RowPending(JsonUtil.GetString(_profile, "id", ""));
            _assetCombo.IsEnabled = !Busy && !locked;
            _checkBtn.IsEnabled = !Busy && !locked;

            RefreshClearAllButton();
            UpdateEntryStates();
        }

        private void StartBackupCleanup(Action<Action<double?, string>, DownloadControl> task)
        {
            if (Busy || PendingDownloads || _runtime.Blocked)
            {
                SetStatus("请等待当前操作完成。");
                return;
            }
            DownloadControl control = _tasks.BeginCleanup();
            int token = _generation;
            SetWidgetStates();

            WorkScheduler.Operations.Run(delegate
            {
                control.CheckCancel();
                task((percent, text) => _events.Enqueue(new PageEvent
                {
                    Kind = PageEventKind.Progress, Token = token, Progress = percent, Text = text
                }), control);
            }, error => _events.Enqueue(new PageEvent
            {
                Kind = PageEventKind.Failed, Token = token, Failure = error
            }), delegate
            {
                control.Finish();
                _events.Enqueue(new PageEvent { Kind = PageEventKind.Done, Token = token });
            });
        }

        private void Check(bool allRows, bool prereleaseOnce = false)
        {
            if (Busy || _runtime.Blocked)
            {
                SetStatus("请等待当前操作完成。");
                return;
            }
            if (_tasks.Profiles.Count > 0 && (allRows || _profile != null) && !Persist(false)) return;
            _tasks.Check(allRows, _profile, prereleaseOnce);
        }

        private void ApplyCatalog(SoftwareProfile profile, ReleaseCatalog catalog)
        {
            _rowCatalogs[profile.Id] = catalog;
            _localVersions.Remove(profile.Id);
            Dictionary<string, object> selected = catalog.PreferredPortable(profile);
            profile.LatestVersion = JsonUtil.GetString(selected, "tag", "");

            if (ReferenceEquals(profile.Data, _profile))
            {
                _repoEntry.Text = profile.Repository;
                _catalog = catalog;
                _versionChoices = catalog.Tags();
                DisplayRelease(selected);
            }
            else
            {
                ReleaseSelection selection = ReleaseSelection.Portable(profile, selected);
                profile.SelectPortable(selection.Tag, GitHubBackend.IsReleasePreview(selected, selection.Tag), selection.AssetName);
                UpdateLabels(profile.Data);
            }
            ScheduleSave();
        }

        private void Install()
        {
            if (Busy)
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
            if (!_windows.Confirm("确认安装", confirmMsg, false)) return;
            if (!Persist(false)) return;

            string id = JsonUtil.GetString(_profile, "id", "");
            if (RowPending(id) || _runtime.Blocked)
            {
                SetStatus("该软件已有检查或下载任务。");
                return;
            }

            _tasks.Install(new SoftwareProfile(_profile), _release, asset, target, _preserveEntry.Text);
        }

        private void OnInstalled(SoftwareProfile profile)
        {
            _localVersions.Remove(profile.Id);
            UpdateLabels(profile.Data);
            RefreshBackupCacheAsync();
            Persist(true);
        }

        private void HandlePageEvent(PageEvent ev)
        {
            if (ev.Kind == PageEventKind.Backups)
            {
                _backupScanRunning = false;
                if (ev.Token != _backupScanGen) RefreshBackupCacheAsync();
                else if (ev.Failure != null) _log.Report("备份扫描失败", ev.Failure);
                else
                {
                    _log.Warn(ev.Text);
                    _rowBackupLabels.Clear();
                    foreach (KeyValuePair<string, string> kv in ev.BackupLabels) _rowBackupLabels[kv.Key] = kv.Value;
                    _anyBackupAvailable = ev.AnyBackup;
                    _grid.RefreshAllActions();
                    RefreshClearAllButton();
                }
                return;
            }
            if (ev.Kind == PageEventKind.Done)
            {
                _tasks.EndCleanup();
                SetWidgetStates();
                UpdateLabels(null);
                RefreshBackupCacheAsync();
            }
            else if (ev.Token != _generation)
            {
                return;
            }
            else if (ev.Kind == PageEventKind.Progress)
            {
                _tasks.ReportCleanup(ev.Progress, ev.Text);
            }
            else if (ev.Kind == PageEventKind.Failed)
            {
                SetStatus(_log.Report("清理安装备份", ev.Failure));
            }
        }

        public void DisposeResources()
        {
            _settings.TableRowHeightChanged -= _grid.SetRowHeight;
            _settings.PreferencesChanged -= OnPreferencesChanged;
            _tasks.RowChanged -= OnRowChanged;
            _tasks.CatalogReady -= ApplyCatalog;
            _tasks.Installed -= OnInstalled;
            _autoSave.Stop();
            _events.Dispose();
            _tasks.EndCleanup();
        }
    }
}
