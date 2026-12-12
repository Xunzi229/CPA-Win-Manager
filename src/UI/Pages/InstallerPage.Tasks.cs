using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;

namespace CpaManager
{
    public sealed partial class InstallerPage
    {
        public void TogglePause()
        {
            if (!CanPause) return;
            _progress.TogglePause(_control);
            _app.RefreshLogTaskControls();
        }

        private void Run(InstallerAction action, bool allRows)
        {
            if (Busy || _app.ManagerBusy || _app.IsClosing)
            {
                _statusText.Text = "请等待当前操作结束。";
                return;
            }
            if (action == InstallerAction.Uninstall)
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

            if (allRows && action == InstallerAction.Download)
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
                string actionDesc = action == InstallerAction.Check ? "检查" : (action == InstallerAction.Download ? "下载" : "安装/更新");
                Write(string.Format(CultureInfo.InvariantCulture, "开始批量{0}共 {1} 款安装向导软件…", actionDesc, rows.Count));
            }

            SoftwareTaskBatch batch = _app.CreateSoftwareBatch(PageKey, _app.InstallerProfiles, allRows);
            string directory = TargetDirectory();
            List<InstalledRecord> installedSnapshot = new List<InstalledRecord>(_installedRecords);
            foreach (Dictionary<string, object> row in rows)
            {
                batch.RunInstaller(new SoftwareProfile(row), action, directory, installedSnapshot, HandleTaskEvent);
            }
        }

        private void HandleTaskEvent(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile prof)
        {
            string identifier = job.RowId;
            if (message.Kind == SoftwareEventKind.StaleRelease)
            {
                _statusText.Text = message.Text;
                return;
            }
            _app.UpdateSoftwareDownload(job, message, prof == null ? identifier : prof.Name);

            if (message.Kind == SoftwareEventKind.Done)
            {
                _grid.RefreshRowActionsById(identifier);
                if (!_tasks.HasPage(PageKey))
                {
                    _cancelBtn.Visibility = Visibility.Collapsed;
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                }
                if (job.Kind == SoftwareJobKind.Download && job.Started)
                {
                    _pauseBtn.Visibility = Visibility.Collapsed;
                    _progressBar.IsIndeterminate = false;
                    _control = new DownloadControl();
                    _ownsControl = true;
                }
                return;
            }
            if (prof == null) return;
            string profName = prof.Name;

            if (message.Kind == SoftwareEventKind.Queued || message.Kind == SoftwareEventKind.Started)
            {
                string st = job.Kind == SoftwareJobKind.Check ? "检查中" : (job.Started ? "下载中" : "排队中");
                _grid.RefreshRowActionsById(identifier);
                _cancelBtn.Visibility = Visibility.Visible;
                _statusText.Text = profName + "：" + st;
                if (message.Kind == SoftwareEventKind.Started)
                {
                    if (job.Kind == SoftwareJobKind.Check || prof.Release == null)
                    {
                        Write(profName + "：开始检查更新…");
                    }
                    else
                    {
                        Write(profName + "：正在准备安装包…");
                    }
                }
                if (message.Kind == SoftwareEventKind.Started && job.Kind == SoftwareJobKind.Download)
                {
                    if (_ownsControl && _control != null) { try { _control.Dispose(); } catch { } }
                    _control = job.Control;
                    _ownsControl = false;
                    _progressBar.IsIndeterminate = false;
                    _progressBar.Value = 0;
                }
            }
            else if (message.Kind == SoftwareEventKind.SkipInstalled)
            {
                SoftwareProfile skipped = message.SkippedProfile;
                InstalledRecord rec = InstalledSoftware.MatchInstalled(skipped.Data, _installedIndex);
                string ver = rec != null ? rec.Version : "";
                string msg = string.Format(CultureInfo.InvariantCulture, "{0}：当前本地安装版本 ({1}) 大于等于最新版本 ({2})，跳过安装。",
                    skipped.Name, ver, skipped.SelectedVersion);
                _statusText.Text = msg;
                Write(msg);
            }
            else if (message.Kind == SoftwareEventKind.InstallerRefresh)
            {
                if (!_app.ProfileStore.ApplyInstaller(prof, message.Refresh, _app.IncludePrerelease))
                {
                    _statusText.Text = profName + "：版本目录无效，请重新检查。";
                    Write(_statusText.Text);
                    return;
                }
                _app.SaveCatalogs();
                UpdateRow(prof.Data);
                _autoSave.Schedule();
                if (job.Kind == SoftwareJobKind.Check)
                {
                    _statusText.Text = profName + "：检查完成。";
                    Write(_statusText.Text);
                }
            }
            else if (message.Kind == SoftwareEventKind.Downloaded)
            {
                InstallerDownloadResult result = message.Download;
                prof.History = result.History;
                UpdateRow(prof.Data);
                Write(profName + "：安装包已就绪。");
                if (Persist(true) && result.Launch && !job.Control.IsCancelled && !job.CancelRequested &&
                    !_app.IsClosing && !string.IsNullOrEmpty(result.Path))
                {
                    _statusText.Text = AppTheme.SafeShellOpen(result.Path)
                        ? profName + "：已打开安装向导。"
                        : "打开安装器失败：" + result.Path;
                    Write(_statusText.Text);
                }
            }
            else if (message.Kind == SoftwareEventKind.Transfer)
            {
                _pauseBtn.Content = "⏸";
                _pauseBtn.Visibility = Visibility.Visible;
                if (prof.Release == null) Write(profName + "：开始下载安装包…");
            }
            else if (message.Kind == SoftwareEventKind.Progress)
            {
                _progress.Report(job.Control, message.Percent, message.Text);
            }
            else if (message.Kind == SoftwareEventKind.Log)
            {
                Write(message.Text);
            }
            else if (message.Kind == SoftwareEventKind.Error || message.Kind == SoftwareEventKind.Cancelled)
            {
                string msg = profName + "：" + message.Text;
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
            List<ReleaseCatalog> catalogs = new List<ReleaseCatalog>(rows.Count);
            foreach (Dictionary<string, object> row in rows)
            {
                SoftwareProfile profile = new SoftwareProfile(row);
                snapshots.Add(profile.Snapshot().Data);
                catalogs.Add(_app.ProfileStore.InstallerCatalog(profile, _app.IncludePrerelease));
            }
            Thread t = new Thread(delegate()
            {
                List<Dictionary<string, object>> updatedProfiles = new List<Dictionary<string, object>>(snapshots.Count);
                List<string> allErrors = new List<string>();
                try
                {
                    for (int i = 0; i < snapshots.Count; i++)
                    {
                        List<string> errs;
                        Dictionary<string, object> updated = InstallerBackend.ClearHistory(snapshots[i], out errs, catalogs[i].Records);
                        updatedProfiles.Add(updated);
                        if (errs != null && errs.Count > 0) allErrors.AddRange(errs);
                    }
                    _events.Enqueue(new PageEvent { Kind = PageEventKind.Cleared, Profiles = updatedProfiles, Errors = allErrors });
                }
                catch (Exception ex)
                {
                    allErrors.Add(ex.Message);
                    _events.Enqueue(new PageEvent { Kind = PageEventKind.Cleared, Profiles = updatedProfiles, Errors = allErrors });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ApplyClearedHistory(Dictionary<string, object> result)
        {
            Dictionary<string, object> current = SoftwareProfiles.FindById(_app.InstallerProfiles,
                JsonUtil.GetString(result, "id", ""), JsonUtil.GetString(result, "repository", ""));
            if (current == null) return;
            current["history"] = JsonUtil.GetList(result, "history") ?? new List<object>();
            UpdateRow(current, true);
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
                if (ev.Kind == PageEventKind.Cleared)
                {
                    _clearing = false;
                    if (ev.Profiles != null)
                    {
                        for (int i = 0; i < ev.Profiles.Count; i++)
                        {
                            ApplyClearedHistory(ev.Profiles[i]);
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
                if (ev.Kind == PageEventKind.Installed)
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
                else if (ev.Kind == PageEventKind.InstalledError)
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
            _autoSave.Stop();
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
