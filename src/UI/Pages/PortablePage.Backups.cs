using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace CpaManager
{
    public sealed partial class PortablePage
    {
        private bool _backupScanRunning;

        private void RefreshBackupCacheAsync()
        {
            if (_app.IsClosing) return;
            int gen = ++_backupScanGen;
            if (_backupScanRunning) return;
            _backupScanRunning = true;
            List<KeyValuePair<string, KeyValuePair<string, string>>> snapshot = new List<KeyValuePair<string, KeyValuePair<string, string>>>();
            for (int i = 0; i < _app.CustomProfiles.Count; i++)
            {
                Dictionary<string, object> prof = _app.CustomProfiles[i];
                string id = JsonUtil.GetString(prof, "id", "");
                string dir = JsonUtil.GetString(prof, "directory", "");
                string repo = JsonUtil.GetString(prof, "repository", "");
                snapshot.Add(new KeyValuePair<string, KeyValuePair<string, string>>(id, new KeyValuePair<string, string>(dir, repo)));
            }
            WorkScheduler.Scans.Run(delegate
            {
                Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
                var warnings = new List<string>();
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
                        catch (Exception error) { warnings.Add(dir + "：" + error.Message); }
                    }
                    labels[id] = text;
                }
                _events.Enqueue(new PageEvent
                {
                    Kind = PageEventKind.Backups, Token = gen, BackupLabels = labels, AnyBackup = any,
                    Text = warnings.Count > 0 ? "部分备份目录扫描失败：" + string.Join("；", warnings) : null
                });
            }, error => _events.Enqueue(new PageEvent { Kind = PageEventKind.Backups, Token = gen, Failure = error }));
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
                SetStatus(_log.Report("读取安装备份失败", ex));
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
                StartBackupCleanup(delegate(Action<double?, string> report, DownloadControl ctrl)
                {
                    BackupManager.ClearBackups(target, "portable", report, ctrl, repo, legacy, confirmed);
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
                SetStatus(_log.Report("读取安装备份失败", ex));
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
            StartBackupCleanup(delegate(Action<double?, string> report, DownloadControl ctrl)
            {
                ctrl.BeginCommit();
                int deleted = 0;
                List<string> errors = new List<string>();
                int idx = 0;
                foreach (KeyValuePair<string, HashSet<string>> kv in planned)
                {
                    report(100.0 * idx / planned.Count, "正在清理安装备份：" + kv.Key);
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
                report(100.0, string.Format(CultureInfo.InvariantCulture, "已清理 {0} 个安装备份。", deleted));
            });
        }
    }
}
