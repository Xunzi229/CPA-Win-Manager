using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace CpaManager
{
    public sealed partial class InstallerPage
    {
        private void Run(InstallerAction action, bool allRows, bool prereleaseOnce = false)
        {
            if (Busy || _runtime.Blocked)
            {
                _tasks.Status = "请等待当前操作结束。";
                return;
            }
            if (action == InstallerAction.Uninstall)
            {
                UninstallSelected();
                return;
            }
            _tasks.Run(action, allRows, allRows ? null : CurrentProfile(), TargetDirectory(), prereleaseOnce);
        }

        private void ApplyRefresh(SoftwareProfile profile)
        {
            UpdateRow(profile.Data);
            _autoSave.Schedule();
        }

        private bool SaveDownloadHistory(SoftwareProfile profile)
        {
            UpdateRow(profile.Data);
            return Persist(true);
        }

        private void LaunchInstaller(string name, string path)
        {
            if (_runtime.IsClosing) return;
            if (_windows.Open(_log, path, "打开安装器失败", text => _tasks.Status = text))
            {
                _tasks.Status = name + "：已打开安装向导。";
                _log.Info(_tasks.Status);
            }
        }

        private void Clear(bool allRows)
        {
            if (Busy || _runtime.Blocked) return;
            List<Dictionary<string, object>> rows;
            if (allRows)
            {
                rows = new List<Dictionary<string, object>>(_tasks.Profiles);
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
                    _tasks.Status = "所选软件仍有检查或下载任务，请完成或取消后再清理。";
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
            if (!_windows.Confirm("清空下载包",
                string.Format(CultureInfo.InvariantCulture, "删除所选范围内的 {0} 个已记录安装包及当前附件缓存？\n已安装的软件不会被删除。", count),
                false))
            {
                return;
            }
            _clearing = true;
            _tasks.Status = "正在清理安装包及下载缓存…";
            List<Dictionary<string, object>> snapshots = new List<Dictionary<string, object>>(rows.Count);
            List<ReleaseCatalog> catalogs = new List<ReleaseCatalog>(rows.Count);
            foreach (Dictionary<string, object> row in rows)
            {
                SoftwareProfile profile = new SoftwareProfile(row);
                snapshots.Add(profile.Snapshot().Data);
                catalogs.Add(_tasks.Catalog(profile));
            }
            var updatedProfiles = new List<Dictionary<string, object>>(snapshots.Count);
            var allErrors = new List<string>();
            var result = new PageEvent { Kind = PageEventKind.Cleared, Profiles = updatedProfiles };
            WorkScheduler.Operations.Run(delegate
            {
                for (int index = 0; index < snapshots.Count; index++)
                {
                    List<string> errors;
                    updatedProfiles.Add(InstallerBackend.ClearHistory(snapshots[index], out errors, catalogs[index].Records));
                    if (errors != null) allErrors.AddRange(errors);
                }
            }, failure => result.Failure = failure, delegate
            {
                if (allErrors.Count > 0)
                {
                    if (result.Failure != null) allErrors.Add(result.Failure.Message);
                    result.Failure = new OperationFailure(FailureKind.Storage, string.Join("；", allErrors));
                }
                _events.Enqueue(result);
            });
        }

        private void ApplyClearedHistory(Dictionary<string, object> result)
        {
            Dictionary<string, object> current = SoftwareProfiles.FindById(_tasks.Profiles,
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
                _windows.Open(_log, dir, "打开目录失败", text => _tasks.Status = text);
            }
            catch (Exception ex)
            {
                _tasks.Status = _log.Report("打开目录失败", ex);
            }
        }

        private void HandlePageEvent(PageEvent ev)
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
                _tasks.Status = ev.Failure == null ? "下载包清理完成。" : _log.Report("清理失败", ev.Failure);
                Persist(false);
                _tasks.ResetProgress();
                return;
            }
            if (ev.Kind == PageEventKind.Installed)
            {
                _localScanning = false;
                bool changed = _tasks.ApplyInstalled(ev.Records, ev.Silent);
                foreach (var row in _tasks.Profiles) UpdateRow(row, true);
                _grid.ApplyOrder();
                if (changed) Persist(true);
            }
            else if (ev.Kind == PageEventKind.InstalledError)
            {
                _localScanning = false;
                _tasks.Status = _log.Report("读取已安装软件失败", ev.Failure);
            }
        }

        public void DisposeResources()
        {
            _settings.TableRowHeightChanged -= _grid.SetRowHeight;
            _settings.PreferencesChanged -= OnPreferencesChanged;
            _tasks.RowChanged -= _grid.RefreshRowActionsById;
            _tasks.Refreshed -= ApplyRefresh;
            _tasks.SaveHistory = null;
            _tasks.LaunchRequested -= LaunchInstaller;
            _autoSave.Stop();
            _events.Dispose();
            try { _installedPollTimer.Stop(); } catch { }
            try { if (_initScanTimer != null) _initScanTimer.Stop(); } catch { }
            try { if (_uninstallTimer != null) _uninstallTimer.Stop(); } catch { }
        }
    }
}
