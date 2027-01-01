using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

        private static List<string> InstallationFiles(string root, string content, List<string> files, List<string> protectedPrefixes,
            Dictionary<string, Dictionary<string, object>> records, string repositoryLower, out List<string> replacements)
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
            replacements = new List<string>();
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
                bool exists = File.Exists(target);
                if ((exists || Directory.Exists(target)) && IsProtected(key, protectedPrefixes))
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
                if (exists) replacements.Add(rel);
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

                    // A null scope matches the entire directory, including unrelated applications.
                    List<string> processScope;
                    files = InstallationFiles(root, content, files, protectedList, records, repoLower, out processScope);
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

                    using (processScope.Count == 0 ? null : new ProcessServiceHelper.PausedServicesScope(root, processScope, report))
                    {
                        if (processScope.Count > 0)
                        {
                            List<int> stopped = ProcessServiceHelper.StopDirectoryProcesses(root, 10, processScope);
                            if (stopped.Count > 0 && report != null)
                            {
                                report(82, "已关闭本次更新文件对应的运行程序：" + string.Join(", ", stopped));
                            }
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

        private static Dictionary<string, object> ReadMetadata(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            try
            {
                string metaPath = Path.Combine(directory, MetadataFilename);
                if (!File.Exists(metaPath)) return null;
                return JsonUtil.ParseDict(File.ReadAllText(metaPath, Encoding.UTF8));
            }
            catch { return null; }
        }

        internal static void MigrateRepository(string directory, string repository,
            Func<string, string> resolveRedirect, Action<string> log)
        {
            var data = ReadMetadata(directory);
            if (data == null) return;
            var records = SoftwareRecords(data);
            if (records.ContainsKey(repository)) return;

            foreach (var record in records.Values)
            {
                string old = JsonUtil.GetString(record, "repository", "");
                if (!string.Equals(resolveRedirect(old), repository, StringComparison.OrdinalIgnoreCase)) continue;

                // 联网确认后再加锁，保留共用目录内其他软件在此期间写入的记录。
                using (new UpdateLock(directory))
                {
                    string path = Path.Combine(directory, MetadataFilename);
                    data = JsonUtil.ParseDict(File.ReadAllText(path, Encoding.UTF8));
                    records = SoftwareRecords(data);
                    Dictionary<string, object> installed;
                    if (records.ContainsKey(repository) || !records.TryGetValue(old, out installed)) return;
                    records.Remove(old);
                    installed["repository"] = repository;
                    records[repository.ToLowerInvariant()] = installed;
                    var software = new Dictionary<string, object>();
                    foreach (var pair in records) software[pair.Key] = pair.Value;
                    data["software"] = software;
                    string top = NonEmpty(JsonUtil.GetString(data, "repository", ""), JsonUtil.GetString(data, "url", ""), JsonUtil.GetString(data, "repo", ""));
                    if (top.Length > 0 && string.Equals(RecordRepository(top), old, StringComparison.OrdinalIgnoreCase))
                        data["repository"] = repository;
                    FileSafety.AtomicWriteText(path, JsonUtil.Stringify(data, false));
                }
                log("已迁移安装记录：" + old + " → " + repository);
                return;
            }
        }

        public static Dictionary<string, string> ReadInstalledMetadata(string directory, IEnumerable<string> excludedRepositories)
        {
            var data = ReadMetadata(directory);
            if (data == null) return null;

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
}
