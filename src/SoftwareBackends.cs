using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace CpaManager
{
    public static class PortableBackend
    {
        public const string MetadataFilename = ".github-install.json";

        public static string PackageCacheDir
        {
            get { return Path.Combine(AppPaths.Root, ".download-cache", "portable-packages"); }
        }

        public static string Extract(string archivePath, string stageDir)
        {
            ZipExtractHelper.ExtractZip(archivePath, stageDir, 20000, 2L * 1024L * 1024L * 1024L);
            string content = stageDir;
            while (true)
            {
                string[] entries = Directory.GetFileSystemEntries(content);
                if (entries.Length != 1 || !Directory.Exists(entries[0]))
                {
                    return content;
                }
                content = entries[0];
            }
        }

        private static string ExpectedAssetDigest(Dictionary<string, object> asset)
        {
            string raw = JsonUtil.GetString(asset, "digest", "");
            Match m = Regex.Match(raw, @"^(?:sha256:)?([a-fA-F0-9]{64})$");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        private static string PackageCachePath(Dictionary<string, object> release, Dictionary<string, object> asset, out Dictionary<string, object> record)
        {
            record = new Dictionary<string, object>(StringComparer.Ordinal);
            record["asset"] = JsonUtil.GetString(asset, "name", "");
            record["repository"] = RepositoryUtil.Normalize(JsonUtil.GetString(release, "repository", "")).ToLowerInvariant();
            record["url"] = JsonUtil.GetString(asset, "url", "");
            record["version"] = JsonUtil.GetString(release, "tag", "");
            // Match sorted JSON keys order {"asset":...,"repository":...,"url":...,"version":...}
            string key = FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(JsonUtil.Stringify(record, false)));
            return Path.Combine(PackageCacheDir, key);
        }

        private static bool CachedPackage(string cacheDir, Dictionary<string, object> record, Dictionary<string, object> asset, string destination, DownloadControl cancel)
        {
            if (!Directory.Exists(cacheDir)) return false;
            try
            {
                using (new UpdateLock(cacheDir))
                {
                    string metaPath = Path.Combine(cacheDir, "metadata.json");
                    string pkgPath = Path.Combine(cacheDir, "package");
                    if (!File.Exists(metaPath) || !File.Exists(pkgPath)) return false;
                    Dictionary<string, object> saved = JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8));
                    foreach (KeyValuePair<string, object> kv in record)
                    {
                        if (!Equals(JsonUtil.GetString(saved, kv.Key, null), kv.Value)) return false;
                    }
                    string savedDigest = JsonUtil.GetString(saved, "sha256", "").ToLowerInvariant();
                    if (!Regex.IsMatch(savedDigest, "^[0-9a-f]{64}$")) return false;
                    string expected = ExpectedAssetDigest(asset);
                    if (expected != null && savedDigest != expected) return false;
                    object savedId, assetId;
                    saved.TryGetValue("id", out savedId);
                    asset.TryGetValue("id", out assetId);
                    if (savedId != null && assetId != null)
                    {
                        object savedUpd, assetUpd;
                        saved.TryGetValue("updated_at", out savedUpd);
                        asset.TryGetValue("updated_at", out assetUpd);
                        if (!Equals(savedId, assetId) || !Equals(savedUpd, assetUpd)) return false;
                    }
                    bool copiedOk = false;
                    try
                    {
                        using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                        using (FileStream src = File.OpenRead(pkgPath))
                        using (FileStream dst = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[256 * 1024];
                            int read;
                            while ((read = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (cancel != null) cancel.CheckCancel();
                                sha.TransformBlock(buf, 0, read, null, 0);
                                dst.Write(buf, 0, read);
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            StringBuilder sb = new StringBuilder(64);
                            byte[] hash = sha.Hash;
                            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                            if (!string.Equals(sb.ToString(), savedDigest, StringComparison.OrdinalIgnoreCase))
                            {
                                return false;
                            }
                        }
                        copiedOk = true;
                        return true;
                    }
                    finally
                    {
                        if (!copiedOk)
                        {
                            try { if (File.Exists(destination)) File.Delete(destination); } catch { }
                        }
                    }
                }
            }
            catch (DownloadCancelled)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        private static void DiscardCachedPackage(string cacheDir)
        {
            if (!Directory.Exists(cacheDir)) return;
            try
            {
                using (new UpdateLock(cacheDir))
                {
                    string pkg = Path.Combine(cacheDir, "package");
                    string meta = Path.Combine(cacheDir, "metadata.json");
                    if (File.Exists(pkg)) File.Delete(pkg);
                    if (File.Exists(meta)) File.Delete(meta);
                }
            }
            catch { }
        }

        private static void PruneStalePackages(string currentCacheDir, string repository)
        {
            if (string.IsNullOrEmpty(repository) || !Directory.Exists(PackageCacheDir)) return;
            try
            {
                string currentFull = Path.GetFullPath(currentCacheDir);
                string[] dirs = Directory.GetDirectories(PackageCacheDir);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string dir = dirs[i];
                    if (string.Equals(Path.GetFullPath(dir), currentFull, StringComparison.OrdinalIgnoreCase)) continue;
                    string metaPath = Path.Combine(dir, "metadata.json");
                    if (!File.Exists(metaPath)) continue;
                    try
                    {
                        Dictionary<string, object> saved = JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8));
                        if (!string.Equals(JsonUtil.GetString(saved, "repository", ""), repository, StringComparison.OrdinalIgnoreCase)) continue;
                        using (new UpdateLock(dir))
                        {
                            string pkg = Path.Combine(dir, "package");
                            if (File.Exists(pkg)) File.Delete(pkg);
                            if (File.Exists(metaPath)) File.Delete(metaPath);
                        }
                        try { Directory.Delete(dir, false); } catch { }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void SavePackage(string cacheDir, Dictionary<string, object> record, Dictionary<string, object> asset, string archive, string knownSha256)
        {
            Directory.CreateDirectory(cacheDir);
            using (new UpdateLock(cacheDir))
            {
                string pkg = Path.Combine(cacheDir, "package");
                string meta = Path.Combine(cacheDir, "metadata.json");
                string pending = Path.Combine(cacheDir, "package." + Guid.NewGuid().ToString("N") + ".tmp");
                string pendingMeta = Path.Combine(cacheDir, "metadata." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(archive, pending, true);
                    Dictionary<string, object> payload = new Dictionary<string, object>(record, StringComparer.Ordinal);
                    object idVal, updVal;
                    asset.TryGetValue("id", out idVal);
                    asset.TryGetValue("updated_at", out updVal);
                    payload["id"] = idVal;
                    payload["updated_at"] = updVal;
                    payload["sha256"] = !string.IsNullOrEmpty(knownSha256) ? knownSha256.ToLowerInvariant() : FileSafety.Sha256File(pending, null);
                    File.WriteAllText(pendingMeta, JsonUtil.Stringify(payload, false), new UTF8Encoding(false));
                    FileSafety.AtomicReplace(pending, pkg, 4);
                    FileSafety.AtomicReplace(pendingMeta, meta, 4);
                }
                finally
                {
                    try { if (File.Exists(pending)) File.Delete(pending); } catch { }
                    try { if (File.Exists(pendingMeta)) File.Delete(pendingMeta); } catch { }
                }
            }
            PruneStalePackages(cacheDir, JsonUtil.GetString(record, "repository", ""));
        }

        private static void DownloadFresh(Dictionary<string, object> release, Dictionary<string, object> asset, string archive, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, string cacheDir, Dictionary<string, object> record)
        {
            string sha256;
            GitHubBackend.Download(release, asset, archive, route, report, cancel, workers, null, out sha256);
            if (cancel != null) cancel.CheckCancel();
            try
            {
                SavePackage(cacheDir, record, asset, archive, sha256);
                if (report != null) report(80, "下载完成，已缓存安装包，正在准备安装。");
            }
            catch (Exception ex)
            {
                if (report != null) report(80, "下载完成，但缓存安装包失败，正在继续安装：" + ex.Message);
            }
        }

        private static bool DownloadOrReuse(Dictionary<string, object> release, Dictionary<string, object> asset, string archive, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, out string cacheDir, out Dictionary<string, object> record)
        {
            cacheDir = PackageCachePath(release, asset, out record);
            if (CachedPackage(cacheDir, record, asset, archive, cancel))
            {
                if (report != null) report(80, "已找到本地缓存安装包，跳过远程下载。");
                return true;
            }
            DownloadFresh(release, asset, archive, route, report, cancel, workers, cacheDir, record);
            return false;
        }

        private static string RecordRepository(string value)
        {
            string v = value;
            if (!string.IsNullOrEmpty(v) && !v.Contains("://"))
            {
                v = "https://github.com/" + v.TrimStart('/');
            }
            return RepositoryUtil.Normalize(v);
        }

        private static Dictionary<string, Dictionary<string, object>> SoftwareRecords(Dictionary<string, object> data)
        {
            Dictionary<string, Dictionary<string, object>> records = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, object> items = JsonUtil.GetDict(data, "software");
            if (items != null)
            {
                foreach (KeyValuePair<string, object> kv in items)
                {
                    Dictionary<string, object> item = kv.Value as Dictionary<string, object>;
                    if (item == null) continue;
                    string rawRepo = NonEmpty(
                        JsonUtil.GetString(item, "repository", ""),
                        JsonUtil.GetString(item, "url", ""),
                        NonEmpty(JsonUtil.GetString(item, "repo", ""), kv.Key, ""));
                    string repo;
                    try { repo = RecordRepository(rawRepo); }
                    catch { continue; }
                    Dictionary<string, object> copy = (Dictionary<string, object>)JsonUtil.DeepClone(item);
                    copy["repository"] = repo;
                    copy["version"] = NonEmpty(JsonUtil.GetString(item, "version", ""), JsonUtil.GetString(item, "tag", ""), "");
                    copy["asset"] = NonEmpty(JsonUtil.GetString(item, "asset", ""), JsonUtil.GetString(item, "selected_asset", ""), JsonUtil.GetString(item, "package", ""));
                    records[repo.ToLowerInvariant()] = copy;
                }
            }
            string topRaw = NonEmpty(JsonUtil.GetString(data, "repository", ""), JsonUtil.GetString(data, "url", ""), JsonUtil.GetString(data, "repo", ""));
            if (!string.IsNullOrEmpty(topRaw))
            {
                try
                {
                    string repo = RecordRepository(topRaw);
                    string key = repo.ToLowerInvariant();
                    if (!records.ContainsKey(key))
                    {
                        Dictionary<string, object> copy = (Dictionary<string, object>)JsonUtil.DeepClone(data);
                        copy.Remove("software");
                        copy["repository"] = repo;
                        copy["version"] = NonEmpty(JsonUtil.GetString(data, "version", ""), JsonUtil.GetString(data, "tag", ""), "");
                        copy["asset"] = NonEmpty(JsonUtil.GetString(data, "asset", ""), JsonUtil.GetString(data, "selected_asset", ""), JsonUtil.GetString(data, "package", ""));
                        records[key] = copy;
                    }
                }
                catch { }
            }
            return records;
        }

        private static string NonEmpty(string a, string b, string c)
        {
            if (!string.IsNullOrEmpty(a)) return a;
            if (!string.IsNullOrEmpty(b)) return b;
            return c ?? "";
        }

        private static HashSet<string> OwnedFiles(Dictionary<string, object> record)
        {
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (record == null) return result;
            List<string> list = new List<string>();
            List<object> raw = JsonUtil.GetList(record, "files");
            if (raw != null)
            {
                for (int i = 0; i < raw.Count; i++)
                {
                    string s = raw[i] as string;
                    if (s != null) list.Add(s);
                }
            }
            if (!record.ContainsKey("files"))
            {
                string asset = JsonUtil.GetString(record, "asset", "");
                if (asset.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) list.Add(asset);
            }
            for (int i = 0; i < list.Count; i++)
            {
                try { result.Add(FileSafety.SafeRelative(list[i]).ToLowerInvariant()); }
                catch { }
            }
            return result;
        }

        private static List<string> InstallationFiles(string root, string content, List<string> files, List<string> protectedPrefixes, Dictionary<string, Dictionary<string, object>> records, string repositoryLower)
        {
            Dictionary<string, string> owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Dictionary<string, object>> kv in records)
            {
                if (!string.Equals(kv.Key, repositoryLower, StringComparison.OrdinalIgnoreCase))
                {
                    string ownerRepo = JsonUtil.GetString(kv.Value, "repository", "");
                    foreach (string p in OwnedFiles(kv.Value))
                    {
                        owners[p] = ownerRepo;
                    }
                }
            }
            List<string> ownerPaths = new List<string>(owners.Keys);
            ownerPaths.Sort(StringComparer.OrdinalIgnoreCase);

            string resolvedRoot = FileSafety.GetFinalPath(root);
            List<string> selected = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                string source = files[i];
                string rel = GetRelativePosix(content, source);
                string target = FileSafety.RelativeToFullPath(root, rel);
                if (!FileSafety.IsWithinRoot(resolvedRoot, FileSafety.GetFinalPath(target)))
                {
                    throw new InvalidOperationException("安装路径通过链接指向软件目录外。");
                }
                if (FileSafety.HasReparsePointBetween(root, target))
                {
                    throw new InvalidOperationException("安装目标包含链接路径：" + rel.Replace('/', Path.DirectorySeparatorChar));
                }
                string key = rel.ToLowerInvariant();
                if ((File.Exists(target) || Directory.Exists(target)) && IsProtected(key, protectedPrefixes))
                {
                    continue;
                }
                string conflict = null;
                string[] parts = key.Split('/');
                StringBuilder prefixSb = new StringBuilder();
                for (int pIdx = 0; pIdx < parts.Length; pIdx++)
                {
                    if (pIdx > 0) prefixSb.Append('/');
                    prefixSb.Append(parts[pIdx]);
                    string pref = prefixSb.ToString();
                    if (owners.ContainsKey(pref))
                    {
                        conflict = pref;
                        break;
                    }
                }
                if (conflict == null)
                {
                    string prefixKey = key + "/";
                    int pos = ownerPaths.BinarySearch(prefixKey, StringComparer.OrdinalIgnoreCase);
                    if (pos < 0) pos = ~pos;
                    if (pos < ownerPaths.Count && ownerPaths[pos].StartsWith(prefixKey, StringComparison.OrdinalIgnoreCase))
                    {
                        conflict = ownerPaths[pos];
                    }
                }
                if (conflict != null)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        "安装文件 {0} 与同目录软件 {1} 冲突，请选择独立安装目录。",
                        rel.Replace('/', Path.DirectorySeparatorChar), owners[conflict]));
                }
                if (Directory.Exists(target))
                {
                    throw new InvalidOperationException("安装文件与已有目录冲突：" + rel.Replace('/', Path.DirectorySeparatorChar));
                }
                selected.Add(source);
            }
            return selected;
        }

        private static bool IsProtected(string keyLower, List<string> protectedPrefixes)
        {
            for (int i = 0; i < protectedPrefixes.Count; i++)
            {
                string p = protectedPrefixes[i];
                if (keyLower == p || keyLower.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string GetRelativePosix(string baseDir, string fullPath)
        {
            string b = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string f = Path.GetFullPath(fullPath);
            return f.Substring(b.Length + 1).Replace('\\', '/');
        }

        public static void Install(Dictionary<string, object> release, Dictionary<string, object> asset, string directory, string preserve, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers)
        {
            string root = Path.GetFullPath(directory);
            string rootAnchor = Path.GetPathRoot(root);
            if (string.Equals(root.TrimEnd('\\'), rootAnchor.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(root, Path.GetFullPath(AppPaths.Root), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("请使用独立的软件目录，不能安装到磁盘根目录或管理器目录。");
            }
            List<string> protectedList = new List<string>();
            string[] rawPreserve = (preserve ?? "").Split(';');
            for (int i = 0; i < rawPreserve.Length; i++)
            {
                string p = rawPreserve[i].Trim();
                if (!string.IsNullOrEmpty(p))
                {
                    protectedList.Add(FileSafety.SafeRelative(p).ToLowerInvariant());
                }
            }
            if (protectedList.Contains(MetadataFilename) || protectedList.Contains("update.lock"))
            {
                throw new ArgumentException("保留路径不能包含管理器的安装记录或锁文件。");
            }

            Directory.CreateDirectory(root);
            string tempWork = Path.Combine(Path.GetTempPath(), "github-package-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempWork);
            try
            {
                using (new UpdateLock(root))
                {
                    string archive = Path.Combine(tempWork, "download");
                    string stage = Path.Combine(tempWork, "payload");
                    Directory.CreateDirectory(stage);

                    string cacheDir;
                    Dictionary<string, object> cacheRecord;
                    bool reused = DownloadOrReuse(release, asset, archive, route, report, cancel, workers, out cacheDir, out cacheRecord);
                    if (cancel != null) cancel.CheckCancel();

                    string assetName = JsonUtil.GetString(asset, "name", "");
                    string lowerName = assetName.ToLowerInvariant();
                    string content;
                    if (lowerName.EndsWith(".zip", StringComparison.Ordinal))
                    {
                        try
                        {
                            content = Extract(archive, stage);
                        }
                        catch (InvalidDataException)
                        {
                            if (!reused) throw;
                            DiscardCachedPackage(cacheDir);
                            try { Directory.Delete(stage, true); } catch { }
                            Directory.CreateDirectory(stage);
                            DownloadFresh(release, asset, archive, route, report, cancel, workers, cacheDir, cacheRecord);
                            if (cancel != null) cancel.CheckCancel();
                            content = Extract(archive, stage);
                        }
                    }
                    else if (lowerName.EndsWith(".exe", StringComparison.Ordinal))
                    {
                        string filename = FileSafety.SafeRelative(assetName);
                        if (filename.Contains("/")) throw new ArgumentException("EXE 附件名称不能包含目录。");
                        File.Copy(archive, Path.Combine(stage, filename), true);
                        content = stage;
                    }
                    else
                    {
                        throw new ArgumentException("便携安装只支持 ZIP 和单个 EXE。");
                    }

                    string[] foundFiles = Directory.GetFiles(content, "*", SearchOption.AllDirectories);
                    if (foundFiles.Length == 0) throw new InvalidOperationException("安装包为空。");
                    List<string> files = new List<string>(foundFiles);
                    for (int i = 0; i < files.Count; i++)
                    {
                        string rel = GetRelativePosix(content, files[i]);
                        int slash = rel.IndexOf('/');
                        string firstPart = (slash >= 0 ? rel.Substring(0, slash) : rel).ToLowerInvariant();
                        if (firstPart == MetadataFilename || firstPart == "update.lock" || firstPart.StartsWith(".install-", StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("安装包包含管理器保留文件名。");
                        }
                    }

                    Dictionary<string, object> previous;
                    try
                    {
                        string metaPath = Path.Combine(root, MetadataFilename);
                        previous = File.Exists(metaPath) ? JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8)) : new Dictionary<string, object>(StringComparer.Ordinal);
                    }
                    catch
                    {
                        previous = new Dictionary<string, object>(StringComparer.Ordinal);
                    }
                    Dictionary<string, Dictionary<string, object>> records = SoftwareRecords(previous);
                    string repoNorm = RepositoryUtil.Normalize(JsonUtil.GetString(release, "repository", ""));
                    string repoLower = repoNorm.ToLowerInvariant();

                    files = InstallationFiles(root, content, files, protectedList, records, repoLower);
                    HashSet<string> owned = OwnedFiles(records.ContainsKey(repoLower) ? records[repoLower] : null);
                    for (int i = 0; i < files.Count; i++)
                    {
                        owned.Add(GetRelativePosix(content, files[i]).ToLowerInvariant());
                    }
                    List<string> ownedSorted = new List<string>(owned);
                    ownedSorted.Sort(StringComparer.Ordinal);
                    List<object> ownedObjs = new List<object>(ownedSorted.Count);
                    for (int i = 0; i < ownedSorted.Count; i++) ownedObjs.Add(ownedSorted[i]);

                    Dictionary<string, object> installedMeta = new Dictionary<string, object>(StringComparer.Ordinal);
                    installedMeta["repository"] = JsonUtil.GetString(release, "repository", "");
                    installedMeta["version"] = JsonUtil.GetString(release, "tag", "");
                    installedMeta["asset"] = assetName;

                    Dictionary<string, object> repoEntry = new Dictionary<string, object>(installedMeta, StringComparer.Ordinal);
                    repoEntry["files"] = ownedObjs;
                    records[repoLower] = repoEntry;

                    Dictionary<string, object> softwareMap = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, Dictionary<string, object>> kv in records) softwareMap[kv.Key] = kv.Value;

                    Dictionary<string, object> fullMeta = new Dictionary<string, object>(installedMeta, StringComparer.Ordinal);
                    fullMeta["software"] = softwareMap;
                    File.WriteAllText(Path.Combine(content, MetadataFilename), JsonUtil.Stringify(fullMeta, false), new UTF8Encoding(false));
                    files.Add(Path.Combine(content, MetadataFilename));

                    if (cancel != null) cancel.CheckCancel();

                    List<string> processScope = lowerName.EndsWith(".zip", StringComparison.Ordinal)
                        ? null
                        : new List<string> { GetRelativePosix(content, files[0]) };

                    using (new ProcessServiceHelper.PausedServicesScope(root, processScope, report))
                    {
                        List<int> stopped = ProcessServiceHelper.StopDirectoryProcesses(root, 10, processScope);
                        if (stopped.Count > 0 && report != null)
                        {
                            report(82, "已关闭本次更新文件对应的运行程序：" + string.Join(", ", stopped));
                        }
                        if (cancel != null) cancel.CheckCancel();

                        string backup = Path.Combine(root, BackupManager.PortableBackupPrefix(JsonUtil.GetString(release, "repository", "")) + Guid.NewGuid().ToString("N"));
                        if (cancel != null) cancel.BeginCommit();
                        Directory.CreateDirectory(backup);

                        List<KeyValuePair<string, bool>> changed = new List<KeyValuePair<string, bool>>();
                        List<string> createdDirs = new List<string>();
                        string resolvedRoot = FileSafety.GetFinalPath(root);
                        try
                        {
                            for (int i = 0; i < files.Count; i++)
                            {
                                string source = files[i];
                                string rel = GetRelativePosix(content, source);
                                string target = FileSafety.RelativeToFullPath(root, rel);
                                if (!FileSafety.IsWithinRoot(resolvedRoot, FileSafety.GetFinalPath(target)))
                                {
                                    throw new InvalidOperationException("安装路径通过链接指向软件目录外。");
                                }
                                if (FileSafety.HasReparsePointBetween(root, target))
                                {
                                    throw new InvalidOperationException("安装目标包含链接路径：" + rel.Replace('/', Path.DirectorySeparatorChar));
                                }
                                string key = rel.ToLowerInvariant();
                                if ((File.Exists(target) || Directory.Exists(target)) && IsProtected(key, protectedList))
                                {
                                    continue;
                                }
                                bool existed = File.Exists(target);
                                if (Directory.Exists(target))
                                {
                                    throw new InvalidOperationException("安装文件与已有目录冲突：" + rel.Replace('/', Path.DirectorySeparatorChar));
                                }
                                if (existed)
                                {
                                    string saved = FileSafety.RelativeToFullPath(backup, rel);
                                    Directory.CreateDirectory(Path.GetDirectoryName(saved));
                                    File.Copy(target, saved, true);
                                }
                                List<string> missing = new List<string>();
                                string parent = Path.GetDirectoryName(target);
                                while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                                {
                                    missing.Add(parent);
                                    parent = Path.GetDirectoryName(parent);
                                }
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                for (int m = missing.Count - 1; m >= 0; m--) createdDirs.Add(missing[m]);

                                string pendingPath = Path.Combine(Path.GetDirectoryName(target), ".install-" + Guid.NewGuid().ToString("N"));
                                try
                                {
                                    File.Copy(source, pendingPath, true);
                                    FileSafety.AtomicReplace(pendingPath, target, 4);
                                    changed.Add(new KeyValuePair<string, bool>(rel, existed));
                                }
                                finally
                                {
                                    try { if (File.Exists(pendingPath)) File.Delete(pendingPath); } catch { }
                                }
                            }
                            if (report != null) report(100, "安装完成：" + JsonUtil.GetString(release, "tag", "") + "；备份：" + backup);
                        }
                        catch (Exception err)
                        {
                            List<string> failures = new List<string>();
                            for (int c = changed.Count - 1; c >= 0; c--)
                            {
                                string rel = changed[c].Key;
                                bool existed = changed[c].Value;
                                try
                                {
                                    string dst = FileSafety.RelativeToFullPath(root, rel);
                                    if (existed)
                                    {
                                        string bak = FileSafety.RelativeToFullPath(backup, rel);
                                        string dstDir = Path.GetDirectoryName(dst);
                                        string tmpDst = Path.Combine(dstDir, ".rollback-" + Guid.NewGuid().ToString("N"));
                                        try
                                        {
                                            File.Copy(bak, tmpDst, true);
                                            FileSafety.AtomicReplace(tmpDst, dst, 4);
                                        }
                                        finally
                                        {
                                            try { if (File.Exists(tmpDst)) File.Delete(tmpDst); } catch { }
                                        }
                                    }
                                    else if (File.Exists(dst))
                                    {
                                        File.Delete(dst);
                                    }
                                }
                                catch
                                {
                                    failures.Add(rel.Replace('/', Path.DirectorySeparatorChar));
                                }
                            }
                            for (int d = createdDirs.Count - 1; d >= 0; d--)
                            {
                                try { Directory.Delete(createdDirs[d], false); } catch { }
                            }
                            if (failures.Count > 0)
                            {
                                throw new InvalidOperationException("安装失败，部分文件恢复失败：" + string.Join(", ", failures) + "；备份位于 " + backup, err);
                            }
                            throw new InvalidOperationException("安装失败，已恢复修改的文件。原因：" + err.Message, err);
                        }
                    }
                }
            }
            finally
            {
                try { if (Directory.Exists(tempWork)) Directory.Delete(tempWork, true); } catch { }
            }
        }

        public static Dictionary<string, string> ReadInstalledMetadata(string directory, IEnumerable<string> excludedRepositories)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            string metaPath = Path.Combine(directory, MetadataFilename);
            Dictionary<string, object> data;
            try
            {
                if (!File.Exists(metaPath)) return null;
                data = JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8));
            }
            catch { return null; }

            HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (excludedRepositories != null)
            {
                foreach (string r in excludedRepositories)
                {
                    try { excluded.Add(RecordRepository(r).ToLowerInvariant()); }
                    catch { }
                }
            }
            Dictionary<string, Dictionary<string, object>> records = SoftwareRecords(data);
            foreach (KeyValuePair<string, Dictionary<string, object>> kv in records)
            {
                if (!excluded.Contains(kv.Key))
                {
                    Dictionary<string, string> res = new Dictionary<string, string>(StringComparer.Ordinal);
                    res["repository"] = JsonUtil.GetString(kv.Value, "repository", "").Trim();
                    res["version"] = JsonUtil.GetString(kv.Value, "version", "").Trim();
                    res["asset"] = JsonUtil.GetString(kv.Value, "asset", "").Trim();
                    return res;
                }
            }
            return null;
        }

        public static string LocalVersion(string directory, string repo)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            string metaPath = Path.Combine(directory, MetadataFilename);
            try
            {
                if (!File.Exists(metaPath)) return null;
                Dictionary<string, object> data = JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8));
                Dictionary<string, Dictionary<string, object>> records = SoftwareRecords(data);
                if (!string.IsNullOrEmpty(repo))
                {
                    string key = RecordRepository(repo).ToLowerInvariant();
                    Dictionary<string, object> item;
                    if (records.TryGetValue(key, out item))
                    {
                        string v = JsonUtil.GetString(item, "version", "");
                        return string.IsNullOrEmpty(v) ? null : v;
                    }
                    return null;
                }
                string current = NonEmpty(JsonUtil.GetString(data, "repository", ""), JsonUtil.GetString(data, "url", ""), JsonUtil.GetString(data, "repo", ""));
                if (!string.IsNullOrEmpty(current))
                {
                    string key = RecordRepository(current).ToLowerInvariant();
                    Dictionary<string, object> item;
                    if (records.TryGetValue(key, out item))
                    {
                        string v = JsonUtil.GetString(item, "version", "");
                        return string.IsNullOrEmpty(v) ? null : v;
                    }
                    return null;
                }
                if (records.Count == 1)
                {
                    foreach (Dictionary<string, object> item in records.Values)
                    {
                        string v = JsonUtil.GetString(item, "version", "");
                        return string.IsNullOrEmpty(v) ? null : v;
                    }
                }
                if (records.Count == 0)
                {
                    string v = NonEmpty(JsonUtil.GetString(data, "version", ""), JsonUtil.GetString(data, "tag", ""), "");
                    return string.IsNullOrEmpty(v) ? null : v;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static class InstallerBackend
    {
        public static string RepoKey(string value)
        {
            return RepositoryUtil.Normalize(value).ToLowerInvariant();
        }

        public static List<Dictionary<string, object>> LoadProfiles(List<object> saved, List<Dictionary<string, object>> legacy)
        {
            List<Dictionary<string, object>> sources = new List<Dictionary<string, object>>();
            if (saved != null)
            {
                for (int i = 0; i < saved.Count; i++)
                {
                    Dictionary<string, object> d = saved[i] as Dictionary<string, object>;
                    if (d != null) sources.Add(d);
                }
            }
            if (legacy != null) sources.AddRange(legacy);

            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                Dictionary<string, object> source = sources[i];
                string repo;
                try
                {
                    repo = RepositoryUtil.Normalize(JsonUtil.GetString(source, "repository", ""));
                }
                catch { continue; }
                string key = RepoKey(repo);
                if (!seen.Add(key)) continue;

                Dictionary<string, object> item = new Dictionary<string, object>(StringComparer.Ordinal);
                object idObj;
                item["id"] = source.TryGetValue("id", out idObj) ? idObj : null;
                string name = JsonUtil.GetString(source, "name", "");
                if (string.IsNullOrEmpty(name))
                {
                    int slash = repo.LastIndexOf('/');
                    name = slash >= 0 ? repo.Substring(slash + 1) : repo;
                }
                item["name"] = name;
                bool pinnedExact;
                item["pinned"] = JsonUtil.TryGetExactBool(source, "pinned", out pinnedExact) && pinnedExact;
                item["installed_id"] = JsonUtil.GetString(source, "installed_id", "") ?? "";
                bool autoExact;
                item["installed_auto"] = !JsonUtil.TryGetExactBool(source, "installed_auto", out autoExact) || autoExact;
                item["repository"] = repo;
                item["selected_asset"] = JsonUtil.GetString(source, "selected_asset", "") ?? "";

                object relObj;
                source.TryGetValue("release", out relObj);
                item["release"] = GitHubBackend.ValidRelease(relObj, repo) ? relObj : null;
                item["selected_version"] = JsonUtil.GetString(source, "selected_version", "");

                item["preferred_asset"] = JsonUtil.GetString(source, "preferred_asset", JsonUtil.GetString(item, "selected_asset", ""));
                item["preferred_asset_tag"] = JsonUtil.GetString(source, "preferred_asset_tag",
                    JsonUtil.GetString(JsonUtil.GetDict(item, "release"), "tag", (string)item["selected_version"]));

                object catObj;
                source.TryGetValue("release_catalog", out catObj);
                if (catObj is List<object>) item["release_catalog"] = catObj;

                List<object> histRaw = JsonUtil.GetList(source, "history");
                List<object> hist = new List<object>();
                if (histRaw != null)
                {
                    for (int h = 0; h < histRaw.Count; h++)
                    {
                        Dictionary<string, object> hd = histRaw[h] as Dictionary<string, object>;
                        if (hd != null) hist.Add(JsonUtil.DeepClone(hd));
                    }
                }
                item["history"] = hist;
                result.Add(item);
            }
            AppConfig.EnsureIds(result);
            return result;
        }

        internal static Dictionary<string, object> Refresh(Dictionary<string, object> profile, NetworkRoute route, ReleaseSession session, bool force, bool restoreSelection = false)
        {
            Dictionary<string, object> copy = (Dictionary<string, object>)JsonUtil.DeepClone(profile);
            List<Dictionary<string, object>> catalog = session.Catalog(JsonUtil.GetString(copy, "repository", ""), route, force);
            string tag = restoreSelection ? JsonUtil.GetString(copy, "selected_version", "") : "";
            Dictionary<string, object> release = tag.Length > 0
                ? catalog.Find(item => JsonUtil.GetString(item, "tag", "") == tag)
                : GitHubBackend.SelectPreferredRelease(catalog, "安装器", copy) ?? catalog[0];
            if (release == null) throw new InvalidOperationException("原选择的版本已不可用，请检查版本并重新选择。");
            List<Dictionary<string, object>> assets = GitHubBackend.Candidates(release, "安装器");
            string selectedName = tag.Length > 0 ? JsonUtil.GetString(copy, "selected_asset", "") : "";
            Dictionary<string, object> selected = selectedName.Length > 0
                ? assets.Find(item => JsonUtil.GetString(item, "name", "") == selectedName)
                : GitHubBackend.SelectAsset(copy, release, assets, "安装器");
            if (selectedName.Length > 0 && selected == null) throw new InvalidOperationException("原选择的附件已不可用，请检查版本并重新选择。");
            copy["release"] = release;
            copy["selected_version"] = JsonUtil.GetString(release, "tag", "");
            copy["release_catalog"] = new List<object>(catalog);
            copy["selected_asset"] = selected != null ? JsonUtil.GetString(selected, "name", "") : "";
            return copy;
        }

        public static Dictionary<string, object> SelectedAsset(Dictionary<string, object> profile)
        {
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            List<object> assets = JsonUtil.GetList(release, "assets");
            if (release == null || assets == null) return null;
            string name = JsonUtil.GetString(profile, "selected_asset", "");
            if (string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < assets.Count; i++)
            {
                Dictionary<string, object> a = assets[i] as Dictionary<string, object>;
                if (a == null) continue;
                string itemName = JsonUtil.GetString(a, "name", "");
                if (itemName != name) continue;
                string lower = itemName.ToLowerInvariant();
                if (lower.EndsWith(".exe", StringComparison.Ordinal) || lower.EndsWith(".msi", StringComparison.Ordinal))
                {
                    return a;
                }
            }
            return null;
        }

        public static List<Dictionary<string, object>> Catalog(Dictionary<string, object> profile)
        {
            List<Dictionary<string, object>> releases = new List<Dictionary<string, object>>();
            List<object> raw = JsonUtil.GetList(profile, "release_catalog");
            if (raw != null)
            {
                for (int i = 0; i < raw.Count; i++)
                {
                    Dictionary<string, object> d = raw[i] as Dictionary<string, object>;
                    if (d != null) releases.Add(d);
                }
            }
            Dictionary<string, object> selected = JsonUtil.GetDict(profile, "release");
            if (selected != null)
            {
                string selTag = JsonUtil.GetString(selected, "tag", "");
                bool exists = false;
                for (int i = 0; i < releases.Count; i++)
                {
                    if (JsonUtil.GetString(releases[i], "tag", "") == selTag) { exists = true; break; }
                }
                if (!exists) releases.Add(selected);
            }
            return releases;
        }

        public static string AssetDigest(Dictionary<string, object> asset)
        {
            string raw = JsonUtil.GetString(asset, "digest", "");
            Match m = Regex.Match(raw, @"^(?:sha256:)?([a-fA-F0-9]{64})$");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        public static string CachedDownload(Dictionary<string, object> profile, bool verify)
        {
            Dictionary<string, object> asset = SelectedAsset(profile);
            if (asset == null) return null;
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            string tag = JsonUtil.GetString(release, "tag", "");
            string assetName = JsonUtil.GetString(asset, "name", "");
            string assetUrl = JsonUtil.GetString(asset, "url", "");
            string expected = AssetDigest(asset);
            string identity = GitHubBackend.AssetIdentity(asset);
            List<object> history = JsonUtil.GetList(profile, "history");
            if (history == null) return null;

            for (int i = history.Count - 1; i >= 0; i--)
            {
                Dictionary<string, object> rec = history[i] as Dictionary<string, object>;
                if (rec == null) continue;
                if (JsonUtil.GetString(rec, "version", "") == tag &&
                    JsonUtil.GetString(rec, "asset", "") == assetName &&
                    (JsonUtil.GetString(rec, "identity", "") == identity || (expected != null && JsonUtil.GetString(rec, "sha256", "") == expected)) &&
                    JsonUtil.GetString(rec, "url", "") == assetUrl)
                {
                    try
                    {
                        string path = JsonUtil.GetString(rec, "path", "");
                        string recSha = JsonUtil.GetString(rec, "sha256", "");
                        if (!string.IsNullOrEmpty(path) && File.Exists(path) &&
                            (expected == null || recSha == expected) &&
                            (!verify || FileSafety.Sha256File(path, null) == recSha))
                        {
                            return path;
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        public static string FolderName(Dictionary<string, object> profile)
        {
            string key = RepoKey(JsonUtil.GetString(profile, "repository", ""));
            return "installers-" + FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(key)).Substring(0, 16);
        }

        public static string LocalDownload(Dictionary<string, object> profile, string directory, DownloadControl cancel)
        {
            Dictionary<string, object> asset = SelectedAsset(profile);
            if (asset == null) throw new ArgumentException("请先检查最新版本并选择对应的 EXE / MSI 附件。");
            string assetName = JsonUtil.GetString(asset, "name", "");
            string filename = FileSafety.SafeRelative(assetName);
            string lower = filename.ToLowerInvariant();
            if (filename.Contains("/") || (!lower.EndsWith(".exe", StringComparison.Ordinal) && !lower.EndsWith(".msi", StringComparison.Ordinal)))
            {
                throw new ArgumentException("安装器必须是 EXE 或 MSI 附件。");
            }
            string expected = AssetDigest(asset);
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            string tag = JsonUtil.GetString(release, "tag", "");
            string version = tag.StartsWith("v", StringComparison.Ordinal) ? tag.Substring(1) : tag;
            bool versioned = !string.IsNullOrEmpty(version) && Regex.IsMatch(filename, @"(?<![\d.])" + Regex.Escape(version) + @"(?!\d|\.\d)");
            if (expected == null && !versioned) return null;

            HashSet<string> rejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<object> history = JsonUtil.GetList(profile, "history");
            if (history != null)
            {
                for (int i = 0; i < history.Count; i++)
                {
                    Dictionary<string, object> rec = history[i] as Dictionary<string, object>;
                    string p = JsonUtil.GetString(rec, "path", "");
                    if (!string.IsNullOrEmpty(p))
                    {
                        try { rejected.Add(FileSafety.GetFinalPath(p)); } catch { }
                    }
                }
            }

            string root = Path.GetFullPath(directory);
            Regex managed = new Regex(@"^installer-[a-fA-F0-9]{8}-" + Regex.Escape(filename) + "$", RegexOptions.IgnoreCase);
            string[] folders = new string[] { root, Path.Combine(root, FolderName(profile)) };
            long? assetSize = JsonUtil.GetLong(asset, "size");

            for (int f = 0; f < folders.Length; f++)
            {
                string folder = folders[f];
                if (!Directory.Exists(folder)) continue;
                string[] files = Directory.GetFiles(folder);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    if (cancel != null) cancel.CheckCancel();
                    string path = files[i];
                    string name = Path.GetFileName(path);
                    if (!string.Equals(name, filename, StringComparison.OrdinalIgnoreCase) && !managed.IsMatch(name)) continue;
                    if (FileSafety.IsReparsePoint(path)) continue;
                    string resolved = FileSafety.GetFinalPath(path);
                    if (rejected.Contains(resolved)) continue;
                    try
                    {
                        long size = new FileInfo(path).Length;
                        if (size <= 0) continue;
                        if (expected != null)
                        {
                            Action cancelCheck = cancel != null ? (Action)cancel.CheckCancel : null;
                            if (!string.Equals(FileSafety.Sha256File(path, cancelCheck), expected, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        else if (!assetSize.HasValue || size != assetSize.Value)
                        {
                            continue;
                        }
                        return path;
                    }
                    catch { }
                }
            }
            return null;
        }

        public static string DownloadedVersion(Dictionary<string, object> profile)
        {
            List<object> history = JsonUtil.GetList(profile, "history");
            if (history == null) return "—";
            string profileRepo = JsonUtil.GetString(profile, "repository", "");
            for (int i = history.Count - 1; i >= 0; i--)
            {
                Dictionary<string, object> rec = history[i] as Dictionary<string, object>;
                if (rec == null) continue;
                try
                {
                    string recRepo = JsonUtil.GetString(rec, "repository", profileRepo);
                    if (RepoKey(recRepo) != RepoKey(profileRepo)) continue;
                    string p = JsonUtil.GetString(rec, "path", "");
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    {
                        string v = JsonUtil.GetString(rec, "version", "—");
                        return string.IsNullOrEmpty(v) ? "—" : v;
                    }
                }
                catch { }
            }
            return "—";
        }

        public static string State(Dictionary<string, object> profile)
        {
            if (JsonUtil.GetDict(profile, "release") == null) return "尚未检查";
            if (SelectedAsset(profile) == null) return "请选择附件";
            if (CachedDownload(profile, false) != null) return "最新已下载";
            return DownloadedVersion(profile) != "—" ? "待更新" : "待下载";
        }

        public static void RememberDownload(Dictionary<string, object> profile, Dictionary<string, object> asset, string path)
        {
            RememberDownload(profile, asset, path, null);
        }

        public static void RememberDownload(Dictionary<string, object> profile, Dictionary<string, object> asset, string path, string knownSha256)
        {
            List<object> history = JsonUtil.GetList(profile, "history");
            if (history == null)
            {
                history = new List<object>();
                profile["history"] = history;
            }
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            Dictionary<string, object> rec = new Dictionary<string, object>(StringComparer.Ordinal);
            rec["version"] = JsonUtil.GetString(release, "tag", "");
            rec["asset"] = JsonUtil.GetString(asset, "name", "");
            rec["url"] = JsonUtil.GetString(asset, "url", "");
            rec["identity"] = GitHubBackend.AssetIdentity(asset);
            rec["path"] = path;
            rec["directory"] = Path.GetDirectoryName(path);
            rec["layout"] = "flat";
            rec["sha256"] = !string.IsNullOrEmpty(knownSha256) ? knownSha256.ToLowerInvariant() : FileSafety.Sha256File(path, null);
            rec["repository"] = JsonUtil.GetString(profile, "repository", "");
            history.Add(rec);
        }

        public static string DownloadInstaller(Dictionary<string, object> release, Dictionary<string, object> asset, string directory, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers)
        {
            string unusedSha;
            return DownloadInstaller(release, asset, directory, route, report, cancel, workers, out unusedSha);
        }

        public static string DownloadInstaller(Dictionary<string, object> release, Dictionary<string, object> asset, string directory, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, out string computedSha256)
        {
            string root = Path.GetFullPath(directory);
            Directory.CreateDirectory(root);
            string assetName = JsonUtil.GetString(asset, "name", "");
            string filename = FileSafety.SafeRelative(assetName);
            string lower = filename.ToLowerInvariant();
            if (filename.Contains("/") || (!lower.EndsWith(".exe", StringComparison.Ordinal) && !lower.EndsWith(".msi", StringComparison.Ordinal)))
            {
                throw new ArgumentException("安装器必须是 EXE 或 MSI 附件。");
            }
            string tempDir = Path.Combine(Path.GetTempPath(), "github-installer-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string stagedDest = null;
            try
            {
                string source = Path.Combine(tempDir, "installer");
                GitHubBackend.Download(release, asset, source, route, report, cancel, workers, null, out computedSha256);
                if (cancel != null) cancel.CheckCancel();
                if (report != null) report(80, "下载完成，正在保存安装器。");
                string output = Path.Combine(root, "installer-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-" + filename);
                stagedDest = Path.Combine(root, ".installer-tmp-" + Guid.NewGuid().ToString("N"));
                if (cancel != null) cancel.BeginCommit();
                File.Copy(source, stagedDest, true);
                FileSafety.AtomicReplace(stagedDest, output, 4);
                stagedDest = null;
                return output;
            }
            finally
            {
                if (!string.IsNullOrEmpty(stagedDest))
                {
                    try { if (File.Exists(stagedDest)) File.Delete(stagedDest); } catch { }
                }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        public static Dictionary<string, object> Prepare(Dictionary<string, object> profile, string directory, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, out string path)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(profile, StringComparer.Ordinal);
            copy.Remove("release_catalog");
            copy["history"] = JsonUtil.DeepClone(JsonUtil.GetList(profile, "history")) ?? new List<object>();
            if (cancel != null) cancel.CheckCancel();
            Dictionary<string, object> asset = SelectedAsset(copy);
            if (asset == null)
            {
                throw new ArgumentException("请先检查最新版本并选择对应的 EXE / MSI 附件。");
            }
            string cached = CachedDownload(copy, true);
            if (cached == null)
            {
                cached = LocalDownload(copy, directory, cancel);
                if (cached != null)
                {
                    string assetName = JsonUtil.GetString(asset, "name", "");
                    if (Regex.IsMatch(Path.GetFileName(cached), @"^installer-[a-fA-F0-9]{8}-" + Regex.Escape(assetName) + "$", RegexOptions.IgnoreCase))
                    {
                        RememberDownload(copy, asset, cached);
                    }
                }
            }
            if (cached != null)
            {
                if (cancel != null) cancel.CheckCancel();
                if (report != null) report(100, "此版本和附件已下载，直接复用本地安装包。");
                path = cached;
                return copy;
            }
            string folder = Path.GetFullPath(directory);
            string computedSha256;
            path = DownloadInstaller(JsonUtil.GetDict(copy, "release"), asset, folder, route, report, cancel, workers, out computedSha256);
            RememberDownload(copy, asset, path, computedSha256);
            if (cancel != null) cancel.CheckCancel();
            if (report != null) report(100, "安装包已保存：" + path);
            return copy;
        }

        public static Dictionary<string, object> ClearHistory(Dictionary<string, object> profile, out List<string> errors,
            List<Dictionary<string, object>> catalog = null)
        {
            Dictionary<string, object> copy = (Dictionary<string, object>)JsonUtil.DeepClone(profile);
            errors = new List<string>();
            List<object> remaining = new List<object>();
            List<object> originalHistory = JsonUtil.GetList(copy, "history") ?? new List<object>();
            string profileRepo = JsonUtil.GetString(copy, "repository", "");

            for (int i = 0; i < originalHistory.Count; i++)
            {
                Dictionary<string, object> rec = originalHistory[i] as Dictionary<string, object>;
                if (rec == null) continue;
                try
                {
                    string folder = JsonUtil.GetString(rec, "directory", "");
                    string path = JsonUtil.GetString(rec, "path", "");
                    if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(path)) throw new ArgumentException("缺少路径");
                    Dictionary<string, object> owner = new Dictionary<string, object>(copy, StringComparer.Ordinal);
                    owner["repository"] = JsonUtil.GetString(rec, "repository", profileRepo);
                    bool flat = JsonUtil.GetString(rec, "layout", "") == "flat";
                    string fileName = Path.GetFileName(path);
                    string ext = Path.GetExtension(path).ToLowerInvariant();

                    string pathDir = Path.GetDirectoryName(path);
                    if (string.IsNullOrEmpty(pathDir))
                    {
                        throw new ArgumentException("下载记录的路径缺少目录信息。");
                    }
                    if ((!flat && Path.GetFileName(folder) != FolderName(owner)) ||
                        !string.Equals(FileSafety.GetFinalPath(pathDir), FileSafety.GetFinalPath(folder), StringComparison.OrdinalIgnoreCase) ||
                        !fileName.StartsWith("installer-", StringComparison.Ordinal) ||
                        (ext != ".exe" && ext != ".msi") ||
                        FileSafety.IsReparsePoint(path) ||
                        FileSafety.IsReparsePoint(folder))
                    {
                        throw new ArgumentException("下载记录的路径不属于该软件的安装包目录。");
                    }
                    if (flat && File.Exists(path) && !string.Equals(FileSafety.Sha256File(path, null), JsonUtil.GetString(rec, "sha256", ""), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("下载包内容已改变，保留该文件。");
                    }
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex)
                {
                    remaining.Add(rec);
                    errors.Add(ex.Message);
                }
            }
            copy["history"] = remaining;

            List<Dictionary<string, object>> cachedAssets = new List<Dictionary<string, object>>();
            Dictionary<string, object> release = JsonUtil.GetDict(copy, "release");
            if (release != null)
            {
                List<object> ra = JsonUtil.GetList(release, "assets");
                if (ra != null)
                {
                    for (int i = 0; i < ra.Count; i++)
                    {
                        Dictionary<string, object> a = ra[i] as Dictionary<string, object>;
                        if (a != null) cachedAssets.Add(a);
                    }
                }
            }
            List<Dictionary<string, object>> cat = catalog ?? Catalog(copy);
            for (int c = 0; c < cat.Count; c++)
            {
                List<object> ra = JsonUtil.GetList(cat[c], "assets");
                if (ra != null)
                {
                    for (int i = 0; i < ra.Count; i++)
                    {
                        Dictionary<string, object> a = ra[i] as Dictionary<string, object>;
                        if (a != null) cachedAssets.Add(a);
                    }
                }
            }
            for (int i = 0; i < originalHistory.Count; i++)
            {
                Dictionary<string, object> r = originalHistory[i] as Dictionary<string, object>;
                if (r != null)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                    d["url"] = JsonUtil.GetString(r, "url", "");
                    d["identity"] = JsonUtil.GetString(r, "identity", "");
                    cachedAssets.Add(d);
                }
            }
            HashSet<string> seenDiscards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < cachedAssets.Count; i++)
            {
                string url = JsonUtil.GetString(cachedAssets[i], "url", "");
                if (!string.IsNullOrEmpty(url))
                {
                    try
                    {
                        string id = cachedAssets[i].ContainsKey("identity")
                            ? JsonUtil.GetString(cachedAssets[i], "identity", "")
                            : GitHubBackend.AssetIdentity(cachedAssets[i]);
                        if (!seenDiscards.Add(url + "\n" + (id ?? ""))) continue;
                        DownloadEngine.Discard(url, id, null);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex.Message);
                    }
                }
            }
            return copy;
        }
    }
}
