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

        private void StartBackupCleanup(Action<Action<double?, string>, DownloadControl> task)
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
                try
                {
                    task((percent, text) => _events.Enqueue(new PageEvent
                    {
                        Kind = PageEventKind.Progress, Token = token, Progress = percent, Text = text
                    }), control);
                }
                catch (DownloadCancelled dc)
                {
                    _events.Enqueue(new PageEvent { Kind = PageEventKind.Cancelled, Token = token, Text = dc.Message });
                }
                catch (Exception ex)
                {
                    _events.Enqueue(new PageEvent { Kind = PageEventKind.Error, Token = token, Text = ex.Message });
                }
                finally
                {
                    control.Finish();
                    _events.Enqueue(new PageEvent { Kind = PageEventKind.Done, Token = token });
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
                SoftwareProfile prof = new SoftwareProfile(rows[i]);
                try { RepositoryUtil.Normalize(prof.Repository); }
                catch
                {
                    skipped++;
                    SetStatus("请先填写有效的 GitHub 地址。");
                    continue;
                }
                if (batch.CheckPortable(prof,
                    delegate(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile current)
                    {
                        if (message.Kind == SoftwareEventKind.StaleRelease)
                        {
                            skipped++;
                            SetStatus(message.Text);
                            return;
                        }
                        HandleTaskEvent(job, message, current);
                        if (message.Kind == SoftwareEventKind.Catalog) success++;
                        else if (message.Kind == SoftwareEventKind.Error) failed++;
                        else if (message.Kind == SoftwareEventKind.Cancelled) cancelled++;
                        else if (message.Kind == SoftwareEventKind.Done)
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

        private void ApplyCatalog(SoftwareProfile profile, ReleaseCatalog catalog)
        {
            _rowCatalogs[profile.Id] = catalog;
            if (_cache.Put(profile.Repository, catalog.Records, _app.IncludePrerelease, null)) _app.SaveCatalogs();
            _localVersions.Remove(profile.Id);
            Dictionary<string, object> selected = catalog.PreferredPortable(profile);
            profile.LatestVersion = JsonUtil.GetString(selected, "tag", "");

            if (ReferenceEquals(profile.Data, _profile))
            {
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
            batch.InstallPortable(new SoftwareProfile(_profile), _release, asset, target, _preserveEntry.Text, HandleTaskEvent);
        }

        private void HandleTaskEvent(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile prof)
        {
            string identity = job.RowId;
            _app.UpdateSoftwareDownload(job, message, prof == null ? identity : ProfileLabel(prof.Data));

            if (message.Kind == SoftwareEventKind.Done)
            {
                _grid.RefreshRowActionsById(identity);
                SetWidgetStates(false);
                if (!_tasks.HasPage(PageKey))
                {
                    _cancelBtn.Visibility = Visibility.Collapsed;
                }
                if (job.Kind == SoftwareJobKind.Download && job.Started)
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
            string label = ProfileLabel(prof.Data);

            if (message.Kind == SoftwareEventKind.Queued || message.Kind == SoftwareEventKind.Started)
            {
                _grid.RefreshRowActionsById(identity);
                SetWidgetStates(false);
                _cancelBtn.Visibility = Visibility.Visible;
                SetStatus(label + "：" + (job.Kind == SoftwareJobKind.Check ? "检查中" : (job.Started ? "下载中" : "排队中")));
                if (message.Kind == SoftwareEventKind.Started && job.Kind == SoftwareJobKind.Download)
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
            else if (message.Kind == SoftwareEventKind.Catalog)
            {
                ApplyCatalog(prof, message.Catalog);
                SetStatus(label + "：检查完成。");
                Write(label + "：检查完成。");
            }
            else if (message.Kind == SoftwareEventKind.Progress)
            {
                _progress.Report(job.Control, message.Percent, message.Text, label + "：");
            }
            else if (message.Kind == SoftwareEventKind.Installed)
            {
                _localVersions.Remove(identity);
                UpdateLabels(prof.Data);
                RefreshBackupCacheAsync();
                Persist(true);
                SetStatus(label + "：安装完成。");
            }
            else if (message.Kind == SoftwareEventKind.Log)
            {
                Write(label + "：" + message.Text);
            }
            else if (message.Kind == SoftwareEventKind.Error || message.Kind == SoftwareEventKind.Cancelled)
            {
                string msg = label + "：" + message.Text;
                SetStatus(msg);
                Write(msg);
            }
        }

        private void Poll()
        {
            PageEvent ev;
            while (_events.TryDequeue(out ev))
            {
                if (ev.Kind == PageEventKind.Backups)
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
                if (ev.Kind == PageEventKind.Done)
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
                else if (ev.Kind == PageEventKind.Progress)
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
                else if (ev.Kind == PageEventKind.Error || ev.Kind == PageEventKind.Cancelled)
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
