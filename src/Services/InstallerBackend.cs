using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CpaManager
{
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
