using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CpaManager
{
    public sealed class InstalledRecord
    {
        public string Id;
        public string Name;
        public string Version;
        public string Directory;
        public string Uninstall;
        public string Publisher;
    }

    public static class InstalledSoftware
    {
        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr ShellExecuteW(
            IntPtr hwnd, string lpOperation, string lpFile, string lpParameters, string lpDirectory, int nShowCmd);

        public static string InstallationDirectory(string location, string icon)
        {
            string loc = Environment.ExpandEnvironmentVariables((location ?? "").Trim().Trim('"'));
            if (!string.IsNullOrEmpty(loc)) return loc;
            string iconRaw = icon ?? "";
            Match m = Regex.Match(iconRaw, @"^\s*""([^""]+)""");
            string path = m.Success ? m.Groups[1].Value : Regex.Replace(iconRaw.Trim(), @",\s*-?\d+\s*$", "");
            path = Environment.ExpandEnvironmentVariables(path);
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(path))
            {
                return Path.GetDirectoryName(path) ?? "";
            }
            return "";
        }

        public static List<InstalledRecord> ScanInstalled()
        {
            List<InstalledRecord> records = new List<InstalledRecord>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string basePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

            KeyValuePair<string, RegistryHive>[] hives = new KeyValuePair<string, RegistryHive>[]
            {
                new KeyValuePair<string, RegistryHive>("HKCU", RegistryHive.CurrentUser),
                new KeyValuePair<string, RegistryHive>("HKLM", RegistryHive.LocalMachine)
            };
            KeyValuePair<int, RegistryView>[] views = new KeyValuePair<int, RegistryView>[]
            {
                new KeyValuePair<int, RegistryView>(256, RegistryView.Registry64),
                new KeyValuePair<int, RegistryView>(512, RegistryView.Registry32)
            };

            for (int h = 0; h < hives.Length; h++)
            {
                for (int v = 0; v < views.Length; v++)
                {
                    try
                    {
                        using (RegistryKey rootKey = RegistryKey.OpenBaseKey(hives[h].Value, views[v].Value))
                        using (RegistryKey parent = rootKey.OpenSubKey(basePath, false))
                        {
                            if (parent == null) continue;
                            string[] subKeys = parent.GetSubKeyNames();
                            for (int i = 0; i < subKeys.Length; i++)
                            {
                                string keyName = subKeys[i];
                                try
                                {
                                    using (RegistryKey key = parent.OpenSubKey(keyName, false))
                                    {
                                        if (key == null) continue;
                                        object sysComp = key.GetValue("SystemComponent");
                                        if (sysComp is int && (int)sysComp == 1) continue;
                                        string name = key.GetValue("DisplayName") as string;
                                        if (string.IsNullOrWhiteSpace(name)) continue;
                                        name = name.Trim();
                                        string version = ((key.GetValue("DisplayVersion") as string) ?? "").Trim();
                                        string installLoc = ((key.GetValue("InstallLocation") as string) ?? "").Trim();
                                        string displayIcon = ((key.GetValue("DisplayIcon") as string) ?? "").Trim();
                                        string dir = InstallationDirectory(installLoc, displayIcon);
                                        string uninstall = ((key.GetValue("UninstallString") as string) ?? "").Trim();
                                        string publisher = ((key.GetValue("Publisher") as string) ?? "").Trim();

                                        string sig = hives[h].Key + "\0" + keyName + "\0" + name + "\0" + version + "\0" + dir;
                                        if (!seen.Add(sig)) continue;

                                        InstalledRecord rec = new InstalledRecord();
                                        rec.Id = hives[h].Key + ":" + views[v].Key.ToString(CultureInfo.InvariantCulture) + ":" + keyName;
                                        rec.Name = name;
                                        rec.Version = version;
                                        rec.Directory = dir;
                                        rec.Uninstall = uninstall;
                                        rec.Publisher = publisher;
                                        records.Add(rec);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            records.Sort(delegate(InstalledRecord a, InstalledRecord b)
            {
                return string.Compare(a.Name.ToLowerInvariant(), b.Name.ToLowerInvariant(), StringComparison.Ordinal);
            });
            return records;
        }

        public static string NormalizedName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string v = Regex.Replace(value, @"\s+(?:version\s+|v)?\d+(?:\.\d+)+(?:\S*)\s*$", "", RegexOptions.IgnoreCase);
            v = Regex.Replace(v, @"\s*\((?:preview|x64|x86|arm64|64-bit|32-bit)\)\s*$", "", RegexOptions.IgnoreCase);
            StringBuilder sb = new StringBuilder(v.Length);
            string lower = v.ToLowerInvariant();
            for (int i = 0; i < lower.Length; i++)
            {
                if (char.IsLetterOrDigit(lower[i])) sb.Append(lower[i]);
            }
            return sb.ToString();
        }

        public sealed class InstalledIndex
        {
            public readonly List<InstalledRecord> Records;
            public readonly Dictionary<string, InstalledRecord> ById = new Dictionary<string, InstalledRecord>(StringComparer.Ordinal);
            public readonly Dictionary<string, List<InstalledRecord>> ByNormalizedName = new Dictionary<string, List<InstalledRecord>>(StringComparer.Ordinal);

            public InstalledIndex(List<InstalledRecord> records)
            {
                Records = records ?? new List<InstalledRecord>();
                for (int i = 0; i < Records.Count; i++)
                {
                    InstalledRecord rec = Records[i];
                    if (!string.IsNullOrEmpty(rec.Id) && !ById.ContainsKey(rec.Id))
                    {
                        ById[rec.Id] = rec;
                    }
                    string name = NormalizedName(rec.Name);
                    AddNameKey(name, rec);
                    string publisher = NormalizedName(rec.Publisher);
                    if (!string.IsNullOrEmpty(publisher) && name.StartsWith(publisher, StringComparison.Ordinal))
                    {
                        string stripped = name.Substring(publisher.Length);
                        if (!string.IsNullOrEmpty(stripped) && stripped != name)
                        {
                            AddNameKey(stripped, rec);
                        }
                    }
                }
            }

            private void AddNameKey(string key, InstalledRecord rec)
            {
                if (string.IsNullOrEmpty(key)) return;
                List<InstalledRecord> bucket;
                if (!ByNormalizedName.TryGetValue(key, out bucket))
                {
                    bucket = new List<InstalledRecord>();
                    ByNormalizedName[key] = bucket;
                }
                if (!bucket.Contains(rec)) bucket.Add(rec);
            }
        }

        public static InstalledIndex BuildIndex(List<InstalledRecord> records)
        {
            return new InstalledIndex(records);
        }

        public static InstalledRecord MatchInstalled(Dictionary<string, object> profile, InstalledIndex index)
        {
            if (profile == null || index == null) return null;
            string identity = JsonUtil.GetString(profile, "installed_id", "");
            if (!string.IsNullOrEmpty(identity))
            {
                InstalledRecord byId;
                return index.ById.TryGetValue(identity, out byId) ? byId : null;
            }
            bool autoVal;
            if (JsonUtil.TryGetExactBool(profile, "installed_auto", out autoVal) && !autoVal)
            {
                return null;
            }
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            string n1 = NormalizedName(JsonUtil.GetString(profile, "name", ""));
            string repo = JsonUtil.GetString(profile, "repository", "").TrimEnd('/');
            int slash = repo.LastIndexOf('/');
            string repoName = slash >= 0 ? repo.Substring(slash + 1) : repo;
            string n2 = NormalizedName(repoName);
            if (!string.IsNullOrEmpty(n1)) names.Add(n1);
            if (!string.IsNullOrEmpty(n2)) names.Add(n2);

            List<InstalledRecord> matches = new List<InstalledRecord>();
            foreach (string key in names)
            {
                List<InstalledRecord> bucket;
                if (!index.ByNormalizedName.TryGetValue(key, out bucket)) continue;
                for (int i = 0; i < bucket.Count; i++)
                {
                    if (!matches.Contains(bucket[i])) matches.Add(bucket[i]);
                }
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        public static InstalledRecord MatchInstalled(Dictionary<string, object> profile, List<InstalledRecord> records)
        {
            if (profile == null || records == null) return null;
            string identity = JsonUtil.GetString(profile, "installed_id", "");
            if (!string.IsNullOrEmpty(identity))
            {
                for (int i = 0; i < records.Count; i++)
                {
                    if (records[i].Id == identity) return records[i];
                }
                return null;
            }
            bool autoVal;
            if (JsonUtil.TryGetExactBool(profile, "installed_auto", out autoVal) && !autoVal)
            {
                return null;
            }
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            string n1 = NormalizedName(JsonUtil.GetString(profile, "name", ""));
            string repo = JsonUtil.GetString(profile, "repository", "").TrimEnd('/');
            int slash = repo.LastIndexOf('/');
            string repoName = slash >= 0 ? repo.Substring(slash + 1) : repo;
            string n2 = NormalizedName(repoName);
            if (!string.IsNullOrEmpty(n1)) names.Add(n1);
            if (!string.IsNullOrEmpty(n2)) names.Add(n2);

            List<InstalledRecord> matches = new List<InstalledRecord>();
            for (int i = 0; i < records.Count; i++)
            {
                InstalledRecord rec = records[i];
                string name = NormalizedName(rec.Name);
                string publisher = NormalizedName(rec.Publisher);
                if (names.Contains(name) ||
                    (!string.IsNullOrEmpty(publisher) && name.StartsWith(publisher, StringComparison.Ordinal) &&
                     names.Contains(name.Substring(publisher.Length))))
                {
                    matches.Add(rec);
                }
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        public static bool IsProfileUpToDate(Dictionary<string, object> profile, List<InstalledRecord> records)
        {
            InstalledRecord installed = MatchInstalled(profile, records);
            if (installed == null || string.IsNullOrEmpty(installed.Version)) return false;
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            string latestTag = JsonUtil.GetString(release, "tag", "");
            if (string.IsNullOrEmpty(latestTag)) return false;
            return VersionUtil.InstalledVersionGe(installed.Version, latestTag);
        }

        public static void UninstallCommand(string command, out string executable, out string arguments)
        {
            string cmd = Environment.ExpandEnvironmentVariables((command ?? "").Trim());
            Match m = Regex.Match(cmd, @"^""([^""\r\n]+\.exe)""(?:\s+(.*))?$", RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                m = Regex.Match(cmd, @"^([^""\r\n]+?\.exe)(?:\s+(.*))?$", RegexOptions.IgnoreCase);
            }
            if (!m.Success)
            {
                m = Regex.Match(cmd, @"^msiexec(?:\s+(.*))?$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    executable = "MsiExec.exe";
                    arguments = m.Groups[1].Success ? m.Groups[1].Value : "";
                    arguments = Regex.Replace(arguments, @"(?i)(?<!\S)/(?:i(?=\s|\{|$)|package(?=\s|$))", "/X");
                    return;
                }
            }
            if (!m.Success)
            {
                throw new ArgumentException("系统记录中没有可用的卸载命令，请在 Windows 设置中卸载。");
            }
            executable = m.Groups[1].Value;
            arguments = m.Groups[2].Success ? m.Groups[2].Value : "";
            if (string.Equals(Path.GetFileName(executable), "msiexec.exe", StringComparison.OrdinalIgnoreCase))
            {
                arguments = Regex.Replace(arguments, @"(?i)(?<!\S)/(?:i(?=\s|\{|$)|package(?=\s|$))", "/X");
            }
        }

        public static void LaunchUninstaller(InstalledRecord record)
        {
            List<InstalledRecord> all = ScanInstalled();
            InstalledRecord current = null;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Id == record.Id)
                {
                    current = all[i];
                    break;
                }
            }
            if (current == null)
            {
                throw new ArgumentException("软件已不在系统安装记录中，请刷新本地版本。");
            }
            string executable, arguments;
            UninstallCommand(current.Uninstall, out executable, out arguments);
            IntPtr res = ShellExecuteW(IntPtr.Zero, "open", executable, string.IsNullOrEmpty(arguments) ? null : arguments, null, 1);
            if (res.ToInt64() <= 32)
            {
                throw new IOException("无法打开系统卸载程序，请在 Windows 设置中卸载。");
            }
        }
    }
}
