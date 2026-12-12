using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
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
            _progress.TogglePause(_cancelEvent);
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

            SoftwareTaskBatch batch = _app.CreateSoftwareBatch(PageKey, _app.CustomProfiles, allRows);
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
                if (batch.CheckPortable(prof,
                    delegate(SoftwareJob job, string ev, object val, Dictionary<string, object> current)
                    {
                        if (ev == "stale_release")
                        {
                            skipped++;
                            SetStatus((string)val);
                            return;
                        }
                        HandleTaskEvent(job, ev, val, current);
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

        private void ApplyCatalog(Dictionary<string, object> prof, List<Dictionary<string, object>> catalog)
        {
            string id = JsonUtil.GetString(prof, "id", "");
            string repo = JsonUtil.GetString(prof, "repository", "");
            _rowCatalogs[id] = catalog;
            if (_cache.Put(repo, catalog, _app.IncludePrerelease, null)) _app.SaveCatalogs();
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

            SoftwareTaskBatch batch = _app.CreateSoftwareBatch(PageKey, _app.CustomProfiles, false);
            batch.InstallPortable(_profile, _release, asset, target, _preserveEntry.Text, HandleTaskEvent);
        }

        private void HandleTaskEvent(SoftwareJob job, string ev, object val, Dictionary<string, object> prof)
        {
            string identity = job.RowId;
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
                ApplyCatalog(prof, (List<Dictionary<string, object>>)val);
                SetStatus(label + "：检查完成。");
                Write(label + "：检查完成。");
            }
            else if (ev == "progress")
            {
                KeyValuePair<double?, string> progress = (KeyValuePair<double?, string>)val;
                _progress.Report(job.Control, progress.Key, progress.Value, label + "：");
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
                    _progress.Report(_cancelEvent, ev.Progress, ev.Text);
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
            _autoSave.Stop();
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
    }
}
