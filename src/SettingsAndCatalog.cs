using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CpaManager
{
    public static class SettingsStore
    {
        public static readonly byte[] Magic = Encoding.ASCII.GetBytes("CPA-SETTINGS\0\x01");
        public const string SettingsFilename = "manager-settings.json";
        public const string LegacySettingsFilename = "manager-settings.dat";

        public static void WriteSettings(string path, string payload)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir ?? ".", ".manager-settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, payload, new UTF8Encoding(false));
                FileSafety.AtomicReplace(temp, path, 4);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public static Dictionary<string, object> ReadSettings(string path, bool migrate, string legacyPath, Action<string> onReset)
        {
            string source = path;
            if (!File.Exists(path) && !string.IsNullOrEmpty(legacyPath) && File.Exists(legacyPath))
            {
                source = legacyPath;
            }
            if (!File.Exists(source))
            {
                return new Dictionary<string, object>(StringComparer.Ordinal);
            }
            byte[] data = File.ReadAllBytes(source);
            bool hasMagic = HasMagic(data);
            Dictionary<string, object> value;
            if (hasMagic)
            {
                try
                {
                    byte[] encrypted = new byte[data.Length - Magic.Length];
                    Array.Copy(data, Magic.Length, encrypted, 0, encrypted.Length);
                    byte[] plain = DpapiHelper.Unprotect(encrypted);
                    value = ParseDictBytes(plain);
                }
                catch (Exception)
                {
                    if (migrate)
                    {
                        string backup = source + ".bak-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                        FileSafety.AtomicReplace(source, backup, 2);
                        if (onReset != null) onReset(backup);
                    }
                    return new Dictionary<string, object>(StringComparer.Ordinal);
                }
            }
            else
            {
                value = ParseDictBytes(data);
            }
            if (migrate && (source != path || hasMagic))
            {
                WriteSettings(path, JsonUtil.Stringify(value, true));
                if (source != path && File.Exists(source))
                {
                    File.Delete(source);
                }
            }
            return value;
        }

        private static bool HasMagic(byte[] data)
        {
            if (data == null || data.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i]) return false;
            }
            return true;
        }

        private static Dictionary<string, object> ParseDictBytes(byte[] bytes)
        {
            try
            {
                string text = Encoding.UTF8.GetString(bytes);
                return JsonUtil.ParseDict(text);
            }
            catch (Exception ex)
            {
                throw new IOException("配置文件损坏，原文件未修改。", ex);
            }
        }
    }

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

    public sealed class CatalogEntry
    {
        public string Id;
        public string Name;
        public string Description;
        public string Repository;
        public List<string> Categories;
    }

    public static class SoftwareCatalog
    {
        private sealed class GroupDef
        {
            public string Category;
            public string[][] Rows;
            public GroupDef(string category, string[][] rows) { Category = category; Rows = rows; }
        }

        private static readonly GroupDef[] Groups = new GroupDef[]
        {
            new GroupDef("Windows / 系统增强", new string[][] {
                new string[] { "Windows Terminal", "Windows 终端", "microsoft/terminal" },
                new string[] { "Rufus", "制作启动 U 盘", "pbatard/rufus" },
                new string[] { "Files", "现代 Windows 文件管理器", "files-community/Files" },
                new string[] { "Flow Launcher", "Windows 快速启动器", "Flow-Launcher/Flow.Launcher" },
                new string[] { "Wox", "Windows 启动器", "Wox-launcher/Wox" },
                new string[] { "EarTrumpet", "Windows 音量管理增强", "File-New-Project/EarTrumpet" },
                new string[] { "QuickLook", "按空格预览文件", "QL-Win/QuickLook" },
                new string[] { "Twinkle Tray", "多显示器亮度控制", "xanderfrangos/twinkle-tray" },
                new string[] { "AutoHotkey", "Windows 自动化脚本", "AutoHotkey/AutoHotkey" },
                new string[] { "Ditto", "剪贴板历史管理", "sabrogden/Ditto" },
                new string[] { "ExplorerPatcher", "Windows 任务栏和资源管理器定制", "valinet/ExplorerPatcher" },
                new string[] { "Open-Shell", "Windows 开始菜单增强", "Open-Shell/Open-Shell-Menu" },
                new string[] { "TranslucentTB", "透明任务栏", "TranslucentTB/TranslucentTB" },
                new string[] { "Mica For Everyone", "Windows 窗口视觉效果", "MicaForEveryone/MicaForEveryone" },
                new string[] { "ScreenToGif", "屏幕录制 GIF", "NickeManarin/ScreenToGif" },
                new string[] { "PowerToys", "Windows 系统效率工具集", "microsoft/PowerToys" },
                new string[] { "ShareX", "截图、录屏和分享", "ShareX/ShareX" },
                new string[] { "OBS Studio", "录屏和直播", "obsproject/obs-studio" },
                new string[] { "Notepad++", "文本和代码编辑器", "notepad-plus-plus/notepad-plus-plus" },
                new string[] { "WinSCP", "SFTP、FTP 和文件传输", "winscp/winscp" },
                new string[] { "SumatraPDF", "轻量 PDF 阅读器", "sumatrapdfreader/sumatrapdf" },
                new string[] { "OpenSpeedy", "Windows 游戏变速工具", "game1024/OpenSpeedy" },
                new string[] { "Nomo", "所见即所得 Markdown 编辑器", "Xunzi229/nomo" }
            }),
            new GroupDef("网络 / 代理", new string[][] {
                new string[] { "FlClash", "基于 ClashMeta 的跨平台代理客户端", "chen08209/FlClash" },
                new string[] { "v2rayN", "支持 Xray 和 sing-box 的代理客户端", "2dust/v2rayN" },
                new string[] { "Clash Verge Rev", "基于 Tauri 的代理客户端", "clash-verge-rev/clash-verge-rev" },
                new string[] { "Sparkle", "基于 Mihomo 的代理客户端", "xishang0128/sparkle" },
                new string[] { "Clash Party", "基于 Mihomo 的代理客户端", "mihomo-party-org/clash-party" }
            }),
            new GroupDef("下载 / 影音", new string[][] {
                new string[] { "aria2", "支持多协议和多来源的命令行下载工具", "aria2/aria2" },
                new string[] { "yt-dlp", "命令行音视频下载工具", "yt-dlp/yt-dlp" },
                new string[] { "Kazumi", "支持自定义规则的番剧观看工具", "Predidit/Kazumi" }
            }),
            new GroupDef("文件管理 / 搜索", new string[][] {
                new string[] { "EverythingToolbar", "Everything 集成任务栏", "srwi/EverythingToolbar" },
                new string[] { "fzf", "文件和文本模糊搜索", "junegunn/fzf" },
                new string[] { "fd", "find 替代工具", "sharkdp/fd" },
                new string[] { "ripgrep", "快速文本搜索，grep 替代工具", "BurntSushi/ripgrep" },
                new string[] { "Duf", "磁盘空间查看", "muesli/duf" },
                new string[] { "Dust", "磁盘占用分析，du 替代工具", "bootandy/dust" },
                new string[] { "ncdu", "终端磁盘占用分析", "rofl0r/ncdu" },
                new string[] { "WinDirStat", "Windows 磁盘分析", "windirstat/windirstat" },
                new string[] { "Czkawka", "查找重复文件和大文件", "qarmin/czkawka" },
                new string[] { "7-Zip", "压缩和解压", "ip7z/7zip" }
            }),
            new GroupDef("Git / 开发效率", new string[][] {
                new string[] { "GitUI", "终端 Git 客户端", "gitui-org/gitui" },
                new string[] { "Lazygit", "Git 终端界面", "jesseduffield/lazygit" },
                new string[] { "Delta", "Git diff 美化", "dandavison/delta" },
                new string[] { "GitHub CLI", "命令行管理 GitHub", "cli/cli" },
                new string[] { "Gitea", "自建 Git 服务", "go-gitea/gitea" },
                new string[] { "Forgejo", "Gitea 社区分支；源托管于 Codeberg", "https://codeberg.org/forgejo/forgejo" },
                new string[] { "Onefetch", "Git 仓库信息展示", "o2sh/onefetch" },
                new string[] { "Pre-commit", "Git 提交前自动检查", "pre-commit/pre-commit" },
                new string[] { "Commitizen", "规范 Git 提交", "commitizen-tools/commitizen" }
            }),
            new GroupDef("终端工具", new string[][] {
                new string[] { "Tabby", "SSH 和终端客户端", "Eugeny/tabby" },
                new string[] { "Alacritty", "GPU 加速终端", "alacritty/alacritty" },
                new string[] { "WezTerm", "高性能终端", "wezterm/wezterm" },
                new string[] { "Ghostty", "GPU 终端", "ghostty-org/ghostty" },
                new string[] { "Starship", "跨 Shell 提示符", "starship/starship" },
                new string[] { "Oh My Posh", "PowerShell 和 Bash 提示符", "JanDeDobbeleer/oh-my-posh" },
                new string[] { "zoxide", "智能目录跳转", "ajeetdsouza/zoxide" },
                new string[] { "eza", "ls 替代工具", "eza-community/eza" },
                new string[] { "bat", "带语法高亮的 cat 替代工具", "sharkdp/bat" },
                new string[] { "btop", "系统监控", "aristocratos/btop" },
                new string[] { "bottom", "Rust 系统监控", "ClementTsang/bottom" },
                new string[] { "procs", "ps 替代工具", "dalance/procs" },
                new string[] { "hyperfine", "命令性能测试", "sharkdp/hyperfine" },
                new string[] { "tldr", "简化命令手册", "tldr-pages/tldr" },
                new string[] { "atuin", "Shell 历史搜索", "atuinsh/atuin" }
            }),
            new GroupDef("API / 数据库开发", new string[][] {
                new string[] { "Bruno", "API 调试，Postman 替代工具", "usebruno/bruno" },
                new string[] { "Hoppscotch", "Web API 调试", "hoppscotch/hoppscotch" },
                new string[] { "Yaak", "API 客户端", "mountain-loop/yaak" },
                new string[] { "HTTPie", "命令行 HTTP 客户端", "httpie/cli" },
                new string[] { "Insomnia", "API 客户端", "Kong/insomnia" },
                new string[] { "DBeaver", "数据库图形客户端", "dbeaver/dbeaver" },
                new string[] { "Beekeeper Studio", "现代数据库客户端", "beekeeper-studio/beekeeper-studio" },
                new string[] { "CloudBeaver", "Web 数据库管理", "dbeaver/cloudbeaver" },
                new string[] { "Adminer", "单文件数据库管理", "vrana/adminer" },
                new string[] { "pgAdmin", "PostgreSQL 图形客户端", "pgadmin-org/pgadmin4" },
                new string[] { "DBX", "支持多种数据库的轻量管理客户端", "t8y2/dbx" }
            }),
            new GroupDef("Docker / 容器", new string[][] {
                new string[] { "Lazydocker", "Docker 终端界面", "jesseduffield/lazydocker" },
                new string[] { "Dive", "分析 Docker 镜像层", "wagoodman/dive" },
                new string[] { "ctop", "Docker 容器监控", "bcicen/ctop" },
                new string[] { "Dockge", "Docker Compose 管理", "louislam/dockge" },
                new string[] { "Portainer", "Docker Web 管理界面", "portainer/portainer" },
                new string[] { "Podman", "容器管理，Docker 替代工具", "containers/podman" },
                new string[] { "Distrobox", "容器化 Linux 开发环境", "89luca89/distrobox" },
                new string[] { "K9s", "Kubernetes 终端界面", "derailed/k9s" },
                new string[] { "Lens", "Kubernetes 图形界面", "lensapp/lens" },
                new string[] { "OpenTofu", "基础设施即代码，Terraform 替代工具", "opentofu/opentofu" }
            }),
            new GroupDef("服务器监控", new string[][] {
                new string[] { "Uptime Kuma", "服务存活监控", "louislam/uptime-kuma" },
                new string[] { "Beszel", "轻量服务器监控", "henrygd/beszel" },
                new string[] { "Netdata", "实时性能监控", "netdata/netdata" },
                new string[] { "Prometheus", "指标监控", "prometheus/prometheus" },
                new string[] { "Grafana", "指标可视化", "grafana/grafana" },
                new string[] { "VictoriaMetrics", "高性能时序数据库", "VictoriaMetrics/VictoriaMetrics" },
                new string[] { "Glances", "系统监控", "nicolargo/glances" },
                new string[] { "Dozzle", "Docker 日志 Web 查看", "amir20/dozzle" },
                new string[] { "Scrutiny", "硬盘 SMART 监控", "AnalogJ/scrutiny" }
            }),
            new GroupDef("自托管 / 私有服务", new string[][] {
                new string[] { "Immich", "自建照片管理服务", "immich-app/immich" },
                new string[] { "Nextcloud", "私有云盘", "nextcloud/server" },
                new string[] { "Seafile", "高性能私有网盘", "haiwen/seafile" },
                new string[] { "Paperless-ngx", "文件和 PDF 归档", "paperless-ngx/paperless-ngx" },
                new string[] { "Vaultwarden", "Bitwarden 轻量服务端", "dani-garcia/vaultwarden" },
                new string[] { "Linkwarden", "收藏夹管理", "linkwarden/linkwarden" },
                new string[] { "Wallabag", "稍后阅读", "wallabag/wallabag" },
                new string[] { "Memos", "私有笔记", "usememos/memos" },
                new string[] { "FreshRSS", "RSS 阅读器", "FreshRSS/FreshRSS" },
                new string[] { "Miniflux", "极简 RSS 阅读器", "miniflux/v2" },
                new string[] { "Homepage", "自建服务导航页", "gethomepage/homepage" },
                new string[] { "Homarr", "家庭实验室仪表盘", "homarr-labs/homarr" },
                new string[] { "Mealie", "菜谱管理", "mealie-recipes/mealie" },
                new string[] { "Home Assistant", "智能家居", "home-assistant/core" }
            }),
            new GroupDef("AI 工具", new string[][] {
                new string[] { "Open WebUI", "本地 AI Web 界面", "open-webui/open-webui" },
                new string[] { "Ollama", "本地运行大模型", "ollama/ollama" },
                new string[] { "llama.cpp", "CPU 和 GPU 本地大模型推理", "ggml-org/llama.cpp" },
                new string[] { "AnythingLLM", "本地知识库和 AI", "Mintplex-Labs/anything-llm" },
                new string[] { "Dify", "AI 工作流和 Agent 平台", "langgenius/dify" },
                new string[] { "Flowise", "可视化 LLM 工作流", "FlowiseAI/Flowise" },
                new string[] { "Langfuse", "LLM 调用监控", "langfuse/langfuse" },
                new string[] { "Continue", "IDE AI 编程助手", "continuedev/continue" },
                new string[] { "Aider", "命令行 AI 编程", "Aider-AI/aider" },
                new string[] { "Open Interpreter", "AI 控制本机", "OpenInterpreter/open-interpreter" },
                new string[] { "CC Switch", "Claude Code、Codex 等 AI 编程工具配置管理", "farion1231/cc-switch" }
            }),
            new GroupDef("密码 / 安全", new string[][] {
                new string[] { "KeePassXC", "本地密码管理器", "keepassxreboot/keepassxc" },
                new string[] { "Bitwarden", "密码管理客户端", "bitwarden/clients" },
                new string[] { "Vaultwarden", "Bitwarden 轻量服务端", "dani-garcia/vaultwarden" },
                new string[] { "Cryptomator", "云盘文件加密", "cryptomator/cryptomator" },
                new string[] { "VeraCrypt", "磁盘加密", "veracrypt/VeraCrypt" },
                new string[] { "Age", "文件加密", "FiloSottile/age" }
            })
        };

        public static List<string> GroupNames()
        {
            List<string> names = new List<string>(Groups.Length);
            for (int i = 0; i < Groups.Length; i++) names.Add(Groups[i].Category);
            return names;
        }

        public static List<CatalogEntry> CatalogEntries()
        {
            List<CatalogEntry> result = new List<CatalogEntry>();
            Dictionary<string, CatalogEntry> byAddress = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Groups.Length; i++)
            {
                GroupDef g = Groups[i];
                for (int j = 0; j < g.Rows.Length; j++)
                {
                    string name = g.Rows[j][0];
                    string desc = g.Rows[j][1];
                    string repo = g.Rows[j][2];
                    string address = (string.IsNullOrEmpty(repo) || repo.StartsWith("https://", StringComparison.Ordinal))
                        ? repo : ("https://github.com/" + repo);
                    string identity = !string.IsNullOrEmpty(address) ? address.ToLowerInvariant() : name.ToLowerInvariant();
                    CatalogEntry existing;
                    if (byAddress.TryGetValue(identity, out existing))
                    {
                        existing.Categories.Add(g.Category);
                        continue;
                    }
                    CatalogEntry entry = new CatalogEntry();
                    entry.Id = result.Count.ToString(CultureInfo.InvariantCulture);
                    entry.Name = name;
                    entry.Description = desc;
                    entry.Repository = address;
                    entry.Categories = new List<string> { g.Category };
                    byAddress[identity] = entry;
                    result.Add(entry);
                }
            }
            return result;
        }

        public static List<CatalogEntry> FilterEntries(List<CatalogEntry> entries, string category, string query)
        {
            string cat = string.IsNullOrEmpty(category) ? "全部" : category;
            string q = (query ?? "").Trim().ToLowerInvariant();
            List<CatalogEntry> result = new List<CatalogEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                CatalogEntry entry = entries[i];
                if (cat != "全部" && !entry.Categories.Contains(cat)) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    string haystack = (entry.Name + " " + entry.Description + " " + entry.Repository + " " + string.Join(" ", entry.Categories)).ToLowerInvariant();
                    if (!haystack.Contains(q)) continue;
                }
                result.Add(entry);
            }
            return result;
        }
    }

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

    public sealed class SoftwareJob
    {
        public string Page;
        public string RowId;
        public string Kind; // "check" or "download"
        public Action<Action<string, object>, DownloadControl> Task;
        public Action<SoftwareJob, string, object> Callback;
        public DownloadControl Control = new DownloadControl();
        public bool Started;
        public bool CancelRequested;

        public string Key
        {
            get { return Page + "\0" + RowId; }
        }
    }

    public sealed class SoftwareTasks
    {
        private sealed class QueuedEvent
        {
            public SoftwareJob Job;
            public string EventName;
            public object Value;
        }

        private readonly Dictionary<string, SoftwareJob> _jobs = new Dictionary<string, SoftwareJob>(StringComparer.Ordinal);
        private readonly Queue<SoftwareJob> _waitingCheck = new Queue<SoftwareJob>();
        private readonly Queue<SoftwareJob> _waitingDownload = new Queue<SoftwareJob>();
        private int _activeCheck = 0;
        private int _activeDownload = 0;
        private readonly int _checkLimit;
        private readonly ConcurrentQueue<QueuedEvent> _events = new ConcurrentQueue<QueuedEvent>();

        public SoftwareTasks(int checkWorkers)
        {
            _checkLimit = Math.Max(1, checkWorkers);
        }

        public SoftwareJob GetJob(string page, string rowId)
        {
            SoftwareJob job;
            return _jobs.TryGetValue(page + "\0" + rowId, out job) ? job : null;
        }

        public bool Contains(string page, string rowId)
        {
            return _jobs.ContainsKey(page + "\0" + rowId);
        }

        public bool Submit(string page, string rowId, string kind, Action<Action<string, object>, DownloadControl> task, Action<SoftwareJob, string, object> callback)
        {
            string key = page + "\0" + rowId;
            if (_jobs.ContainsKey(key)) return false;
            SoftwareJob job = new SoftwareJob();
            job.Page = page;
            job.RowId = rowId;
            job.Kind = kind;
            job.Task = task;
            job.Callback = callback;
            _jobs[key] = job;
            if (kind == "check") _waitingCheck.Enqueue(job);
            else _waitingDownload.Enqueue(job);
            callback(job, "queued", null);
            Start(kind);
            return true;
        }

        private void Start(string kind)
        {
            Queue<SoftwareJob> queue = kind == "check" ? _waitingCheck : _waitingDownload;
            int limit = kind == "check" ? _checkLimit : 1;
            while (queue.Count > 0 && (kind == "check" ? _activeCheck : _activeDownload) < limit)
            {
                SoftwareJob job = queue.Dequeue();
                if (job.Control.IsCancelled)
                {
                    _jobs.Remove(job.Key);
                    job.Control.Dispose();
                    continue;
                }
                job.Started = true;
                if (kind == "check") _activeCheck++;
                else _activeDownload++;
                job.Callback(job, "started", null);

                Thread t = new Thread(delegate()
                {
                    Action<string, object> emit = delegate(string ev, object val)
                    {
                        QueuedEvent qe = new QueuedEvent();
                        qe.Job = job;
                        qe.EventName = ev;
                        qe.Value = val;
                        _events.Enqueue(qe);
                    };
                    try
                    {
                        if (job.Kind == "download")
                            job.Control.TransferProgress = delegate(DownloadProgress progress) { emit("transfer_progress", progress); };
                        job.Task(emit, job.Control);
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
                        job.Control.Finish();
                        emit("done", null);
                    }
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        public void Drain()
        {
            QueuedEvent qe;
            while (_events.TryDequeue(out qe))
            {
                SoftwareJob current;
                if (!_jobs.TryGetValue(qe.Job.Key, out current) || !ReferenceEquals(current, qe.Job))
                {
                    continue;
                }
                if (qe.EventName == "done")
                {
                    _jobs.Remove(qe.Job.Key);
                    if (qe.Job.Kind == "check") _activeCheck--;
                    else _activeDownload--;
                    try
                    {
                        qe.Job.Callback(qe.Job, qe.EventName, qe.Value);
                    }
                    finally
                    {
                        try { qe.Job.Control.Dispose(); } catch { }
                        Start(qe.Job.Kind);
                    }
                }
                else if (qe.EventName == "error" || qe.EventName == "cancelled" || qe.EventName == "downloaded" || qe.EventName == "installed" || !qe.Job.Control.IsCancelled)
                {
                    qe.Job.Callback(qe.Job, qe.EventName, qe.Value);
                }
            }
        }

        public bool CancelPage(string page)
        {
            bool accepted = true;
            List<SoftwareJob> snapshot = new List<SoftwareJob>(_jobs.Values);
            for (int i = 0; i < snapshot.Count; i++)
            {
                SoftwareJob job = snapshot[i];
                if (job.Page != page) continue;
                job.CancelRequested = true;
                if (!job.Started)
                {
                    RemoveFromQueue(job.Kind == "check" ? _waitingCheck : _waitingDownload, job);
                    _jobs.Remove(job.Key);
                    job.Control.RequestCancel();
                    job.Control.Finish();
                    try
                    {
                        job.Callback(job, "cancelled", "排队任务已取消。");
                        job.Callback(job, "done", null);
                    }
                    finally
                    {
                        try { job.Control.Dispose(); } catch { }
                    }
                }
                else if (!job.Control.RequestCancel())
                {
                    accepted = false;
                }
            }
            return accepted;
        }

        private static void RemoveFromQueue(Queue<SoftwareJob> queue, SoftwareJob target)
        {
            int count = queue.Count;
            for (int i = 0; i < count; i++)
            {
                SoftwareJob item = queue.Dequeue();
                if (!ReferenceEquals(item, target)) queue.Enqueue(item);
            }
        }

        public bool HasPage(string page, string kind)
        {
            foreach (SoftwareJob job in _jobs.Values)
            {
                if (job.Page == page && (kind == null || job.Kind == kind)) return true;
            }
            return false;
        }
    }
}
