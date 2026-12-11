using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CpaManager
{
    public sealed class ProjectReleaseInfo
    {
        public string Tag;
        public string PackageUrl;
        public string ChecksumUrl;
    }

    public sealed class ProjectBackendConfig
    {
        public string Key;
        public string DisplayName;
        public string Executable;
        public string Repo;
        public string UserAgent;
        public string ConfigFilename;
        public int DefaultPort;
        public HashSet<string> ProtectedFiles;
    }

    public static class ProjectBackends
    {
        public static readonly ProjectBackendConfig Cli = new ProjectBackendConfig
        {
            Key = "cli",
            DisplayName = "CLIProxyAPI",
            Executable = "cli-proxy-api.exe",
            Repo = "https://github.com/router-for-me/CLIProxyAPI",
            UserAgent = "CLIProxyAPI-Updater/1.0",
            ConfigFilename = "config.yaml",
            DefaultPort = 8317,
            ProtectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "config.yaml", "update.py", "update.ps1", "update.bat",
                "start.bat", "stop.bat", "restart.bat", "update.lock", "update-settings.json",
                "cliproxyapi-manager.exe", "update-daily-check.json", "manager-service.log"
            }
        };

        public static readonly ProjectBackendConfig Plus = new ProjectBackendConfig
        {
            Key = "plus",
            DisplayName = "CPA-Manager-Plus",
            Executable = "cpa-manager-plus.exe",
            Repo = "https://github.com/cpamp-hq/cpamp",
            UserAgent = "CPA-Manager-Plus-Updater/1.0",
            ConfigFilename = "config.json",
            DefaultPort = 18317,
            ProtectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "config.json", "update.py", "update.ps1", "update.bat",
                "start.bat", "stop.bat", "restart.bat", "update.lock", "update-settings.json",
                "cpa-manager-plus-updater.exe", "update-daily-check.json", "manager-service.log",
                "manager-admin-key.dpapi"
            }
        };

        public static ProjectBackendConfig ForKey(string key)
        {
            return key == "plus" ? Plus : Cli;
        }

        public static string LocalVersion(ProjectBackendConfig cfg, string root)
        {
            string exe = Path.Combine(root, cfg.Executable);
            if (!File.Exists(exe)) return null;
            try
            {
                string stdout;
                string stderr;
                bool timedOut;
                int exitCode = ProcessRunner.Run(exe, cfg.Key == "cli" ? "--help" : "--version", root, 10000, Encoding.UTF8, out stdout, out stderr, out timedOut);
                if (timedOut) return null;
                if (cfg.Key == "cli")
                {
                    Match m = Regex.Match((stdout ?? "") + "\n" + (stderr ?? ""), @"CLIProxyAPI Version:\s*([^,\s]+)");
                    if (m.Success && VersionUtil.ParseSemVer(m.Groups[1].Value) != null)
                    {
                        return m.Groups[1].Value;
                    }
                    return null;
                }
                else
                {
                    string ver = (stdout ?? "").Trim();
                    if (exitCode == 0 && VersionUtil.ParseSemVer(ver) != null) return ver;
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        public static string ResolveEffectiveRepo(string configuredRepo, string finalUrl)
        {
            string redirected = RepositoryUtil.TryExtractGitHubRepo(finalUrl);
            return !string.IsNullOrEmpty(redirected) ? redirected : configuredRepo;
        }

        public static ProjectReleaseInfo LatestRelease(ProjectBackendConfig cfg, NetworkRoute route, bool includePrerelease)
        {
            string endpoint = cfg.Repo + (includePrerelease ? "/releases" : "/releases/latest");
            string finalUrl;
            string page = HttpEngine.ReadReleaseText(endpoint, route, cfg.UserAgent, out finalUrl);
            string effectiveRepo = ResolveEffectiveRepo(cfg.Repo, finalUrl);
            string ownerRepo = effectiveRepo.Substring("https://github.com/".Length);
            MatchCollection matches = Regex.Matches(page, @"/" + Regex.Escape(ownerRepo) + @"/releases/expanded_assets/([^""\s<>]+)", RegexOptions.IgnoreCase);
            List<string> validTags = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < matches.Count; i++)
            {
                string t = matches[i].Groups[1].Value;
                if (seen.Add(t) && VersionUtil.ParseSemVer(t) != null) validTags.Add(t);
            }
            if (includePrerelease)
            {
                validTags.Sort(delegate(string a, string b)
                {
                    return VersionUtil.ParseSemVer(b).CompareTo(VersionUtil.ParseSemVer(a));
                });
            }
            if (validTags.Count == 0)
            {
                if (includePrerelease) return LatestRelease(cfg, route, false);
                throw new InvalidOperationException("无法从 GitHub 发布页面识别最新版。");
            }

            string winArch = RuntimeInfo.WindowsArchitecture();
            string pkgArch = (cfg.Key == "cli" && winArch == "arm64") ? "aarch64" : winArch;
            string pkgPattern = (cfg.Key == "cli")
                ? string.Format(CultureInfo.InvariantCulture, @"/CLIProxyAPI_[^/]+_windows_{0}\.zip$", Regex.Escape(pkgArch))
                : string.Format(CultureInfo.InvariantCulture, @"/cpa-manager-plus_v[^/]+_windows_{0}\.zip$", Regex.Escape(pkgArch));

            string lastTag = validTags[0];
            int lastPkgCount = 0;
            int lastSumCount = 0;

            for (int i = 0; i < validTags.Count; i++)
            {
                string tag = validTags[i];
                lastTag = tag;
                string assetsFinalUrl;
                string assetsHtml = HttpEngine.ReadReleaseText(effectiveRepo + "/releases/expanded_assets/" + Uri.EscapeDataString(tag), route, cfg.UserAgent, out assetsFinalUrl);
                string assetRepo = ResolveEffectiveRepo(effectiveRepo, assetsFinalUrl);
                string assetOwnerRepo = assetRepo.Substring("https://github.com/".Length);
                string prefix = "/" + assetOwnerRepo + "/releases/download/" + tag + "/";
                MatchCollection hrefs = Regex.Matches(assetsHtml, @"href=""(/" + Regex.Escape(assetOwnerRepo) + @"/releases/download/[^""<>]+)""", RegexOptions.IgnoreCase);
                HashSet<string> links = new HashSet<string>(StringComparer.Ordinal);
                for (int j = 0; j < hrefs.Count; j++)
                {
                    string link = WebUtility.HtmlDecode(hrefs[j].Groups[1].Value);
                    if (link.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) links.Add(link);
                }
                List<string> packages = new List<string>();
                List<string> sums = new List<string>();
                foreach (string link in links)
                {
                    if (Regex.IsMatch(link, pkgPattern)) packages.Add(link);
                    if (link.EndsWith("/checksums.txt", StringComparison.Ordinal)) sums.Add(link);
                }
                lastPkgCount = packages.Count;
                lastSumCount = sums.Count;
                if (packages.Count == 1 && sums.Count == 1)
                {
                    ProjectReleaseInfo info = new ProjectReleaseInfo();
                    info.Tag = tag;
                    info.PackageUrl = "https://github.com" + packages[0];
                    info.ChecksumUrl = "https://github.com" + sums[0];
                    return info;
                }
            }

            if (includePrerelease) return LatestRelease(cfg, route, false);
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "发布版本 {0} 的附件不完整或不唯一：找到 {1} 个 Windows {2} ZIP 包、{3} 个 checksums.txt。",
                lastTag, lastPkgCount, pkgArch, lastSumCount));
        }

        public static string ExtractPackage(ProjectBackendConfig cfg, string archivePath, string stageDir)
        {
            ZipExtractHelper.ExtractZip(archivePath, stageDir, 20000, 2L * 1024L * 1024L * 1024L);
            string[] exes = Directory.GetFiles(stageDir, cfg.Executable, SearchOption.AllDirectories);
            if (exes.Length != 1)
            {
                throw new InvalidOperationException("安装包中找不到唯一的 " + cfg.Executable + "。");
            }
            return Path.GetDirectoryName(exes[0]);
        }

        public static List<DiscoveredServer> RunningServers(ProjectBackendConfig cfg, string root)
        {
            return ProcessServiceHelper.DiscoverServers(root, cfg.Executable, cfg.Key == "plus");
        }

        public static void StopServer(ProjectBackendConfig cfg, string root, DiscoveredServer server)
        {
            string expectedExe = Path.GetFullPath(Path.Combine(root, cfg.Executable));
            try
            {
                using (Process p = Process.GetProcessById(server.ProcessId))
                {
                    string actual = ProcessServiceHelper.TryGetProcessImagePath(p.Id);
                    if (!string.IsNullOrEmpty(actual) && string.Equals(Path.GetFullPath(actual), expectedExe, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        if (!p.WaitForExit(30000))
                        {
                            throw new InvalidOperationException("程序管理失败：Stop timed out");
                        }
                    }
                }
            }
            catch (ArgumentException)
            {
                // Already exited
            }
        }

        public static void ServerEndpoint(ProjectBackendConfig cfg, string root, DiscoveredServer server, out string host, out int port)
        {
            if (cfg.Key == "cli")
            {
                string configPath = Path.Combine(root, "config.yaml");
                string cmd = server != null ? server.CommandLine : null;
                if (!string.IsNullOrEmpty(cmd))
                {
                    string[] args = RuntimeInfo.CommandLineToArgs(cmd);
                    for (int i = 0; i < args.Length; i++)
                    {
                        string arg = args[i];
                        if ((arg == "--config" || arg == "-config") && i + 1 < args.Length)
                        {
                            configPath = args[i + 1];
                        }
                        else if (arg.StartsWith("--config=", StringComparison.Ordinal))
                        {
                            configPath = arg.Substring("--config=".Length);
                        }
                        else if (arg.StartsWith("-config=", StringComparison.Ordinal))
                        {
                            configPath = arg.Substring("-config=".Length);
                        }
                    }
                    if (!Path.IsPathRooted(configPath)) configPath = Path.Combine(root, configPath);
                }
                try
                {
                    string yamlText = File.ReadAllText(configPath, Encoding.UTF8);
                    JsonUtil.ParseSimpleCliYaml(yamlText, out host, out port);
                    return;
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "无法读取服务配置：{0}（{1}）", configPath, ex.GetType().Name));
                }
            }
            else
            {
                Dictionary<string, string> env = (server != null && server.Environment != null) ? server.Environment : null;
                string cfgEnv = (env != null && env.ContainsKey("CPA_MANAGER_CONFIG")) ? (env["CPA_MANAGER_CONFIG"] ?? "").Trim() : "";
                string configPath = !string.IsNullOrEmpty(cfgEnv) ? cfgEnv : Path.Combine(root, "config.json");
                if (!Path.IsPathRooted(configPath)) configPath = Path.Combine(root, configPath);
                Dictionary<string, object> data;
                try
                {
                    data = File.Exists(configPath) ? JsonUtil.ParseDict(File.ReadAllText(configPath, Encoding.UTF8)) : new Dictionary<string, object>(StringComparer.Ordinal);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "无法读取服务配置：{0}（{1}）", configPath, ex.GetType().Name));
                }
                string httpEnv = (env != null && env.ContainsKey("HTTP_ADDR")) ? (env["HTTP_ADDR"] ?? "").Trim() : "";
                object addrObj;
                string addrFromJson = null;
                if (data.TryGetValue("httpAddr", out addrObj) && addrObj != null)
                {
                    if (!(addrObj is string)) throw new InvalidOperationException("config.json 中的 httpAddr 必须是地址字符串。");
                    addrFromJson = (string)addrObj;
                }
                string address = !string.IsNullOrEmpty(httpEnv) ? httpEnv : (!string.IsNullOrEmpty(addrFromJson) ? addrFromJson : "0.0.0.0:18317");
                int colon = address.LastIndexOf(':');
                int parsedPort;
                if (colon < 0 || !int.TryParse(address.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedPort) || parsedPort < 1 || parsedPort > 65535)
                {
                    throw new InvalidOperationException("httpAddr 格式不正确，例如 0.0.0.0:18317。");
                }
                string h = address.Substring(0, colon);
                if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal))
                {
                    h = h.Substring(1, h.Length - 2);
                }
                else if (h.Contains(":"))
                {
                    throw new InvalidOperationException("IPv6 地址需要方括号，例如 [::]:18317。");
                }
                host = h;
                port = parsedPort;
            }
        }

        public static void ServerStatus(ProjectBackendConfig cfg, string root, List<DiscoveredServer> servers, out bool running, out string text)
        {
            List<TcpListenerInfo> listeners = ProcessServiceHelper.ListeningSockets();
            if (servers == null || servers.Count == 0)
            {
                bool occupied = false;
                int port = 0;
                try
                {
                    string h;
                    ServerEndpoint(cfg, root, null, out h, out port);
                    for (int i = 0; i < listeners.Count; i++)
                    {
                        if (listeners[i].Port == port)
                        {
                            occupied = true;
                            break;
                        }
                    }
                }
                catch { occupied = false; }
                running = false;
                text = "未运行" + (occupied ? string.Format(CultureInfo.InvariantCulture, "（端口 {0} 被其他进程占用）", port) : "");
                return;
            }
            for (int i = 0; i < servers.Count; i++)
            {
                try
                {
                    string host;
                    int port;
                    ServerEndpoint(cfg, root, servers[i], out host, out port);
                    if (ProcessServiceHelper.ProcessListens(servers[i].ProcessId, host, port, listeners))
                    {
                        running = true;
                        text = string.Format(CultureInfo.InvariantCulture, "运行中（PID {0}，端口 {1}）", servers[i].ProcessId, port);
                        return;
                    }
                }
                catch { }
            }
            running = true;
            text = "异常：进程存在，但未监听配置端口";
        }

        private static string QuoteArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return arg;
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static void RestartServer(ProjectBackendConfig cfg, string root, DiscoveredServer server, int startupTimeoutSeconds)
        {
            string host;
            int port;
            ServerEndpoint(cfg, root, server, out host, out port);
            ProcessServiceHelper.EnsurePortAvailable(host, port, cfg.ConfigFilename);

            string exePath = Path.Combine(root, cfg.Executable);
            string args = "";
            if (server != null && !string.IsNullOrEmpty(server.CommandLine))
            {
                string[] parsed = RuntimeInfo.CommandLineToArgs(server.CommandLine);
                if (parsed.Length > 1)
                {
                    List<string> rest = new List<string>(parsed.Length - 1);
                    for (int i = 1; i < parsed.Length; i++) rest.Add(QuoteArg(parsed[i]));
                    args = string.Join(" ", rest);
                }
            }
            else if (cfg.Key == "cli")
            {
                args = "--config config.yaml";
            }

            string logPath = Path.Combine(root, "manager-service.log");
            ProcessStartInfo psi = new ProcessStartInfo(exePath, args);
            psi.WorkingDirectory = root;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (cfg.Key == "plus" && server != null && server.Environment != null && server.Environment.Count > 0)
            {
                psi.EnvironmentVariables.Clear();
                foreach (KeyValuePair<string, string> kv in server.Environment)
                {
                    psi.EnvironmentVariables[kv.Key] = kv.Value;
                }
            }

            FileStream logStream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            Process proc = null;
            try
            {
                proc = Process.Start(psi);
                object logLock = new object();
                Thread tOut = PumpStream(proc.StandardOutput.BaseStream, logStream, logLock);
                Thread tErr = PumpStream(proc.StandardError.BaseStream, logStream, logLock);

                Stopwatch sw = Stopwatch.StartNew();
                double? readySince = null;
                while (sw.Elapsed.TotalSeconds < startupTimeoutSeconds)
                {
                    if (proc.HasExited)
                    {
                        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "程序启动失败，退出码 {0}。日志：{1}", proc.ExitCode, logPath));
                    }
                    if (ProcessServiceHelper.ProcessListens(proc.Id, host, port, ProcessServiceHelper.ListeningSockets()))
                    {
                        if (!readySince.HasValue) readySince = sw.Elapsed.TotalSeconds;
                        if (sw.Elapsed.TotalSeconds - readySince.Value >= 1.0)
                        {
                            // Detach pumping threads cleanly; keep log stream open until child exits
                            Thread closer = new Thread(delegate()
                            {
                                try { tOut.Join(); } catch { }
                                try { tErr.Join(); } catch { }
                                try { logStream.Dispose(); } catch { }
                                try { proc.Dispose(); } catch { }
                            });
                            closer.IsBackground = true;
                            closer.Start();
                            return;
                        }
                    }
                    else
                    {
                        readySince = null;
                    }
                    Thread.Sleep(250);
                }
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "启动失败：{0} 秒内未确认进程 PID {1} 监听端口 {2}。日志：{3}", startupTimeoutSeconds, proc.Id, port, logPath));
            }
            catch
            {
                if (proc != null)
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill();
                            proc.WaitForExit(5000);
                        }
                    }
                    catch { }
                    try { proc.Dispose(); } catch { }
                }
                try { logStream.Dispose(); } catch { }
                throw;
            }
        }

        private static Thread PumpStream(Stream src, FileStream dst, object dstLock)
        {
            Thread t = new Thread(delegate()
            {
                byte[] buf = new byte[4096];
                try
                {
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        lock (dstLock)
                        {
                            try
                            {
                                dst.Write(buf, 0, read);
                                dst.Flush();
                            }
                            catch { break; }
                        }
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
            return t;
        }

        public static void ControlServer(ProjectBackendConfig cfg, string action, Action<double?, string> report, string root)
        {
            if (action != "start" && action != "stop" && action != "restart")
            {
                throw new ArgumentException("未知的程序操作。");
            }
            using (new UpdateLock(root))
            {
                List<DiscoveredServer> servers = RunningServers(cfg, root);
                if (action == "start" && servers.Count > 0)
                {
                    bool r;
                    string state;
                    ServerStatus(cfg, root, servers, out r, out state);
                    if (state.StartsWith("异常", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(state + "。请停止异常进程后重新启动，并检查端口和日志。");
                    }
                    if (report != null) report(100, "程序已在运行，无需重复启动。");
                    return;
                }
                if (action == "start" || action == "restart")
                {
                    if (!File.Exists(Path.Combine(root, cfg.Executable)))
                    {
                        throw new InvalidOperationException("找不到 " + cfg.Executable + "，请先更新安装。");
                    }
                    if (cfg.Key == "cli" && !File.Exists(Path.Combine(root, "config.yaml")))
                    {
                        throw new InvalidOperationException("找不到 config.yaml，请先配置服务。");
                    }
                }
                if (action == "stop" || action == "restart")
                {
                    for (int i = 0; i < servers.Count; i++)
                    {
                        if (report != null) report(null, "正在停止当前目录的程序…");
                        StopServer(cfg, root, servers[i]);
                    }
                    if (action == "stop")
                    {
                        if (report != null) report(100, servers.Count > 0 ? "程序已停止。" : "程序当前未运行。");
                        return;
                    }
                }
                if (report != null) report(null, "正在启动程序…");
                DiscoveredServer seed = (cfg.Key == "plus" && action == "restart" && servers.Count > 0) ? servers[0] : null;
                RestartServer(cfg, root, seed, 20);
                if (report != null) report(100, action == "restart" ? "程序已重启。" : "程序已启动，可关闭本工具。");
            }
        }

        public static void InitializeConfig(ProjectBackendConfig cfg, string root)
        {
            string cfgPath = Path.Combine(root, cfg.ConfigFilename);
            if (File.Exists(cfgPath)) return;
            if (cfg.Key == "cli")
            {
                byte[] tokenBytes = new byte[32];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(tokenBytes);
                }
                string token = Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                File.WriteAllText(cfgPath, JsonUtil.BuildDefaultCliYaml(token), new UTF8Encoding(false));
            }
            else
            {
                Dictionary<string, object> data = new Dictionary<string, object>(StringComparer.Ordinal);
                data["httpAddr"] = "127.0.0.1:18317";
                data["dataDir"] = "./data";
                File.WriteAllText(cfgPath, JsonUtil.Stringify(data, true), new UTF8Encoding(false));
            }
        }

        public static string Install(ProjectBackendConfig cfg, string stage, string root, Action<double?, string> report)
        {
            string[] allFiles = Directory.GetFiles(stage, "*", SearchOption.AllDirectories);
            List<string> relFiles = new List<string>();
            string fullStage = Path.GetFullPath(stage).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string resolvedStage = FileSafety.GetFinalPath(stage).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (int i = 0; i < allFiles.Length; i++)
            {
                string f = Path.GetFullPath(allFiles[i]);
                string rel;
                if (f.StartsWith(fullStage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    rel = f.Substring(fullStage.Length + 1).Replace('\\', '/');
                }
                else if (f.StartsWith(resolvedStage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    rel = f.Substring(resolvedStage.Length + 1).Replace('\\', '/');
                }
                else
                {
                    continue;
                }
                string lower = rel.ToLowerInvariant();
                if (cfg.ProtectedFiles.Contains(lower)) continue;
                int slash = lower.IndexOf('/');
                string top = slash >= 0 ? lower.Substring(0, slash) : lower;
                bool allowed = false;
                if (cfg.Key == "cli")
                {
                    allowed = top == "docs" || top == "static" ||
                              lower == "cli-proxy-api.exe" || lower == "config.example.yaml" ||
                              lower == "readme.md" || lower == "readme_cn.md" || lower == "license";
                }
                else
                {
                    allowed = top == "docs" ||
                              lower == "cpa-manager-plus.exe" || lower == "cpa-manager-plusctl.ps1" ||
                              lower == "readme.md" || lower == "readme_cn.md" || lower == "license";
                }
                if (allowed) relFiles.Add(rel);
            }

            string resolvedRoot = FileSafety.GetFinalPath(root);
            for (int i = 0; i < relFiles.Count; i++)
            {
                string target = FileSafety.RelativeToFullPath(root, relFiles[i]);
                if (!FileSafety.IsWithinRoot(resolvedRoot, FileSafety.GetFinalPath(target)) ||
                    FileSafety.HasReparsePointBetween(resolvedRoot, target))
                {
                    throw new InvalidOperationException("目标文件指向更新目录之外：" + relFiles[i]);
                }
            }

            string backup = Path.Combine(root, ".update-backups",
                DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(backup);
            if (report != null) report(80, "正在备份旧文件…");

            List<string> toBackup = new List<string>(relFiles);
            toBackup.Add(cfg.ConfigFilename);
            for (int i = 0; i < toBackup.Count; i++)
            {
                string rel = toBackup[i];
                string source = FileSafety.RelativeToFullPath(root, rel);
                if (File.Exists(source))
                {
                    string target = FileSafety.RelativeToFullPath(backup, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(source, target, true);
                }
            }
            if (report != null) report(84, "备份位置：" + backup);

            List<DiscoveredServer> stopped = new List<DiscoveredServer>();
            List<string> changed = new List<string>();
            try
            {
                List<DiscoveredServer> running = RunningServers(cfg, root);
                for (int i = 0; i < running.Count; i++)
                {
                    if (report != null) report(85, "正在停止当前目录的程序…");
                    StopServer(cfg, root, running[i]);
                    stopped.Add(running[i]);
                }
                for (int i = 0; i < relFiles.Count; i++)
                {
                    string rel = relFiles[i];
                    string target = FileSafety.RelativeToFullPath(root, rel);
                    string targetDir = Path.GetDirectoryName(target);
                    Directory.CreateDirectory(targetDir);
                    changed.Add(rel);
                    string tmpTarget = Path.Combine(targetDir, ".tmp-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        File.Copy(FileSafety.RelativeToFullPath(stage, rel), tmpTarget, true);
                        FileSafety.AtomicReplace(tmpTarget, target, 4);
                    }
                    finally
                    {
                        try { if (File.Exists(tmpTarget)) File.Delete(tmpTarget); } catch { }
                    }
                    if (report != null) report(86.0 + 10.0 * (i + 1) / Math.Max(1, relFiles.Count), "正在安装：" + rel.Replace('/', Path.DirectorySeparatorChar));
                }
                if (!File.Exists(Path.Combine(root, cfg.ConfigFilename)))
                {
                    changed.Add(cfg.ConfigFilename);
                    InitializeConfig(cfg, root);
                    if (report != null) report(97, "首次安装配置已创建，仅监听本机。");
                }
            }
            catch (Exception failure)
            {
                List<string> errors = new List<string>();
                for (int i = changed.Count - 1; i >= 0; i--)
                {
                    string rel = changed[i];
                    try
                    {
                        string bakFile = FileSafety.RelativeToFullPath(backup, rel);
                        string dstFile = FileSafety.RelativeToFullPath(root, rel);
                        if (File.Exists(bakFile)) File.Copy(bakFile, dstFile, true);
                        else if (File.Exists(dstFile)) File.Delete(dstFile);
                    }
                    catch (Exception ex) { errors.Add(ex.Message); }
                }
                if (errors.Count == 0)
                {
                    for (int i = 0; i < stopped.Count; i++)
                    {
                        try { RestartServer(cfg, root, stopped[i], 20); }
                        catch (Exception ex) { errors.Add(ex.Message); }
                    }
                }
                string detail = errors.Count == 0 ? "；已恢复旧文件。" : ("；恢复或重启失败：" + string.Join("; ", errors));
                throw new InvalidOperationException(failure.Message + detail + "\n备份目录：" + backup, failure);
            }

            for (int i = 0; i < stopped.Count; i++)
            {
                if (report != null) report(98, "正在重启程序…");
                try
                {
                    RestartServer(cfg, root, stopped[i], 20);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "文件已更新，但自动重启失败：{0}\n备份目录：{1}", ex.Message, backup), ex);
                }
            }
            return backup;
        }

        public static string Update(ProjectBackendConfig cfg, NetworkRoute route, Action<double?, string> report, bool checkOnly, string root, Action<string, string> versionsCallback, bool includePrerelease, int workers)
        {
            return Update(cfg, route, report, checkOnly, root, versionsCallback, includePrerelease, workers, null);
        }

        public static string Update(ProjectBackendConfig cfg, NetworkRoute route, Action<double?, string> report, bool checkOnly, string root, Action<string, string> versionsCallback, bool includePrerelease, int workers, DownloadControl control)
        {
            if (control != null) control.CheckCancel();
            string local = LocalVersion(cfg, root);
            if (report != null) report(null, "本地版本：" + (local ?? "未安装或无法识别"));
            if (versionsCallback != null) versionsCallback(local, null);
            if (report != null) report(null, "正在检查 GitHub 最新版本…");

            if (control != null) control.CheckCancel();
            ProjectReleaseInfo rel = GitHubMirrorUtil.DownloadFallback<ProjectReleaseInfo>(route, report, delegate(NetworkRoute activeRoute)
            {
                if (control != null) control.CheckCancel();
                return LatestRelease(cfg, activeRoute, includePrerelease);
            });
            if (versionsCallback != null) versionsCallback(local, rel.Tag);
            if (report != null) report(5, "最新版：" + rel.Tag);

            string exePath = Path.Combine(root, cfg.Executable);
            if (VersionUtil.AlreadyCurrent(local, rel.Tag) && RuntimeInfo.ArchitectureCompatible(exePath))
            {
                if (report != null)
                {
                    report(100, string.Format(CultureInfo.InvariantCulture, "无需更新：本地 {0} 已是最新版或高于发布版 {1}，已跳过下载和安装。", local, rel.Tag));
                }
                return rel.Tag;
            }
            if (checkOnly)
            {
                if (report != null)
                {
                    report(100, string.Format(CultureInfo.InvariantCulture, "检测完成：本地 {0}，最新版 {1}。", local ?? "未知", rel.Tag) + (local != null ? "可更新。" : "可安装最新版。"));
                }
                return rel.Tag;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), cfg.DisplayName + "-update-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            try
            {
                using (new UpdateLock(root))
                {
                    if (control != null) control.CheckCancel();
                    local = LocalVersion(cfg, root);
                    if (VersionUtil.AlreadyCurrent(local, rel.Tag) && RuntimeInfo.ArchitectureCompatible(exePath))
                    {
                        if (versionsCallback != null) versionsCallback(local, rel.Tag);
                        if (report != null) report(100, string.Format(CultureInfo.InvariantCulture, "无需更新：本地已是 {0}，已跳过下载和安装。", local));
                        return rel.Tag;
                    }
                    string archive = Path.Combine(tempDir, "package.zip");
                    GitHubMirrorUtil.DownloadFallback<bool>(route, report, delegate(NetworkRoute activeRoute)
                    {
                        if (control != null) control.CheckCancel();
                        string sums = HttpEngine.ReadText(rel.ChecksumUrl, activeRoute, cfg.UserAgent, control);
                        if (control != null) control.CheckCancel();
                        int lastSlash = rel.PackageUrl.LastIndexOf('/');
                        string name = lastSlash >= 0 ? rel.PackageUrl.Substring(lastSlash + 1) : rel.PackageUrl;
                        Match m = Regex.Match(sums, @"^([a-fA-F0-9]{64})\s+\*?(?:\./)?" + Regex.Escape(name) + @"\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                        if (!m.Success) throw new InvalidOperationException("校验文件中找不到安装包的 SHA256。");
                        string expected = m.Groups[1].Value.ToLowerInvariant();
                        if (report != null) report(null, string.Format(CultureInfo.InvariantCulture, "准备下载：{0} | 发布版本={1}", name, rel.Tag));
                        string actual = DownloadEngine.Fetch(rel.PackageUrl, archive, report, activeRoute, control, null, expected, workers);
                        if (control != null) control.CheckCancel();
                        if (report != null) report(72, "正在校验 SHA256…");
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            DownloadEngine.Discard(rel.PackageUrl, expected, null);
                            throw new InvalidOperationException("SHA256 校验失败，本地程序尚未修改。");
                        }
                        return true;
                    });
                    if (report != null) report(75, "正在解压安装包…");
                    string stage = ExtractPackage(cfg, archive, Path.Combine(tempDir, "extracted"));
                    if (control != null) control.BeginCommit();
                    string backup = Install(cfg, stage, root, report);
                    if (control != null) control.Finish();
                    if (versionsCallback != null) versionsCallback(LocalVersion(cfg, root), rel.Tag);
                    if (report != null) report(100, string.Format(CultureInfo.InvariantCulture, "更新完成：{0}；配置已保留。备份：{1}", rel.Tag, backup));
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
            return rel.Tag;
        }

        // CPA-Manager-Plus Admin Key DPAPI persistence & reset
        public static void SaveAdminKey(string root, string key)
        {
            string trimmed = (key ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) throw new ArgumentException("登录 Key 不能为空或包含空白字符。");
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i])) throw new ArgumentException("登录 Key 不能为空或包含空白字符。");
            }
            string path = Path.Combine(root, "manager-admin-key.dpapi");
            byte[] encrypted = DpapiHelper.Protect(Encoding.UTF8.GetBytes(trimmed));
            FileSafety.AtomicWriteBytes(path, encrypted);
        }

        private static string ResolvePlusDbPath(string resolvedRoot, List<DiscoveredServer> runningServers)
        {
            string configPath = Path.Combine(resolvedRoot, "config.json");
            if (runningServers != null)
            {
                for (int i = 0; i < runningServers.Count; i++)
                {
                    Dictionary<string, string> env = runningServers[i].Environment;
                    if (env != null && env.ContainsKey("CPA_MANAGER_CONFIG"))
                    {
                        string envCfg = (env["CPA_MANAGER_CONFIG"] ?? "").Trim();
                        if (!string.IsNullOrEmpty(envCfg))
                        {
                            configPath = Path.IsPathRooted(envCfg) ? envCfg : Path.Combine(resolvedRoot, envCfg);
                            break;
                        }
                    }
                }
            }
            string dataDir = "";
            if (File.Exists(configPath))
            {
                try
                {
                    Dictionary<string, object> cfgData = JsonUtil.ParseDict(File.ReadAllText(configPath, Encoding.UTF8));
                    dataDir = JsonUtil.GetString(cfgData, "dataDir", "").Trim();
                }
                catch { }
            }
            string resolvedDataDir = !string.IsNullOrEmpty(dataDir)
                ? (Path.IsPathRooted(dataDir) ? dataDir : Path.Combine(resolvedRoot, dataDir))
                : Path.Combine(resolvedRoot, "data");
            return Path.Combine(resolvedDataDir, "usage.sqlite");
        }

        public static string ResetAdminKey(string root, Action<double?, string> report)
        {
            string resolvedRoot = Path.GetFullPath(root);
            string binary = Path.Combine(resolvedRoot, Plus.Executable);
            if (!File.Exists(binary))
            {
                throw new InvalidOperationException("找不到 cpa-manager-plus.exe，请先安装或检查解压目录。");
            }
            using (new UpdateLock(resolvedRoot))
            {
                List<DiscoveredServer> stopped = new List<DiscoveredServer>();
                bool resetSucceeded = false;
                try
                {
                    List<DiscoveredServer> running = RunningServers(Plus, resolvedRoot);
                    string dbPath = ResolvePlusDbPath(resolvedRoot, running);
                    for (int i = 0; i < running.Count; i++)
                    {
                        if (report != null) report(null, "正在停止当前目录的服务以重置密码…");
                        StopServer(Plus, resolvedRoot, running[i]);
                        stopped.Add(running[i]);
                    }
                    string stdout;
                    string stderr;
                    bool timedOut;
                    int exitCode = ProcessRunner.Run(binary, "reset-admin-key --db-path " + QuoteArg(dbPath), resolvedRoot, 60000, Encoding.UTF8, out stdout, out stderr, out timedOut);
                    if (timedOut)
                    {
                        throw new InvalidOperationException("重置管理员 Key 超时。");
                    }
                    string combined = ((stdout ?? "") + "\n" + (stderr ?? "")).Trim();
                    if (exitCode != 0)
                    {
                        string detail = Regex.Replace(combined, @"(New admin key:\s*)\S+", "$1***");
                        throw new InvalidOperationException("重置管理员 Key 失败：" + (!string.IsNullOrEmpty(detail) ? detail : ("命令退出码 " + exitCode)));
                    }
                    Match m = Regex.Match(combined, @"New admin key:\s*(\S+)");
                    if (!m.Success)
                    {
                        throw new InvalidOperationException("重置命令已完成，但未能从输出中解析出新 Key。");
                    }
                    string newKey = m.Groups[1].Value;
                    SaveAdminKey(resolvedRoot, newKey);
                    resetSucceeded = true;
                    return newKey;
                }
                finally
                {
                    List<string> restartErrors = new List<string>();
                    for (int i = 0; i < stopped.Count; i++)
                    {
                        if (report != null) report(null, "正在恢复重置前运行的服务…");
                        try { RestartServer(Plus, resolvedRoot, stopped[i], 20); }
                        catch (Exception ex) { restartErrors.Add(ex.Message); }
                    }
                    if (restartErrors.Count > 0 && resetSucceeded)
                    {
                        throw new InvalidOperationException("管理员 Key 已重置，但自动恢复服务失败：" + string.Join("; ", restartErrors));
                    }
                }
            }
        }

        public static string FindAdminKey(string root)
        {
            string cache = Path.Combine(root, "manager-admin-key.dpapi");
            string cached = "";
            DateTime savedAt = DateTime.MinValue;
            if (File.Exists(cache))
            {
                try
                {
                    cached = Encoding.UTF8.GetString(DpapiHelper.Unprotect(File.ReadAllBytes(cache)));
                    savedAt = File.GetLastWriteTimeUtc(cache);
                }
                catch
                {
                    cached = "";
                    savedAt = DateTime.MinValue;
                }
            }
            string[] candidates = new string[]
            {
                Path.Combine(root, "manager-service.log"),
                Path.Combine(root, "logs", "cpa-manager-plus.log"),
                Path.Combine(root, "logs", "cpa-manager-plus.err.log")
            };
            List<FileInfo> files = new List<FileInfo>();
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) files.Add(new FileInfo(candidates[i]));
            }
            files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });

            Regex rx = new Regex(@"^(?:(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2})\s+)?[^\n]*?CPA Manager Plus admin key generated:\s*(\S+)", RegexOptions.Multiline);
            for (int i = 0; i < files.Count; i++)
            {
                FileInfo fi = files[i];
                if (fi.LastWriteTimeUtc <= savedAt) continue;
                string text;
                using (FileStream fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long offset = Math.Max(0L, fs.Length - 2L * 1024L * 1024L);
                    fs.Seek(offset, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        if (offset > 0) sr.ReadLine();
                        text = sr.ReadToEnd();
                    }
                }
                MatchCollection matches = rx.Matches(text);
                if (matches.Count > 0)
                {
                    Match last = matches[matches.Count - 1];
                    string generatedAt = last.Groups[1].Success ? last.Groups[1].Value : "";
                    string key = last.Groups[2].Value;
                    if (!string.IsNullOrEmpty(cached) && key != cached)
                    {
                        DateTime ts = DateTime.MinValue;
                        if (!string.IsNullOrEmpty(generatedAt))
                        {
                            DateTime parsedLocal;
                            if (DateTime.TryParseExact(generatedAt, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsedLocal))
                            {
                                ts = parsedLocal.ToUniversalTime();
                            }
                        }
                        if (ts <= savedAt) continue;
                    }
                    if (key != cached) SaveAdminKey(root, key);
                    return key;
                }
            }
            return cached;
        }
    }

    public static class ManagerUpdateBackend
    {
        public const string Repository = "https://github.com/Xunzi229/CPA-Win-Manager";
        public const string Executable = "CPA-Unified-Manager.exe";

        public static string[] LatestRelease(NetworkRoute route, bool includePrerelease)
        {
            string endpoint = Repository + (includePrerelease ? "/releases" : "/releases/latest");
            string finalUrl;
            string page = HttpEngine.ReadReleaseText(endpoint, route, "CLIProxyAPI-Updater/1.0", out finalUrl);
            string effectiveRepo = ProjectBackends.ResolveEffectiveRepo(Repository, finalUrl);
            string ownerRepo = effectiveRepo.Substring("https://github.com/".Length);
            MatchCollection matches = Regex.Matches(page, @"/" + Regex.Escape(ownerRepo) + @"/releases/expanded_assets/([^""\s<>]+)", RegexOptions.IgnoreCase);
            List<string> validTags = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < matches.Count; i++)
            {
                string t = matches[i].Groups[1].Value;
                if (seen.Add(t) && VersionUtil.ParseSemVer(t) != null) validTags.Add(t);
            }
            if (includePrerelease)
            {
                validTags.Sort(delegate(string a, string b)
                {
                    return VersionUtil.ParseSemVer(b).CompareTo(VersionUtil.ParseSemVer(a));
                });
            }
            if (validTags.Count == 0)
            {
                if (includePrerelease) return LatestRelease(route, false);
                throw new InvalidOperationException("无法识别管理器最新版本。");
            }
            string arch = RuntimeInfo.WindowsArchitecture();
            for (int i = 0; i < validTags.Count; i++)
            {
                string tag = validTags[i];
                string assetsFinalUrl;
                string assetsHtml = HttpEngine.ReadReleaseText(effectiveRepo + "/releases/expanded_assets/" + Uri.EscapeDataString(tag), route, "CLIProxyAPI-Updater/1.0", out assetsFinalUrl);
                string assetRepo = ProjectBackends.ResolveEffectiveRepo(effectiveRepo, assetsFinalUrl);
                string assetOwnerRepo = assetRepo.Substring("https://github.com/".Length);
                MatchCollection hrefs = Regex.Matches(assetsHtml, @"href=""(/" + Regex.Escape(assetOwnerRepo) + @"/releases/download/[^""<>]+)""", RegexOptions.IgnoreCase);
                HashSet<string> links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int j = 0; j < hrefs.Count; j++) links.Add(WebUtility.HtmlDecode(hrefs[j].Groups[1].Value));
                string prefix = "/" + assetOwnerRepo + "/releases/download/" + tag + "/";
                string filename = string.Format(CultureInfo.InvariantCulture, "CPA-Unified-Manager-{0}-windows-{1}.zip", tag, arch);
                if (links.Contains(prefix + filename) && links.Contains(prefix + "SHA256SUMS.txt"))
                {
                    return new string[] { tag, "https://github.com" + prefix + filename, "https://github.com" + prefix + "SHA256SUMS.txt" };
                }
            }
            if (includePrerelease) return LatestRelease(route, false);
            throw new InvalidOperationException("发布页面缺少对应架构的管理器安装包或 SHA256SUMS.txt。");
        }

        public static string PrepareUpdate(string root, string[] release, NetworkRoute route, Action<double?, string> report, int workers)
        {
            return PrepareUpdate(root, release, route, report, workers, null);
        }

        public static string PrepareUpdate(string root, string[] release, NetworkRoute route, Action<double?, string> report, int workers, DownloadControl cancel)
        {
            return GitHubMirrorUtil.DownloadFallback<string>(route, report, delegate(NetworkRoute activeRoute)
            {
                if (cancel != null) cancel.CheckCancel();
                string resolvedRoot = Path.GetFullPath(root);
                string stage = Path.Combine(resolvedRoot, ".manager-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                try
                {
                    string tag = release[0];
                    string url = release[1];
                    string sumsUrl = release[2];
                    int slash = url.LastIndexOf('/');
                    string filename = slash >= 0 ? url.Substring(slash + 1) : url;

                    if (report != null) report(null, "正在获取校验信息…");
                    string checksums = HttpEngine.ReadText(sumsUrl, activeRoute, "CLIProxyAPI-Updater/1.0", cancel);
                    if (cancel != null) cancel.CheckCancel();
                    MatchCollection matches = Regex.Matches(checksums, @"^([0-9a-fA-F]{64})\s+\*?(?:\./)?" + Regex.Escape(filename) + @"\s*$", RegexOptions.Multiline);
                    if (matches.Count != 1) throw new InvalidOperationException("找不到安装包的唯一 SHA256 校验值。");
                    string expected = matches[0].Groups[1].Value.ToLowerInvariant();

                    string archive = Path.Combine(stage, "package.zip");
                    if (report != null) report(null, string.Format(CultureInfo.InvariantCulture, "准备下载：{0} | 发布版本={1}", filename, tag));
                    string digest = DownloadEngine.Fetch(url, archive, report, activeRoute, cancel, null, expected, workers);
                    if (cancel != null) cancel.CheckCancel();
                    if (!string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        DownloadEngine.Discard(url, expected, null);
                        throw new InvalidOperationException("管理器安装包 SHA256 校验失败，已取消更新。");
                    }
                    if (report != null) report(92, "正在解压与校验安装包…");

                    const long maxExeBytes = 512L * 1024L * 1024L;
                    string stagedExe = Path.Combine(stage, Executable);
                    using (ZipArchive pkg = ZipFile.OpenRead(archive))
                    {
                        List<ZipArchiveEntry> entries = new List<ZipArchiveEntry>();
                        for (int i = 0; i < pkg.Entries.Count; i++)
                        {
                            if (pkg.Entries[i].FullName == Executable) entries.Add(pkg.Entries[i]);
                        }
                        if (entries.Count != 1 || entries[0].Length > maxExeBytes)
                        {
                            throw new InvalidOperationException("安装包缺少唯一的管理器程序，或程序大小异常。");
                        }
                        using (Stream src = entries[0].Open())
                        using (FileStream dst = new FileStream(stagedExe, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[81920];
                            long totalWritten = 0;
                            int read;
                            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                totalWritten += read;
                                if (totalWritten > maxExeBytes)
                                {
                                    throw new InvalidOperationException("安装包中管理器程序实际解压大小超过限制。");
                                }
                                dst.Write(buffer, 0, read);
                            }
                        }
                    }
                    if (!RuntimeInfo.ArchitectureCompatible(stagedExe))
                    {
                        throw new InvalidOperationException("管理器程序架构不匹配，已取消更新。");
                    }
                    if (report != null) report(100, "下载及校验完成，准备重启管理器。");
                    return stage;
                }
                catch
                {
                    try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                    throw;
                }
            });
        }

        public static Process LaunchUpdate(string executable, string stage)
        {
            string exePath = Path.GetFullPath(executable);
            string stagePath = Path.GetFullPath(stage);
            string stageName = Path.GetFileName(stagePath);
            if (!string.Equals(Path.GetDirectoryName(stagePath), Path.GetDirectoryName(exePath), StringComparison.OrdinalIgnoreCase) ||
                !stageName.StartsWith(".manager-update-", StringComparison.Ordinal))
            {
                throw new ArgumentException("更新暂存目录必须位于管理器目录中。");
            }
            string scriptPath = Path.Combine(stagePath, "replace.ps1");
            string scriptContent =
                "$ErrorActionPreference = 'Stop'\r\n" +
                "$target = $env:CPA_UPDATE_TARGET\r\n" +
                "$stage = $env:CPA_UPDATE_STAGE\r\n" +
                "$backup = Join-Path $stage 'previous.exe'\r\n" +
                "try {\r\n" +
                "    $owner = Get-Process -Id ([int]$env:CPA_UPDATE_PID) -ErrorAction SilentlyContinue\r\n" +
                "    if ($owner -and -not $owner.WaitForExit(60000)) { throw 'Manager exit timed out' }\r\n" +
                "    for ($attempt = 0; $attempt -lt 30; $attempt++) {\r\n" +
                "        try {\r\n" +
                "            [System.IO.File]::Replace((Join-Path $stage 'CPA-Unified-Manager.exe'), $target, $backup, $true)\r\n" +
                "            break\r\n" +
                "        } catch {\r\n" +
                "            if ($attempt -eq 29) { throw }\r\n" +
                "            Start-Sleep -Milliseconds 500\r\n" +
                "        }\r\n" +
                "    }\r\n" +
                "    Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target) -WindowStyle Normal\r\n" +
                "} catch {\r\n" +
                "    $_ | Out-String | Set-Content -LiteralPath (Join-Path $stage 'update-error.log')\r\n" +
                "    if (Test-Path -LiteralPath $backup) {\r\n" +
                "        Copy-Item -LiteralPath $backup -Destination $target -Force\r\n" +
                "        Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target) -WindowStyle Normal\r\n" +
                "    }\r\n" +
                "}\r\n";
            File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(true));

            string psPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psPath)) psPath = "powershell.exe";
            ProcessStartInfo psi = new ProcessStartInfo(psPath,
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + scriptPath + "\"");
            psi.WorkingDirectory = Path.GetDirectoryName(exePath);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.EnvironmentVariables["CPA_UPDATE_TARGET"] = exePath;
            psi.EnvironmentVariables["CPA_UPDATE_STAGE"] = stagePath;
            psi.EnvironmentVariables["CPA_UPDATE_PID"] = Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
            return Process.Start(psi);
        }
    }
}
