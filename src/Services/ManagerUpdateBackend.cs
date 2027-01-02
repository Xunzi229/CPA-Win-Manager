using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CpaManager
{
    public static class ManagerUpdateBackend
    {
        public const string Repository = "https://github.com/Xunzi229/OpenShelf";
        public const string Executable = "OpenShelf.exe";
        // Releases up to v1.5.26 only carry packages under the previous product name.
        private const string LegacyExecutable = "CPA-Unified-Manager.exe";

        public static ManagerReleaseInfo LatestRelease(NetworkRoute route, bool includePrerelease)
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
                foreach (string executable in new[] { Executable, LegacyExecutable })
                {
                    string filename = string.Format(CultureInfo.InvariantCulture, "{0}-{1}-windows-{2}.zip",
                        Path.GetFileNameWithoutExtension(executable), tag, arch);
                    if (links.Contains(prefix + filename) && links.Contains(prefix + "SHA256SUMS.txt"))
                    {
                        return new ManagerReleaseInfo(tag, "https://github.com" + prefix + filename, "https://github.com" + prefix + "SHA256SUMS.txt");
                    }
                }
            }
            if (includePrerelease) return LatestRelease(route, false);
            throw new InvalidOperationException("发布页面缺少对应架构的管理器安装包或 SHA256SUMS.txt。");
        }

        public static string PrepareUpdate(string root, ManagerReleaseInfo release, NetworkRoute route, Action<double?, string> report, int workers)
        {
            return PrepareUpdate(root, release, route, report, workers, null);
        }

        public static string PrepareUpdate(string root, ManagerReleaseInfo release, NetworkRoute route, Action<double?, string> report, int workers, DownloadControl cancel)
        {
            return GitHubMirrorUtil.DownloadFallback<string>(route, report, delegate(NetworkRoute activeRoute)
            {
                if (cancel != null) cancel.CheckCancel();
                string resolvedRoot = Path.GetFullPath(root);
                string stage = Path.Combine(resolvedRoot, ".manager-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                try
                {
                    string tag = release.Tag;
                    string url = release.PackageUrl;
                    string sumsUrl = release.ChecksumsUrl;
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
                            if (pkg.Entries[i].FullName == Executable || pkg.Entries[i].FullName == LegacyExecutable) entries.Add(pkg.Entries[i]);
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
                                if (cancel != null) cancel.CheckCancel();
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
                    if (cancel != null) cancel.BeginCommit();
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
                "            [System.IO.File]::Replace((Join-Path $stage '" + Executable + "'), $target, $backup, $true)\r\n" +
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
