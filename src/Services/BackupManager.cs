using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CpaManager
{
    public sealed class BackupCleanupError : Exception
    {
        public int Deleted { get; private set; }
        public BackupCleanupError(int deleted, List<string> errors)
            : base(string.Format(CultureInfo.InvariantCulture, "已清理 {0} 个备份，部分清理失败：\n{1}", deleted, string.Join("\n", errors)))
        {
            Deleted = deleted;
        }
    }

    public static class BackupManager
    {
        public static string PortableBackupPrefix(string repository)
        {
            string key = RepositoryUtil.Normalize(repository).ToLowerInvariant();
            return ".install-backup-" + FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(key)) + "-";
        }

        private static readonly Regex PortableLegacyBackupRegex = new Regex(@"^\.install-backup-[0-9a-f]{32}$", RegexOptions.Compiled);
        private static readonly Regex PortableAllBackupRegex = new Regex(@"^\.install-backup-(?:[0-9a-f]{64}-)?[0-9a-f]{32}$", RegexOptions.Compiled);
        private static readonly Regex ProjectBackupRegex = new Regex(@"^\d{8}-\d{6}-[0-9a-f]{8}$", RegexOptions.Compiled);

        private static bool IsLowerHexSuffix(string name, int offset, int length)
        {
            if (name == null || name.Length != offset + length) return false;
            for (int i = offset; i < name.Length; i++)
            {
                char c = name[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex) return false;
            }
            return true;
        }

        public static List<string> BackupDirectories(string directory, string kind, string repository, bool legacyOnly)
        {
            string root = Path.GetFullPath(directory);
            string parent;
            Regex pattern = null;
            string repoPrefix = null;
            if (kind == "portable")
            {
                parent = root;
                if (legacyOnly)
                {
                    pattern = PortableLegacyBackupRegex;
                }
                else if (repository != null)
                {
                    if (string.IsNullOrEmpty(repository)) return new List<string>();
                    repoPrefix = PortableBackupPrefix(repository);
                }
                else
                {
                    pattern = PortableAllBackupRegex;
                }
            }
            else if (kind == "project")
            {
                parent = Path.Combine(root, ".update-backups");
                pattern = ProjectBackupRegex;
            }
            else
            {
                throw new ArgumentException("未知的安装备份类型。");
            }

            if (!Directory.Exists(parent) || FileSafety.IsReparsePoint(parent))
            {
                return new List<string>();
            }
            string resolvedParent = FileSafety.GetFinalPath(parent);
            List<string> results = new List<string>();
            string[] dirs = Directory.GetDirectories(parent);
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i];
                string name = Path.GetFileName(d);
                bool matched = repoPrefix != null
                    ? (name.StartsWith(repoPrefix, StringComparison.Ordinal) && IsLowerHexSuffix(name, repoPrefix.Length, 32))
                    : pattern.IsMatch(name);
                if (matched && !FileSafety.IsReparsePoint(d))
                {
                    string resolvedDirParent = Path.GetDirectoryName(FileSafety.GetFinalPath(d));
                    if (string.Equals(resolvedDirParent, resolvedParent, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(d);
                    }
                }
            }
            return results;
        }

        public static string BackupButtonText(string directory, string kind, string repository)
        {
            string text = "清空安装备份";
            if (string.IsNullOrEmpty(directory)) return text;
            try
            {
                int count = BackupDirectories(directory, kind, repository, false).Count;
                return count > 0 ? string.Format(CultureInfo.InvariantCulture, "{0} ({1})", text, count) : text;
            }
            catch
            {
                return text;
            }
        }

        public static int ClearBackups(string directory, string kind, Action<double?, string> report, DownloadControl control, string repository, bool legacyOnly, HashSet<string> confirmed)
        {
            string root = Path.GetFullPath(directory);
            if (!Directory.Exists(root))
            {
                if (report != null) report(100, "没有可清理的安装备份。");
                return 0;
            }
            int deleted = 0;
            List<string> errors = new List<string>();
            int backupCount = 0;
            using (new UpdateLock(root))
            {
                List<string> backups = BackupDirectories(root, kind, repository, legacyOnly);
                if (confirmed != null)
                {
                    List<string> filtered = new List<string>();
                    for (int i = 0; i < backups.Count; i++)
                    {
                        if (confirmed.Contains(backups[i]) || confirmed.Contains(Path.GetFullPath(backups[i])))
                        {
                            filtered.Add(backups[i]);
                        }
                    }
                    backups = filtered;
                }
                backupCount = backups.Count;
                if (control != null) control.BeginCommit();
                string parent = (kind == "portable") ? root : Path.Combine(root, ".update-backups");
                string resolvedParent = FileSafety.GetFinalPath(parent);
                string resolvedRoot = FileSafety.GetFinalPath(root);
                for (int i = 0; i < backups.Count; i++)
                {
                    string b = backups[i];
                    string bName = Path.GetFileName(b);
                    string resolvedB = FileSafety.GetFinalPath(b);
                    string resolvedBParent = Path.GetDirectoryName(resolvedB);
                    if (FileSafety.IsReparsePoint(parent) || FileSafety.IsReparsePoint(b) ||
                        !string.Equals(resolvedBParent, resolvedParent, StringComparison.OrdinalIgnoreCase) ||
                        !FileSafety.IsWithinRoot(resolvedRoot, resolvedB))
                    {
                        errors.Add(bName + "：备份路径已变化");
                        continue;
                    }
                    try
                    {
                        Directory.Delete(b, true);
                        deleted++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(bName + "：" + ex.Message);
                    }
                    if (report != null)
                    {
                        report(100.0 * (i + 1) / backups.Count, "正在清理安装备份…");
                    }
                }
            }
            if (errors.Count > 0)
            {
                throw new BackupCleanupError(deleted, errors);
            }
            if (report != null)
            {
                report(100, backupCount > 0 ? string.Format(CultureInfo.InvariantCulture, "已清理 {0} 个安装备份。", deleted) : "没有可清理的安装备份。");
            }
            return deleted;
        }
    }
}
