using System;
using System.Collections.Generic;
using System.Globalization;

namespace CpaManager
{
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
                new string[] { "FlClash", "基于 ClashMeta 的跨平台代理客户端", "concord-net/FlClash" },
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
}
