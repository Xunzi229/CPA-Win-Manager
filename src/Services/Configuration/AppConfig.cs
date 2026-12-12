using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CpaManager
{
    public static class AppConfig
    {
        public static readonly string[] TabKeys = new string[] { "cli", "plus", "portable", "package" };
        public static readonly Dictionary<string, string> TabTitles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "cli", "CLIProxyAPI" },
            { "plus", "CPA-Manager-Plus" },
            { "portable", "免安装软件" },
            { "package", "安装向导软件" }
        };

        public const int MinTableRows = 3;
        public const int MaxTableRows = 30;
        public const int DefaultPortableRows = 7;
        public const int DefaultInstallerRows = 9;

        public const int MinRowHeight = 24;
        public const int MaxRowHeight = 48;
        public const int DefaultRowHeight = 32;

        public const int MinLogLines = 3;
        public const int MaxLogLines = 30;
        public const int DefaultLogLines = 6;
        public const int ExpandedLogLines = 14;
        public const int LogLinePixels = 21;

        public static readonly KeyValuePair<int, string>[] RowHeightPresets = new KeyValuePair<int, string>[]
        {
            new KeyValuePair<int, string>(26, "紧凑 (26px)"),
            new KeyValuePair<int, string>(32, "标准 (32px)"),
            new KeyValuePair<int, string>(36, "舒适 (36px)"),
            new KeyValuePair<int, string>(40, "宽松 (40px)")
        };

        public static List<string> ParseVisibleTabs(object value)
        {
            List<object> list = value as List<object>;
            List<string> result = new List<string>();
            if (list == null) return result;
            HashSet<string> present = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string s = list[i] as string;
                if (s != null) present.Add(s);
            }
            for (int i = 0; i < TabKeys.Length; i++)
            {
                if (present.Contains(TabKeys[i])) result.Add(TabKeys[i]);
            }
            return result;
        }

        public static int ParseDownloadWorkers(object value, int defaultVal)
        {
            if (value == null) return defaultVal;
            string raw = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(raw)) return defaultVal;
            int workers;
            if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out workers))
            {
                throw new ArgumentException("下载分块数必须是整数。");
            }
            if (workers < DownloadEngine.MinWorkers) workers = DownloadEngine.MinWorkers;
            else if (workers > DownloadEngine.MaxWorkers) workers = DownloadEngine.MaxWorkers;
            return workers;
        }

        private static int ClampInt(object value, int minVal, int maxVal, int defaultVal)
        {
            if (value == null) return defaultVal;
            string raw = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(raw)) return defaultVal;
            double d;
            if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return defaultVal;
            if (double.IsNaN(d) || double.IsInfinity(d)) return defaultVal;
            if (d < minVal) return minVal;
            if (d > maxVal) return maxVal;
            return (int)d;
        }

        public static int ClampRows(object value, int defaultVal)
        {
            return ClampInt(value, MinTableRows, MaxTableRows, defaultVal);
        }

        public static int ClampRowHeight(object value, int defaultVal)
        {
            return ClampInt(value, MinRowHeight, MaxRowHeight, defaultVal);
        }

        public static int ClampLogLines(object value, int defaultVal)
        {
            return ClampInt(value, MinLogLines, MaxLogLines, defaultVal);
        }

        public static Dictionary<string, object> SharedProxySettings(Dictionary<string, object> saved, Dictionary<string, Dictionary<string, object>> profiles)
        {
            Dictionary<string, object> shared = JsonUtil.GetDict(saved, "proxy_settings");
            bool enabledExact;
            if (shared != null && JsonUtil.TryGetExactBool(shared, "enabled", out enabledExact) && shared.ContainsKey("url") && shared["url"] is string)
            {
                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["enabled"] = enabledExact;
                result["url"] = (string)shared["url"];
                string mirror = "";
                try
                {
                    mirror = GitHubMirrorUtil.NormalizeMirror(JsonUtil.GetString(shared, "github_mirror", ""));
                }
                catch { mirror = ""; }
                if (!string.IsNullOrEmpty(mirror)) result["github_mirror"] = mirror;
                bool mirrorProxyExact;
                if (JsonUtil.TryGetExactBool(shared, "mirror_use_proxy", out mirrorProxyExact) && mirrorProxyExact)
                {
                    result["mirror_use_proxy"] = true;
                }
                return result;
            }
            Dictionary<string, object> chosen = null;
            if (profiles != null)
            {
                string[] keys = new string[] { "cli", "plus" };
                for (int i = 0; i < keys.Length; i++)
                {
                    Dictionary<string, object> p;
                    if (profiles.TryGetValue(keys[i], out p))
                    {
                        if (chosen == null) chosen = p;
                        if (JsonUtil.GetBool(p, "proxy_enabled", false) && !string.IsNullOrEmpty(JsonUtil.GetString(p, "proxy", "")))
                        {
                            chosen = p;
                            break;
                        }
                    }
                }
            }
            Dictionary<string, object> fallback = new Dictionary<string, object>(StringComparer.Ordinal);
            fallback["enabled"] = chosen != null && JsonUtil.GetBool(chosen, "proxy_enabled", false);
            fallback["url"] = chosen != null ? JsonUtil.GetString(chosen, "proxy", "http://127.0.0.1:7890") : "http://127.0.0.1:7890";
            return fallback;
        }

        public static Dictionary<string, Dictionary<string, object>> DefaultProfiles(string root)
        {
            Dictionary<string, Dictionary<string, object>> profiles = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            string[] keys = new string[] { "cli", "plus" };
            string[] names = new string[] { "CLIProxyAPI", "CPA-Manager-Plus" };
            string[] exes = new string[] { "cli-proxy-api.exe", "cpa-manager-plus.exe" };
            string[] patterns = new string[] { "CLIProxyAPI*", "cpa-manager-plus*" };

            string parentDir = Path.GetDirectoryName(Path.GetFullPath(root));
            for (int i = 0; i < keys.Length; i++)
            {
                string directory = Path.Combine(root, names[i]);
                string proxy = "http://127.0.0.1:7890";
                bool enabled = false;

                if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
                {
                    try
                    {
                        string[] dirs = Directory.GetDirectories(parentDir, patterns[i]);
                        Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                        for (int d = 0; d < dirs.Length; d++)
                        {
                            string candidate = dirs[d];
                            if (!File.Exists(Path.Combine(candidate, exes[i]))) continue;
                            directory = candidate;
                            string oldSettings = Path.Combine(candidate, "update", "update-settings.json");
                            try
                            {
                                if (File.Exists(oldSettings))
                                {
                                    Dictionary<string, object> old = JsonUtil.ParseDict(File.ReadAllText(oldSettings, Encoding.UTF8));
                                    string srvDir = JsonUtil.GetString(old, "server_dir", "");
                                    if (!string.IsNullOrEmpty(srvDir)) directory = srvDir;
                                    proxy = JsonUtil.GetString(old, "proxy", proxy);
                                    enabled = JsonUtil.GetBool(old, "proxy_enabled", false);
                                }
                            }
                            catch { }
                            break;
                        }
                    }
                    catch { }
                }

                Dictionary<string, object> prof = new Dictionary<string, object>(StringComparer.Ordinal);
                prof["directory"] = directory;
                prof["proxy"] = proxy;
                prof["proxy_enabled"] = enabled;
                prof["checks"] = new Dictionary<string, object>(StringComparer.Ordinal);
                prof["latest"] = new Dictionary<string, object>(StringComparer.Ordinal);
                profiles[keys[i]] = prof;
            }
            return profiles;
        }

        public static void EnsureIds(List<Dictionary<string, object>> profiles)
        {
            if (profiles == null) return;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < profiles.Count; i++)
            {
                Dictionary<string, object> p = profiles[i];
                string val = JsonUtil.GetString(p, "id", "");
                if (string.IsNullOrEmpty(val) || seen.Contains(val))
                {
                    val = Guid.NewGuid().ToString("N");
                    p["id"] = val;
                }
                seen.Add(val);
            }
        }
    }
}
