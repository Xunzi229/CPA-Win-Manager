using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace CpaManager
{
    public static class ZipExtractHelper
    {
        public static void ExtractZip(string archivePath, string stageDir, int maxEntries, long maxTotalBytes)
        {
            if (string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
            {
                throw new FileNotFoundException("找不到安装包文件。", archivePath);
            }
            Directory.CreateDirectory(stageDir);

            bool needTarFallback = false;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;

            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                if (maxEntries > 0 && archive.Entries.Count > maxEntries)
                {
                    throw new InvalidOperationException("安装包文件数量超过限制。");
                }

                List<KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>> validated =
                    new List<KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>>(archive.Entries.Count);

                // Phase A1: validate all entries before writing anything
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = archive.Entries[i];
                    string rawName = entry.FullName.Replace('\\', '/');
                    bool isDir = rawName.EndsWith("/", StringComparison.Ordinal);
                    string trimmed = rawName.TrimEnd('/');
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixType == 0xA000)
                    {
                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                    }

                    string relative = FileSafety.SafeRelative(trimmed);
                    string key = relative.ToLowerInvariant();
                    total += entry.Length;
                    if (!seen.Add(key) || (maxTotalBytes > 0 && total > maxTotalBytes))
                    {
                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                    }

                    validated.Add(new KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>(
                        entry, new KeyValuePair<string, bool>(relative, isDir)));
                }

                // Phase A2: try managed ZipArchive extraction
                long actualTotal = 0;
                byte[] buffer = new byte[65536];
                for (int i = 0; i < validated.Count; i++)
                {
                    ZipArchiveEntry entry = validated[i].Key;
                    string relative = validated[i].Value.Key;
                    bool isDir = validated[i].Value.Value;
                    string target = FileSafety.RelativeToFullPath(stageDir, relative);
                    if (isDir)
                    {
                        Directory.CreateDirectory(target);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        try
                        {
                            using (Stream src = entry.Open())
                            using (FileStream dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                int read;
                                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    actualTotal += read;
                                    if (maxTotalBytes > 0 && actualTotal > maxTotalBytes)
                                    {
                                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                                    }
                                    dst.Write(buffer, 0, read);
                                }
                            }
                        }
                        catch (InvalidDataException)
                        {
                            needTarFallback = true;
                            break;
                        }
                        catch (NotSupportedException)
                        {
                            needTarFallback = true;
                            break;
                        }
                    }
                }
            }

            if (needTarFallback)
            {
                ExtractWithSystemTar(archivePath, stageDir, maxEntries, maxTotalBytes);
            }
        }

        private static string ResolveTarExecutable()
        {
            string systemTar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(systemTar)) return systemTar;
            string searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string directory in searchPath.Split(Path.PathSeparator))
            {
                string path = directory.Trim().Trim('"');
                try
                {
                    if (!Path.IsPathRooted(path)) continue;
                    string candidate = Path.Combine(path, "tar.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        private static void RecreateEmptyDirectory(string directory)
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            Directory.CreateDirectory(directory);
        }

        private static int RunTar(string tarExe, string arguments, string workingDir, int timeoutMs, out string stdout, out string stderr)
        {
            bool timedOut;
            int code = ProcessRunner.Run(tarExe, arguments, workingDir, timeoutMs, Encoding.UTF8, out stdout, out stderr, out timedOut);
            if (timedOut)
            {
                throw new InvalidOperationException("解压压缩包超时。");
            }
            return code;
        }

        private static void ExtractWithSystemTar(string archivePath, string stageDir, int maxEntries, long maxTotalBytes)
        {
            string tarExe = ResolveTarExecutable();
            if (string.IsNullOrEmpty(tarExe))
            {
                throw new InvalidDataException("压缩包使用了不受支持的压缩算法，且系统未找到可用的 tar.exe。");
            }

            RecreateEmptyDirectory(stageDir);

            string cleanArchive = Path.GetFullPath(archivePath);
            string cleanStage = Path.GetFullPath(stageDir);

            string detailOut;
            string detailErr;
            int detailRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-tvf \"{0}\"", cleanArchive), null, 60000, out detailOut, out detailErr);
            if (detailRc == 0 && !string.IsNullOrEmpty(detailOut))
            {
                string[] detailLines = detailOut.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < detailLines.Length; i++)
                {
                    string dl = detailLines[i].TrimStart();
                    if (string.IsNullOrEmpty(dl)) continue;
                    if (dl[0] == 'l' || dl[0] == 'h')
                    {
                        throw new InvalidOperationException("压缩包包含不安全的链接条目：" + dl);
                    }
                }
            }

            string listOut;
            string listErr;
            int listRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-tf \"{0}\"", cleanArchive), null, 60000, out listOut, out listErr);
            if (listRc != 0)
            {
                string detail = string.IsNullOrWhiteSpace(listErr) ? listOut.Trim() : listErr.Trim();
                throw new InvalidDataException("无法读取压缩包内容：" + detail);
            }

            string[] rawLines = listOut.Replace("\r\n", "\n").Split('\n');
            int entryCount = 0;
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;
                entryCount++;
                if (maxEntries > 0 && entryCount > maxEntries)
                {
                    throw new InvalidOperationException("安装包文件数量超过限制。");
                }
                string norm = line.Replace('\\', '/');
                if (norm.StartsWith("/", StringComparison.Ordinal) ||
                    (norm.Length >= 2 && char.IsLetter(norm[0]) && norm[1] == ':'))
                {
                    throw new InvalidOperationException("压缩包包含不安全的路径：" + line);
                }
                string[] segs = norm.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int s = 0; s < segs.Length; s++)
                {
                    if (segs[s] == "..")
                    {
                        throw new InvalidOperationException("压缩包包含不安全的路径：" + line);
                    }
                }
            }

            string exOut;
            string exErr;
            int exRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-xf \"{0}\"", cleanArchive), cleanStage, 300000, out exOut, out exErr);
            if (exRc != 0)
            {
                RecreateEmptyDirectory(stageDir);
                string detail = string.IsNullOrWhiteSpace(exErr) ? exOut.Trim() : exErr.Trim();
                throw new InvalidDataException("解压压缩包失败：" + detail);
            }

            // Post-extraction disk audit: verify no reparse points, no path escapes, valid filenames and within limits
            string resolvedStage = FileSafety.GetFinalPath(stageDir);
            string basePrefix = Path.GetFullPath(stageDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            string[] dirs = Directory.GetDirectories(stageDir, "*", SearchOption.AllDirectories);
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i];
                if (FileSafety.IsReparsePoint(d) || !FileSafety.IsWithinRoot(resolvedStage, FileSafety.GetFinalPath(d)))
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("压缩包包含不安全的链接或目录：" + d);
                }
                try
                {
                    string rel = Path.GetFullPath(d).Substring(basePrefix.Length + 1).Replace('\\', '/');
                    FileSafety.SafeRelative(rel);
                }
                catch
                {
                    RecreateEmptyDirectory(stageDir);
                    throw;
                }
            }

            string[] files = Directory.GetFiles(stageDir, "*", SearchOption.AllDirectories);
            if (maxEntries > 0 && files.Length > maxEntries)
            {
                RecreateEmptyDirectory(stageDir);
                throw new InvalidOperationException("安装包文件数量超过限制。");
            }
            long extractedTotal = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                if (FileSafety.IsReparsePoint(f) || !FileSafety.IsWithinRoot(resolvedStage, FileSafety.GetFinalPath(f)))
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("压缩包包含不安全的链接或文件：" + f);
                }
                try
                {
                    string rel = Path.GetFullPath(f).Substring(basePrefix.Length + 1).Replace('\\', '/');
                    FileSafety.SafeRelative(rel);
                }
                catch
                {
                    RecreateEmptyDirectory(stageDir);
                    throw;
                }
                extractedTotal += new FileInfo(f).Length;
                if (maxTotalBytes > 0 && extractedTotal > maxTotalBytes)
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                }
            }
        }
    }
}
