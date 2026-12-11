using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CpaManager
{
    public sealed class SearchResult
    {
        public List<CatalogEntry> Entries;
        public int TotalCount;
    }

    public static class GitHubBackend
    {
        public const double SearchIntervalSeconds = 1.5;
        private static readonly object SearchLock = new object();
        private static double _lastSearchMono = -1e9;
        private static readonly Stopwatch MonoWatch = Stopwatch.StartNew();

        public const double CatalogCacheTtlSeconds = 600.0;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, KeyValuePair<double, List<Dictionary<string, object>>>> CatalogCache =
            new Dictionary<string, KeyValuePair<double, List<Dictionary<string, object>>>>(StringComparer.Ordinal);

        public static SearchResult SearchRepositories(string query, NetworkRoute route)
        {
            string q = (query ?? "").Trim();
            if (string.IsNullOrEmpty(q))
            {
                SearchResult empty = new SearchResult();
                empty.Entries = new List<CatalogEntry>();
                empty.TotalCount = 0;
                return empty;
            }
            if (q.Length > 256)
            {
                throw new ArgumentException("搜索关键词过长，请缩短后重试。");
            }
            string url = "https://api.github.com/search/repositories?q=" + Uri.EscapeDataString(q) + "&per_page=30";
            lock (SearchLock)
            {
                double now = MonoWatch.Elapsed.TotalSeconds;
                double remaining = SearchIntervalSeconds - (now - _lastSearchMono);
                if (remaining > 0)
                {
                    Thread.Sleep((int)Math.Ceiling(remaining * 1000.0));
                }
                _lastSearchMono = MonoWatch.Elapsed.TotalSeconds;
            }
            string text;
            try
            {
                text = HttpEngine.ReadText(url, route, "CLIProxyAPI-Updater/1.0");
            }
            catch (HttpStatusException hex)
            {
                if (hex.StatusCode == 403 || hex.StatusCode == 429)
                {
                    throw new InvalidOperationException("GitHub 搜索请求受限，请稍后重试。", hex);
                }
                throw;
            }
            Dictionary<string, object> data = JsonUtil.ParseDict(text);
            List<object> items = JsonUtil.GetList(data, "items") ?? new List<object>();
            List<CatalogEntry> entries = new List<CatalogEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                Dictionary<string, object> item = items[i] as Dictionary<string, object>;
                if (item == null) continue;
                try
                {
                    string fullName = JsonUtil.GetString(item, "full_name", "");
                    if (string.IsNullOrEmpty(fullName)) continue;
                    string address = RepositoryUtil.Normalize("https://github.com/" + fullName);
                    string identity = address.ToLowerInvariant();
                    if (!seen.Add(identity)) continue;
                    CatalogEntry entry = new CatalogEntry();
                    entry.Id = "github:" + identity;
                    entry.Name = fullName;
                    entry.Description = JsonUtil.GetString(item, "description", "") ?? "";
                    if (string.IsNullOrEmpty(entry.Description)) entry.Description = "暂无项目说明";
                    entry.Repository = address;
                    entry.Categories = new List<string> { "GitHub" };
                    entries.Add(entry);
                }
                catch { }
            }
            SearchResult res = new SearchResult();
            res.Entries = entries;
            res.TotalCount = JsonUtil.GetInt(data, "total_count", entries.Count);
            return res;
        }

        public static bool IsRateLimited(Exception ex)
        {
            HttpStatusException hex = ex as HttpStatusException;
            if (hex != null && (hex.StatusCode == 403 || hex.StatusCode == 429)) return true;
            string msg = (ex != null ? ex.Message : "").ToLowerInvariant();
            return msg.Contains("403") || msg.Contains("rate limit") || msg.Contains("rate_limit");
        }

        private static double UnixSecondsNow()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        public static List<Dictionary<string, object>> GetCachedCatalog(string repo, bool includePrerelease, double? maxAge)
        {
            string key;
            try
            {
                key = RepositoryUtil.Normalize(repo).ToLowerInvariant() + ":" + (includePrerelease ? "1" : "0");
            }
            catch { return null; }
            lock (CacheLock)
            {
                KeyValuePair<double, List<Dictionary<string, object>>> entry;
                if (CatalogCache.TryGetValue(key, out entry))
                {
                    if (!maxAge.HasValue || (UnixSecondsNow() - entry.Key < maxAge.Value))
                    {
                        if (ValidCatalog(entry.Value, repo)) return new List<Dictionary<string, object>>(entry.Value);
                    }
                }
            }
            return null;
        }

        public static void SetCachedCatalog(string repo, List<Dictionary<string, object>> catalog, bool includePrerelease, double? timestamp)
        {
            if (!ValidCatalog(catalog, repo)) return;
            string key;
            try
            {
                key = RepositoryUtil.Normalize(repo).ToLowerInvariant() + ":" + (includePrerelease ? "1" : "0");
            }
            catch { return; }
            double ts = timestamp.HasValue ? timestamp.Value : UnixSecondsNow();
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>(catalog);
            lock (CacheLock)
            {
                CatalogCache[key] = new KeyValuePair<double, List<Dictionary<string, object>>>(ts, copy);
            }
        }

        public static void ClearCatalogCache(string repo)
        {
            lock (CacheLock)
            {
                if (repo == null)
                {
                    CatalogCache.Clear();
                    return;
                }
                try
                {
                    string prefix = RepositoryUtil.Normalize(repo).ToLowerInvariant() + ":";
                    CatalogCache.Remove(prefix + "0");
                    CatalogCache.Remove(prefix + "1");
                }
                catch { }
            }
        }

        public static long? ParseAssetSize(string sizeStr)
        {
            if (string.IsNullOrWhiteSpace(sizeStr)) return null;
            Match m = Regex.Match(sizeStr.Trim(), @"^([\d.]+)\s*([A-Za-z]+)");
            if (!m.Success) return null;
            double val;
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return null;
            string unit = m.Groups[2].Value.ToUpperInvariant();
            double mult = 1;
            if (unit == "KB") mult = 1024.0;
            else if (unit == "MB") mult = 1024.0 * 1024.0;
            else if (unit == "GB") mult = 1024.0 * 1024.0 * 1024.0;
            else if (unit == "TB") mult = 1024.0 * 1024.0 * 1024.0 * 1024.0;
            return (long)(val * mult);
        }

        private static string CanonicalReleaseRepo(string repo, string candidateUrl)
        {
            if (string.IsNullOrEmpty(candidateUrl)) return null;
            Uri uri;
            if (!Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out uri) ||
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string[] parts = uri.AbsolutePath.Trim('/').Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !string.Equals(parts[2], "releases", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string resolved = RepositoryUtil.TryExtractGitHubRepo(candidateUrl);
            if (string.IsNullOrEmpty(resolved) || string.Equals(resolved, repo, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return resolved;
        }

        public static List<Dictionary<string, object>> ScrapeExpandedAssets(string repo, string tag, NetworkRoute route)
        {
            return ScrapeExpandedAssets(repo, tag, route, null);
        }

        private static List<Dictionary<string, object>> ScrapeExpandedAssets(string repo, string tag, NetworkRoute route, string fetchRepo)
        {
            string repoUrl = RepositoryUtil.Normalize(repo);
            string targetRepo = !string.IsNullOrEmpty(fetchRepo) ? RepositoryUtil.Normalize(fetchRepo) : repoUrl;
            string ownerRepo = targetRepo.Substring("https://github.com/".Length).Trim('/');
            string url = "https://github.com/" + ownerRepo + "/releases/expanded_assets/" + Uri.EscapeDataString(tag);
            string content;
            string finalUrl;
            try
            {
                content = HttpEngine.ReadText(url, route, "CLIProxyAPI-Updater/1.0", out finalUrl);
            }
            catch
            {
                return new List<Dictionary<string, object>>();
            }
            string canonicalRepo = CanonicalReleaseRepo(repoUrl, finalUrl);
            if (string.IsNullOrEmpty(canonicalRepo) && !string.Equals(targetRepo, repoUrl, StringComparison.OrdinalIgnoreCase))
            {
                canonicalRepo = targetRepo;
            }
            MatchCollection items = Regex.Matches(content, @"<li[^>]*class=""[^""]*Box-row[^""]*""[^>]*>(.*?)</li>", RegexOptions.Singleline);
            List<Dictionary<string, object>> assets = new List<Dictionary<string, object>>();
            for (int i = 0; i < items.Count; i++)
            {
                string li = items[i].Groups[1].Value;
                Match m = Regex.Match(li, @"href=""(?<path>/[^""]+/releases/download/[^""]+/(?<name>[^""]+))""");
                if (!m.Success) continue;
                string path = m.Groups["path"].Value;
                string name = WebUtility.HtmlDecode(m.Groups["name"].Value);
                string assetUrl = "https://github.com" + path;
                if (!AssetUrlMatches(assetUrl, repoUrl) &&
                    (string.IsNullOrEmpty(canonicalRepo) || !AssetUrlMatches(assetUrl, canonicalRepo)))
                {
                    continue;
                }
                Match digestM = Regex.Match(li, @"sha256:([0-9a-fA-F]{64})");
                string digest = digestM.Success ? digestM.Groups[1].Value.ToLowerInvariant() : "";
                Match sizeM = Regex.Match(li, @">\s*([\d.]+\s*(?:[KMGTP]?B|Bytes))\s*</span>", RegexOptions.IgnoreCase);
                long? size = sizeM.Success ? ParseAssetSize(sizeM.Groups[1].Value) : null;
                Dictionary<string, object> asset = new Dictionary<string, object>(StringComparer.Ordinal);
                asset["name"] = name;
                asset["url"] = assetUrl;
                asset["digest"] = digest;
                asset["size"] = size.HasValue ? (object)size.Value : null;
                asset["id"] = null;
                asset["updated_at"] = null;
                assets.Add(asset);
            }
            return assets;
        }

        public static Dictionary<string, object> ScrapeLatestRelease(string value, NetworkRoute route)
        {
            string repo = RepositoryUtil.Normalize(value);
            string ownerRepo = repo.Substring("https://github.com/".Length).Trim('/');
            string releasesUrl = "https://github.com/" + ownerRepo + "/releases/latest";
            string htmlText;
            string finalUrl;
            try
            {
                htmlText = HttpEngine.ReadText(releasesUrl, route, "CLIProxyAPI-Updater/1.0", out finalUrl);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法通过网页获取 Release 列表。", ex);
            }
            string canonicalRepo = CanonicalReleaseRepo(repo, finalUrl);
            string effectiveRepo = canonicalRepo ?? repo;
            string effectiveOwnerRepo = effectiveRepo.Substring("https://github.com/".Length).Trim('/');
            Match tagMatch = Regex.Match(htmlText, @"/" + Regex.Escape(effectiveOwnerRepo) + @"/releases/tag/([^""\s<>/?#]+)", RegexOptions.IgnoreCase);
            if (!tagMatch.Success) tagMatch = Regex.Match(htmlText, @"/" + Regex.Escape(effectiveOwnerRepo) + @"/releases/expanded_assets/([^""\s<>]+)", RegexOptions.IgnoreCase);
            if (!tagMatch.Success) tagMatch = Regex.Match(htmlText, @"/releases/tag/([^""\s<>/?#]+)");
            if (!tagMatch.Success)
            {
                throw new InvalidOperationException("无法通过网页识别最新版本。");
            }
            string tag = Uri.UnescapeDataString(tagMatch.Groups[1].Value);
            Match bodyM = Regex.Match(htmlText, @"data-test-selector=""body-content""[^>]*>(.*?)</div>", RegexOptions.Singleline);
            if (!bodyM.Success) bodyM = Regex.Match(htmlText, @"class=""markdown-body[^""]*""[^>]*>(.*?)</div>", RegexOptions.Singleline);
            string notes = bodyM.Success ? WebUtility.HtmlDecode(Regex.Replace(bodyM.Groups[1].Value, @"<[^>]+>", "")).Trim() : "暂无更新说明。";

            List<Dictionary<string, object>> assets = ScrapeExpandedAssets(repo, tag, route, effectiveRepo);
            if (assets.Count == 0)
            {
                throw new InvalidOperationException("此仓库的最新正式 Release 没有可下载附件。");
            }
            Dictionary<string, object> rel = new Dictionary<string, object>(StringComparer.Ordinal);
            rel["repository"] = repo;
            if (!string.IsNullOrEmpty(canonicalRepo)) rel["canonical_repository"] = canonicalRepo;
            rel["tag"] = tag;
            rel["assets"] = ConvertAssetsToObjectList(assets);
            rel["notes"] = notes;
            rel["prerelease"] = false;
            return rel;
        }

        private sealed class ScrapedTagInfo
        {
            public string Tag;
            public bool IsPre;
            public string Notes;
        }

        public static List<Dictionary<string, object>> ScrapeReleaseCatalog(string value, NetworkRoute route, bool includePrerelease, int limit)
        {
            string repo = RepositoryUtil.Normalize(value);
            string ownerRepo = repo.Substring("https://github.com/".Length).Trim('/');
            string releasesUrl = "https://github.com/" + ownerRepo + "/releases";
            string finalUrl;
            string content = HttpEngine.ReadText(releasesUrl, route, "CLIProxyAPI-Updater/1.0", out finalUrl);
            string canonicalRepo = CanonicalReleaseRepo(repo, finalUrl);
            string effectiveRepo = canonicalRepo ?? repo;
            string effectiveOwnerRepo = effectiveRepo.Substring("https://github.com/".Length).Trim('/');

            MatchCollection sections = Regex.Matches(content, @"<section[^>]*aria-labelledby=""[^""]*""[^>]*>(.*?)</section>", RegexOptions.Singleline);
            if (sections.Count == 0)
            {
                sections = Regex.Matches(content, @"(<div[^>]*class=""[^""]*release[^""]*""[^>]*>.*?)(?=<div[^>]*class=""[^""]*release[^""]*""|$)", RegexOptions.Singleline);
            }

            List<ScrapedTagInfo> infos = new List<ScrapedTagInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            if (sections.Count > 0)
            {
                for (int i = 0; i < sections.Count; i++)
                {
                    string s = sections[i].Groups[1].Value;
                    Match tm = Regex.Match(s, @"/releases/tag/([^""\s<>/?#]+)");
                    if (!tm.Success) tm = Regex.Match(s, @"/" + Regex.Escape(effectiveOwnerRepo) + @"/releases/expanded_assets/([^""\s<>]+)", RegexOptions.IgnoreCase);
                    if (!tm.Success) continue;
                    string tag = tm.Groups[1].Value;
                    if (!seen.Add(tag)) continue;
                    bool isPre = Regex.IsMatch(s, @"Pre-release", RegexOptions.IgnoreCase);
                    Match bm = Regex.Match(s, @"data-test-selector=""body-content""[^>]*>(.*?)</div>", RegexOptions.Singleline);
                    if (!bm.Success) bm = Regex.Match(s, @"class=""markdown-body[^""]*""[^>]*>(.*?)</div>", RegexOptions.Singleline);
                    string notes = bm.Success ? Regex.Replace(bm.Groups[1].Value, @"<[^>]+>", "").Trim() : "暂无更新说明。";
                    ScrapedTagInfo info = new ScrapedTagInfo();
                    info.Tag = tag;
                    info.IsPre = isPre;
                    info.Notes = notes;
                    infos.Add(info);
                }
            }
            else
            {
                MatchCollection tagsRaw = Regex.Matches(content, @"/" + Regex.Escape(effectiveOwnerRepo) + @"/releases/expanded_assets/([^""\s<>]+)", RegexOptions.IgnoreCase);
                for (int i = 0; i < tagsRaw.Count; i++)
                {
                    string tag = tagsRaw[i].Groups[1].Value;
                    if (!seen.Add(tag)) continue;
                    ScrapedTagInfo info = new ScrapedTagInfo();
                    info.Tag = tag;
                    info.IsPre = false;
                    info.Notes = "暂无更新说明。";
                    infos.Add(info);
                }
            }

            if (infos.Count == 0)
            {
                throw new InvalidOperationException("无法通过网页解析 Release 列表。");
            }

            List<ScrapedTagInfo> filtered = new List<ScrapedTagInfo>();
            for (int i = 0; i < infos.Count; i++)
            {
                if (!includePrerelease && infos[i].IsPre) continue;
                filtered.Add(infos[i]);
            }
            if (filtered.Count == 0) filtered = infos;

            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            int take = Math.Min(limit, filtered.Count);
            for (int i = 0; i < take; i++)
            {
                try
                {
                    List<Dictionary<string, object>> assets = ScrapeExpandedAssets(repo, filtered[i].Tag, route, effectiveRepo);
                    if (assets.Count > 0)
                    {
                        Dictionary<string, object> rel = new Dictionary<string, object>(StringComparer.Ordinal);
                        rel["repository"] = repo;
                        if (!string.IsNullOrEmpty(canonicalRepo)) rel["canonical_repository"] = canonicalRepo;
                        rel["tag"] = filtered[i].Tag;
                        rel["assets"] = ConvertAssetsToObjectList(assets);
                        rel["notes"] = filtered[i].Notes;
                        rel["prerelease"] = filtered[i].IsPre;
                        result.Add(rel);
                    }
                }
                catch { }
            }
            if (result.Count == 0)
            {
                throw new InvalidOperationException("此仓库没有可下载附件的 Release。");
            }
            PromoteBestPrerelease(result, includePrerelease);
            return result;
        }

        private static readonly Regex PreviewTagRegex = new Regex(
            @"(?<![a-z0-9])(?:pre|preview|alpha|beta|rc|nightly|canary|rolling|dev|snapshot)(?![a-z0-9])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsReleasePreview(Dictionary<string, object> release, string fallbackTag)
        {
            if (release != null)
            {
                bool explicitPre;
                if (JsonUtil.TryGetExactBool(release, "prerelease", out explicitPre))
                {
                    return explicitPre;
                }
            }
            string tag = release != null ? JsonUtil.GetString(release, "tag", "") : "";
            if (string.IsNullOrWhiteSpace(tag)) tag = fallbackTag ?? "";
            if (string.IsNullOrWhiteSpace(tag)) return false;

            VersionKey vk = VersionUtil.ParseSemVer(tag);
            if (vk != null && !vk.IsRelease) return true;
            return PreviewTagRegex.IsMatch(tag);
        }

        private static VersionKey ParseComparableReleaseTag(string tag)
        {
            VersionKey k = VersionUtil.ParseSemVer(tag);
            if (k != null) return k;
            return VersionUtil.ParseLooseVer(tag);
        }

        public static void PromoteBestPrerelease(List<Dictionary<string, object>> result, bool includePrerelease)
        {
            if (!includePrerelease || result == null || result.Count <= 1) return;
            VersionKey firstKey = ParseComparableReleaseTag(JsonUtil.GetString(result[0], "tag", ""));
            if (firstKey == null && JsonUtil.GetBool(result[0], "prerelease", false))
            {
                // Preserve newest rolling/unnumbered prerelease published at index 0
                return;
            }
            int bestIndex = 0;
            VersionKey bestKey = firstKey;
            for (int i = 1; i < result.Count; i++)
            {
                VersionKey k = ParseComparableReleaseTag(JsonUtil.GetString(result[i], "tag", ""));
                if (k != null && (bestKey == null || k.CompareTo(bestKey) > 0))
                {
                    bestKey = k;
                    bestIndex = i;
                }
            }
            if (bestIndex > 0)
            {
                Dictionary<string, object> best = result[bestIndex];
                result.RemoveAt(bestIndex);
                result.Insert(0, best);
            }
        }

        public static Dictionary<string, object> Releases(string value, NetworkRoute route)
        {
            string repo = RepositoryUtil.Normalize(value);
            string ownerRepo = repo.Substring("https://github.com/".Length);
            try
            {
                string text = HttpEngine.ReadText("https://api.github.com/repos/" + ownerRepo + "/releases/latest", route, "CLIProxyAPI-Updater/1.0");
                Dictionary<string, object> data = JsonUtil.ParseDict(text);
                return ReleaseData(repo, data);
            }
            catch (Exception ex)
            {
                if (IsRateLimited(ex))
                {
                    return ScrapeLatestRelease(repo, route);
                }
                throw;
            }
        }

        public static List<Dictionary<string, object>> ReleaseCatalog(string value, NetworkRoute route, bool includePrerelease, double? maxAge, bool force)
        {
            string repo = RepositoryUtil.Normalize(value);
            if (!force && maxAge.HasValue)
            {
                List<Dictionary<string, object>> cached = GetCachedCatalog(repo, includePrerelease, maxAge);
                if (cached != null)
                {
                    if (route != null && route.Report != null)
                    {
                        route.Report(null, "命中版本缓存：" + repo + "，跳过联网查询。");
                    }
                    return cached;
                }
            }

            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string ownerRepo = repo.Substring("https://github.com/".Length);
            List<object> data;
            try
            {
                string text = HttpEngine.ReadText("https://api.github.com/repos/" + ownerRepo + "/releases?per_page=100", route, "CLIProxyAPI-Updater/1.0");
                data = JsonUtil.Parse(text) as List<object>;
                if (data == null) data = new List<object>();
            }
            catch (Exception ex)
            {
                if (IsRateLimited(ex))
                {
                    List<Dictionary<string, object>> scraped = ScrapeReleaseCatalog(repo, route, includePrerelease, 10);
                    SetCachedCatalog(repo, scraped, includePrerelease, null);
                    return scraped;
                }
                throw;
            }

            for (int i = 0; i < data.Count; i++)
            {
                Dictionary<string, object> item = data[i] as Dictionary<string, object>;
                if (item == null) continue;
                if (JsonUtil.GetBool(item, "draft", false)) continue;
                bool isPre = JsonUtil.GetBool(item, "prerelease", false);
                if (!includePrerelease && isPre) continue;
                string tagName = JsonUtil.GetString(item, "tag_name", "");
                if (seen.Contains(tagName)) continue;
                try
                {
                    Dictionary<string, object> rel = ReleaseData(repo, item);
                    rel["prerelease"] = isPre;
                    result.Add(rel);
                    seen.Add(tagName);
                }
                catch { }
            }

            if (result.Count == 0 && !includePrerelease)
            {
                try
                {
                    Dictionary<string, object> latest = Releases(value, route);
                    result.Add(latest);
                }
                catch (Exception ex)
                {
                    if (IsRateLimited(ex))
                    {
                        List<Dictionary<string, object>> scraped = ScrapeReleaseCatalog(repo, route, includePrerelease, 10);
                        SetCachedCatalog(repo, scraped, includePrerelease, null);
                        return scraped;
                    }
                    throw;
                }
            }

            if (result.Count == 0)
            {
                throw new InvalidOperationException("此仓库没有可下载附件的 Release。");
            }
            PromoteBestPrerelease(result, includePrerelease);
            SetCachedCatalog(repo, result, includePrerelease, null);
            return result;
        }

        public static bool AssetUrlMatches(string url, string repo)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string[] parts = uri.AbsolutePath.Split('/');
            string normRepo = RepositoryUtil.Normalize(repo);
            Uri repoUri = new Uri(normRepo);
            string[] expected = repoUri.AbsolutePath.Split('/');
            if (parts.Length < 6 || expected.Length < 3) return false;
            return string.Equals(parts[1], expected[1], StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(parts[2], expected[2], StringComparison.OrdinalIgnoreCase) &&
                   parts[3] == "releases" && parts[4] == "download";
        }

        public static bool ValidRelease(object value, string repo)
        {
            Dictionary<string, object> dict = value as Dictionary<string, object>;
            if (dict == null) return false;
            string source;
            try
            {
                source = RepositoryUtil.Normalize(JsonUtil.GetString(dict, "repository", null));
                if (!string.IsNullOrEmpty(repo) && !string.Equals(source, RepositoryUtil.Normalize(repo), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch { return false; }

            string canonical = null;
            object canonicalObj;
            if (dict.TryGetValue("canonical_repository", out canonicalObj) && canonicalObj != null)
            {
                string canonicalStr = canonicalObj as string;
                if (canonicalStr == null) return false;
                if (!string.IsNullOrEmpty(canonicalStr))
                {
                    try { canonical = RepositoryUtil.Normalize(canonicalStr); }
                    catch { return false; }
                }
            }

            string tag = JsonUtil.GetString(dict, "tag", "");
            if (string.IsNullOrEmpty(tag)) return false;
            object notesObj;
            if (!dict.TryGetValue("notes", out notesObj) || !(notesObj is string)) return false;
            List<object> assets = JsonUtil.GetList(dict, "assets");
            if (assets == null) return false;
            for (int i = 0; i < assets.Count; i++)
            {
                Dictionary<string, object> a = assets[i] as Dictionary<string, object>;
                if (a == null) return false;
                string name = JsonUtil.GetString(a, "name", "");
                if (string.IsNullOrEmpty(name)) return false;
                string assetUrl = JsonUtil.GetString(a, "url", "");
                if (!AssetUrlMatches(assetUrl, source) &&
                    (string.IsNullOrEmpty(canonical) || !AssetUrlMatches(assetUrl, canonical)))
                {
                    return false;
                }
                object sizeObj;
                if (a.TryGetValue("size", out sizeObj) && sizeObj != null)
                {
                    if (!(sizeObj is long || sizeObj is int) || Convert.ToInt64(sizeObj, CultureInfo.InvariantCulture) < 0)
                    {
                        return false;
                    }
                }
                object digestObj;
                if (a.TryGetValue("digest", out digestObj) && digestObj != null && !(digestObj is string))
                {
                    return false;
                }
            }
            return true;
        }

        public static bool ValidCatalog(object value, string repo)
        {
            List<object> objList = value as List<object>;
            if (objList != null)
            {
                if (objList.Count == 0) return false;
                for (int i = 0; i < objList.Count; i++)
                {
                    if (!ValidRelease(objList[i], repo)) return false;
                }
                return true;
            }
            List<Dictionary<string, object>> dictList = value as List<Dictionary<string, object>>;
            if (dictList != null)
            {
                if (dictList.Count == 0) return false;
                for (int i = 0; i < dictList.Count; i++)
                {
                    if (!ValidRelease(dictList[i], repo)) return false;
                }
                return true;
            }
            return false;
        }

        public static Dictionary<string, object> ReleaseData(string repo, Dictionary<string, object> data)
        {
            string htmlUrl = JsonUtil.GetString(data, "html_url", "");
            string canonical = CanonicalReleaseRepo(repo, htmlUrl);
            List<object> rawAssets = JsonUtil.GetList(data, "assets") ?? new List<object>();
            List<object> assets = new List<object>();
            for (int i = 0; i < rawAssets.Count; i++)
            {
                Dictionary<string, object> item = rawAssets[i] as Dictionary<string, object>;
                if (item == null) continue;
                string name = JsonUtil.GetString(item, "name", "");
                string url = JsonUtil.GetString(item, "browser_download_url", "");
                bool urlOk = AssetUrlMatches(url, repo) || (!string.IsNullOrEmpty(canonical) && AssetUrlMatches(url, canonical));
                if (!string.IsNullOrEmpty(name) && urlOk)
                {
                    Dictionary<string, object> a = new Dictionary<string, object>(StringComparer.Ordinal);
                    a["name"] = name;
                    a["url"] = url;
                    a["digest"] = JsonUtil.GetString(item, "digest", "") ?? "";
                    object sizeVal;
                    a["size"] = item.TryGetValue("size", out sizeVal) ? sizeVal : null;
                    object idVal;
                    a["id"] = item.TryGetValue("id", out idVal) ? idVal : null;
                    object updVal;
                    a["updated_at"] = item.TryGetValue("updated_at", out updVal) ? updVal : null;
                    assets.Add(a);
                }
            }
            string tagName = JsonUtil.GetString(data, "tag_name", "");
            if (string.IsNullOrEmpty(tagName) || assets.Count == 0)
            {
                throw new InvalidOperationException("此仓库的最新正式 Release 没有可下载附件。");
            }
            Dictionary<string, object> res = new Dictionary<string, object>(StringComparer.Ordinal);
            res["repository"] = repo;
            if (!string.IsNullOrEmpty(canonical))
            {
                res["canonical_repository"] = canonical;
            }
            res["tag"] = tagName;
            res["assets"] = assets;
            string body = JsonUtil.GetString(data, "body", "");
            res["notes"] = string.IsNullOrEmpty(body) ? "暂无更新说明。" : body;
            return res;
        }

        private static List<object> ConvertAssetsToObjectList(List<Dictionary<string, object>> list)
        {
            List<object> res = new List<object>(list.Count);
            for (int i = 0; i < list.Count; i++) res.Add(list[i]);
            return res;
        }

        public sealed class AssetScoreKey : IComparable<AssetScoreKey>
        {
            public int Mismatch;
            public int ArchRank;
            public int PackageRank;
            public int PlatformRank;
            public bool IsPortable;
            public string Name;

            public int CompareTo(AssetScoreKey other)
            {
                if (Mismatch != other.Mismatch) return Mismatch.CompareTo(other.Mismatch);
                if (IsPortable)
                {
                    if (ArchRank != other.ArchRank) return ArchRank.CompareTo(other.ArchRank);
                    if (PackageRank != other.PackageRank) return PackageRank.CompareTo(other.PackageRank);
                    if (PlatformRank != other.PlatformRank) return PlatformRank.CompareTo(other.PlatformRank);
                }
                else
                {
                    if (PlatformRank != other.PlatformRank) return PlatformRank.CompareTo(other.PlatformRank);
                    if (ArchRank != other.ArchRank) return ArchRank.CompareTo(other.ArchRank);
                    if (PackageRank != other.PackageRank) return PackageRank.CompareTo(other.PackageRank);
                }
                return string.CompareOrdinal(Name, other.Name);
            }
        }

        private static readonly Regex TokenSplitRegex = new Regex(@"[-_\s()]+", RegexOptions.Compiled);
        private static readonly Regex ForeignOsRegex = new Regex(@"(?<![a-z0-9])(?:linux|darwin|macos|osx|android|freebsd|ubuntu|unix)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex WindowsOsRegex = new Regex(@"(?<![a-z0-9])(?:windows|win|win32|win64)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex Arm64Regex = new Regex(@"(?<![a-z0-9])(?:arm64|aarch64|armv8a?)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex Amd64Regex = new Regex(@"(?<![a-z0-9])(?:amd64|x64|x86[_-]64|intel64|win64)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex X86Regex = new Regex(@"(?<![a-z0-9])(?:x86|i[3-6]86|ia32|x32|win32)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex Arm32Regex = new Regex(@"(?<![a-z0-9])(?:arm|armv7|armhf)(?![a-z0-9])", RegexOptions.Compiled);
        private static readonly Regex InstallerMarkRegex = new Regex(@"(?<![a-z0-9])(?:setup|installer|install)(?![a-z0-9])", RegexOptions.Compiled);

        public static AssetScoreKey AssetScore(Dictionary<string, object> asset, string mode, string native)
        {
            string name = JsonUtil.GetString(asset, "name", "").ToLowerInvariant();
            int lastDot = name.LastIndexOf('.');
            string stem = lastDot > 0 ? name.Substring(0, lastDot) : name;
            string[] splitTokens = TokenSplitRegex.Split(stem);
            HashSet<string> tokens = new HashSet<string>(splitTokens, StringComparer.Ordinal);

            bool foreign = ForeignOsRegex.IsMatch(stem);
            bool windows = WindowsOsRegex.IsMatch(stem) || name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".msi", StringComparison.Ordinal);

            string architecture = null;
            if (Arm64Regex.IsMatch(stem)) architecture = "arm64";
            else if (Amd64Regex.IsMatch(stem) || tokens.Contains("64") || tokens.Contains("amd")) architecture = "amd64";
            else if (X86Regex.IsMatch(stem) || tokens.Contains("86") || tokens.Contains("32")) architecture = "x86";
            else if (Arm32Regex.IsMatch(stem)) architecture = "arm32";

            bool compatible = architecture == null || architecture == native || ((native == "amd64" || native == "arm64") && architecture == "x86");
            int archRank = (architecture == native) ? 0 : (architecture == null ? 1 : 2);
            bool installer = InstallerMarkRegex.IsMatch(stem) || name.EndsWith(".msi", StringComparison.Ordinal);
            int packageRank = (mode == "安装器")
                ? (installer ? 0 : 1)
                : (installer ? 2 : (name.EndsWith(".zip", StringComparison.Ordinal) ? 0 : 1));

            AssetScoreKey key = new AssetScoreKey();
            key.Mismatch = (foreign || !compatible) ? 1 : 0;
            key.ArchRank = archRank;
            key.PackageRank = packageRank;
            key.PlatformRank = windows ? 0 : 1;
            key.IsPortable = (mode == "便携安装");
            key.Name = name;
            return key;
        }

        public static List<Dictionary<string, object>> Candidates(Dictionary<string, object> release, string mode)
        {
            List<object> assets = JsonUtil.GetList(release, "assets");
            List<Dictionary<string, object>> matched = new List<Dictionary<string, object>>();
            if (assets == null) return matched;
            string native = RuntimeInfo.WindowsArchitecture();
            for (int i = 0; i < assets.Count; i++)
            {
                Dictionary<string, object> a = assets[i] as Dictionary<string, object>;
                if (a == null) continue;
                string lower = JsonUtil.GetString(a, "name", "").ToLowerInvariant();
                bool ok = (mode == "安装器")
                    ? (lower.EndsWith(".exe", StringComparison.Ordinal) || lower.EndsWith(".msi", StringComparison.Ordinal))
                    : (lower.EndsWith(".zip", StringComparison.Ordinal) || lower.EndsWith(".exe", StringComparison.Ordinal));
                if (ok) matched.Add(a);
            }
            matched.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return AssetScore(a, mode, native).CompareTo(AssetScore(b, mode, native));
            });
            return matched;
        }

        public static Dictionary<string, object> RecommendedAsset(List<Dictionary<string, object>> assets, string mode)
        {
            if (assets == null || assets.Count == 0) return null;
            string native = RuntimeInfo.WindowsArchitecture();
            Dictionary<string, object> best = assets[0];
            AssetScoreKey bestScore = AssetScore(best, mode, native);
            for (int i = 1; i < assets.Count; i++)
            {
                AssetScoreKey s = AssetScore(assets[i], mode, native);
                if (s.CompareTo(bestScore) < 0)
                {
                    best = assets[i];
                    bestScore = s;
                }
            }
            return bestScore.Mismatch == 0 ? best : null;
        }

        private static string AssetFamily(string name, string tag)
        {
            // Only replace the release version. Architecture, format and build flavour stay in the key.
            const string suffix = @"(?:[-.]?(?:alpha|beta|rc|preview|pre|nightly)[.-]?\d*(?:[.-]\d+)*)?";
            Match version = Regex.Match(tag, @"(?<core>\d+(?:[._-]\d+)+)" + suffix + @"(?:\+[a-z0-9.-]+)?", RegexOptions.IgnoreCase);
            if (!version.Success) version = Regex.Match(tag, @"^v?(?<core>\d+)$", RegexOptions.IgnoreCase);
            if (!version.Success)
                return Regex.Replace(name, @"(?<![a-z0-9])v?\d+(?:\.\d+)+" + suffix + @"(?![a-z0-9])", "{version}", RegexOptions.IgnoreCase);
            string core = version.Groups["core"].Value;
            string full = version.Value.TrimStart('v', 'V');
            string prefix = core.IndexOfAny(new char[] { '.', '-', '_' }) >= 0 ? @"(?<!\d)" : @"(?<![a-z0-9])";
            return Regex.Replace(name, prefix + "v?(?:" + Regex.Escape(full) + "|" + Regex.Escape(core) + @")(?!\d|[.]\d)",
                "{version}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static void RememberAsset(Dictionary<string, object> profile, string name, string tag)
        {
            profile["preferred_asset"] = name;
            profile["preferred_asset_tag"] = tag;
            profile["selected_asset"] = name;
        }

        public static Dictionary<string, object> SelectAsset(Dictionary<string, object> profile, Dictionary<string, object> release,
            List<Dictionary<string, object>> assets, string mode)
        {
            string preferred = JsonUtil.GetString(profile, "preferred_asset", "");
            string name = string.IsNullOrEmpty(preferred) ? JsonUtil.GetString(profile, "selected_asset", "") : preferred;
            if (!string.IsNullOrEmpty(name))
            {
                foreach (var asset in assets)
                    if (string.Equals(JsonUtil.GetString(asset, "name", ""), name, StringComparison.OrdinalIgnoreCase)) return asset;
                string oldTag = string.IsNullOrEmpty(preferred)
                    ? JsonUtil.GetString(profile, "selected_version", JsonUtil.GetString(JsonUtil.GetDict(profile, "release"), "tag", ""))
                    : JsonUtil.GetString(profile, "preferred_asset_tag", "");
                string family = AssetFamily(name, oldTag);
                string tag = JsonUtil.GetString(release, "tag", "");
                foreach (var asset in assets)
                    if (string.Equals(AssetFamily(JsonUtil.GetString(asset, "name", ""), tag), family, StringComparison.OrdinalIgnoreCase)) return asset;
            }
            return string.IsNullOrEmpty(preferred) ? RecommendedAsset(assets, mode) : null;
        }

        public static Dictionary<string, object> SelectPreferredRelease(List<Dictionary<string, object>> catalog, string mode,
            Dictionary<string, object> profile = null)
        {
            if (catalog == null || catalog.Count == 0) return null;
            if (!string.IsNullOrEmpty(JsonUtil.GetString(profile, "preferred_asset", "")))
            {
                foreach (var release in catalog)
                    if (SelectAsset(profile, release, Candidates(release, mode), mode) != null) return release;
            }
            for (int i = 0; i < catalog.Count; i++)
            {
                List<Dictionary<string, object>> cands = Candidates(catalog[i], mode);
                if (RecommendedAsset(cands, mode) != null)
                {
                    return catalog[i];
                }
            }
            for (int i = 0; i < catalog.Count; i++)
            {
                if (Candidates(catalog[i], mode).Count > 0)
                {
                    return catalog[i];
                }
            }
            return catalog[0];
        }

        public static string AssetIdentity(Dictionary<string, object> asset)
        {
            if (asset == null) return "";
            object idVal;
            asset.TryGetValue("id", out idVal);
            string digestVal = JsonUtil.GetString(asset, "digest", "");
            if (idVal == null && string.IsNullOrEmpty(digestVal)) return "";
            object updVal;
            asset.TryGetValue("updated_at", out updVal);
            object sizeVal;
            asset.TryGetValue("size", out sizeVal);
            List<object> list = new List<object>(4);
            list.Add(idVal);
            list.Add(updVal);
            list.Add(digestVal);
            list.Add(sizeVal);
            return JsonUtil.Stringify(list, false);
        }

        public static void Download(Dictionary<string, object> release, Dictionary<string, object> asset, string destination, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, string cacheRoot)
        {
            string unusedDigest;
            Download(release, asset, destination, route, report, cancel, workers, cacheRoot, out unusedDigest);
        }

        public static void Download(Dictionary<string, object> release, Dictionary<string, object> asset, string destination, NetworkRoute route, Action<double?, string> report, DownloadControl cancel, int workers, string cacheRoot, out string computedDigest)
        {
            List<object> relAssets = JsonUtil.GetList(release, "assets");
            bool found = false;
            if (relAssets != null)
            {
                string targetName = JsonUtil.GetString(asset, "name", "");
                string targetUrl = JsonUtil.GetString(asset, "url", "");
                for (int i = 0; i < relAssets.Count; i++)
                {
                    Dictionary<string, object> ra = relAssets[i] as Dictionary<string, object>;
                    if (ra != null && (ReferenceEquals(ra, asset) || (JsonUtil.GetString(ra, "name", "") == targetName && JsonUtil.GetString(ra, "url", "") == targetUrl)))
                    {
                        found = true;
                        break;
                    }
                }
            }
            if (!found) throw new ArgumentException("附件不属于当前 Release。");

            string downloadedDigest = GitHubMirrorUtil.DownloadFallback<string>(route, report, delegate(NetworkRoute activeRoute)
            {
                string assetName = JsonUtil.GetString(asset, "name", "");
                string assetUrl = JsonUtil.GetString(asset, "url", "");
                if (report != null)
                {
                    report(null, string.Format(CultureInfo.InvariantCulture, "准备下载：{0} | 发布版本={1} | 目标={2}",
                        assetName, JsonUtil.GetString(release, "tag", "未知"), destination));
                }
                string identity = AssetIdentity(asset);
                string digest = DownloadEngine.Fetch(assetUrl, destination, report, activeRoute, cancel, cacheRoot, identity, workers);
                if (cancel != null) cancel.CheckCancel();

                string expected = null;
                string rawDigest = JsonUtil.GetString(asset, "digest", "");
                if (!string.IsNullOrEmpty(rawDigest))
                {
                    Match m = Regex.Match(rawDigest, @"^(?:sha256:)?([a-fA-F0-9]{64})$");
                    if (m.Success) expected = m.Groups[1].Value;
                }
                if (expected == null && relAssets != null)
                {
                    List<Dictionary<string, object>> sums = new List<Dictionary<string, object>>();
                    for (int i = 0; i < relAssets.Count; i++)
                    {
                        Dictionary<string, object> ra = relAssets[i] as Dictionary<string, object>;
                        if (ra == null) continue;
                        string rn = JsonUtil.GetString(ra, "name", "").ToLowerInvariant();
                        if (rn == "checksums.txt" || rn == "sha256sums.txt" || rn == "sha256sums" || rn == "sha256sum.txt")
                        {
                            sums.Add(ra);
                        }
                    }
                    if (sums.Count == 1)
                    {
                        string text = HttpEngine.ReadText(JsonUtil.GetString(sums[0], "url", ""), activeRoute, "CLIProxyAPI-Updater/1.0", cancel);
                        MatchCollection matches = Regex.Matches(text, @"^([a-fA-F0-9]{64})\s+\*?(?:\./)?" + Regex.Escape(assetName) + @"\s*$", RegexOptions.Multiline);
                        if (matches.Count != 1)
                        {
                            throw new InvalidOperationException("校验文件缺少所选附件的唯一 SHA256。");
                        }
                        expected = matches[0].Groups[1].Value;
                    }
                }
                if (report != null)
                {
                    report(null, string.Format(CultureInfo.InvariantCulture, "SHA256：实际={0}；发布者预期={1}", digest, expected ?? "未提供"));
                }
                if (expected != null && !string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase))
                {
                    DownloadEngine.Discard(assetUrl, identity, cacheRoot);
                    throw new InvalidOperationException("SHA256 校验失败，已取消安装。");
                }
                if (cancel != null) cancel.CheckCancel();
                if (report != null)
                {
                    report(75.0, expected != null ? "SHA256 校验通过。" : "发布者未提供可识别的 SHA256，已完成下载。");
                }
                return digest;
            });
            computedDigest = downloadedDigest;
        }
    }

    public sealed class ReleaseCache
    {
        private sealed class CacheItem
        {
            public double Timestamp;
            public List<Dictionary<string, object>> Catalog;
        }

        public string DirectoryPath { get; private set; }
        private readonly object _lock = new object();
        private readonly Dictionary<string, CacheItem> _items = new Dictionary<string, CacheItem>(StringComparer.Ordinal);
        private readonly HashSet<string> _dirty = new HashSet<string>(StringComparer.Ordinal);

        public bool IsDirty { get { lock (_lock) { return _dirty.Count > 0; } } }

        public ReleaseCache(string directory)
        {
            DirectoryPath = string.IsNullOrEmpty(directory) ? null : Path.GetFullPath(directory);
        }

        public string Key(string repo, bool includePrerelease)
        {
            string suffix = includePrerelease ? ":prerelease" : "";
            return (RepositoryUtil.Normalize(repo) + suffix).ToLowerInvariant();
        }

        public string FilePathForKey(string key)
        {
            return Path.Combine(DirectoryPath, FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(key)) + ".json");
        }

        private static double UnixNow()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        public List<Dictionary<string, object>> Get(string repo, bool includePrerelease, double? maxAge)
        {
            string key;
            try { key = Key(repo, includePrerelease); }
            catch { return new List<Dictionary<string, object>>(); }

            lock (_lock)
            {
                CacheItem item;
                if (!_items.TryGetValue(key, out item))
                {
                    item = new CacheItem();
                    item.Timestamp = 0;
                    item.Catalog = new List<Dictionary<string, object>>();
                    if (!string.IsNullOrEmpty(DirectoryPath))
                    {
                        string file = FilePathForKey(key);
                        try
                        {
                            if (File.Exists(file))
                            {
                                object parsed = JsonUtil.Parse(File.ReadAllText(file, Encoding.UTF8));
                                double ts = 0;
                                List<object> rawCatalog = null;
                                Dictionary<string, object> dict = parsed as Dictionary<string, object>;
                                if (dict != null && dict.ContainsKey("catalog"))
                                {
                                    rawCatalog = JsonUtil.GetList(dict, "catalog");
                                    ts = JsonUtil.GetDouble(dict, "timestamp") ?? 0.0;
                                }
                                else if (parsed is List<object>)
                                {
                                    rawCatalog = (List<object>)parsed;
                                }
                                if (rawCatalog != null && GitHubBackend.ValidCatalog(rawCatalog, repo))
                                {
                                    List<Dictionary<string, object>> cat = new List<Dictionary<string, object>>(rawCatalog.Count);
                                    for (int i = 0; i < rawCatalog.Count; i++) cat.Add((Dictionary<string, object>)rawCatalog[i]);
                                    item.Timestamp = ts;
                                    item.Catalog = cat;
                                }
                            }
                        }
                        catch { }
                    }
                    _items[key] = item;
                }
                if (maxAge.HasValue && (UnixNow() - item.Timestamp > maxAge.Value))
                {
                    return new List<Dictionary<string, object>>();
                }
                return new List<Dictionary<string, object>>(item.Catalog);
            }
        }

        public bool Put(string repo, List<Dictionary<string, object>> catalog, bool includePrerelease, double? timestamp)
        {
            if (!GitHubBackend.ValidCatalog(catalog, repo)) return false;
            string key = Key(repo, includePrerelease);
            double ts = timestamp.HasValue ? timestamp.Value : UnixNow();
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>(catalog);
            lock (_lock)
            {
                Get(repo, includePrerelease, null);
                _dirty.Add(key);
                CacheItem item = new CacheItem();
                item.Timestamp = ts;
                item.Catalog = copy;
                _items[key] = item;
                return true;
            }
        }

        private static List<object> ToObjList(List<Dictionary<string, object>> list)
        {
            List<object> res = new List<object>(list.Count);
            for (int i = 0; i < list.Count; i++) res.Add(list[i]);
            return res;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _items.Clear();
                _dirty.Clear();
                if (!string.IsNullOrEmpty(DirectoryPath) && Directory.Exists(DirectoryPath))
                {
                    string[] files = Directory.GetFiles(DirectoryPath, "*.json");
                    for (int i = 0; i < files.Length; i++)
                    {
                        try { File.Delete(files[i]); } catch { }
                    }
                }
            }
        }

        public void Flush()
        {
            if (string.IsNullOrEmpty(DirectoryPath)) return;
            lock (_lock)
            {
                if (_dirty.Count == 0) return;
                Directory.CreateDirectory(DirectoryPath);
                List<string> keys = new List<string>(_dirty);
                for (int i = 0; i < keys.Count; i++)
                {
                    string key = keys[i];
                    CacheItem item;
                    if (!_items.TryGetValue(key, out item))
                    {
                        _dirty.Remove(key);
                        continue;
                    }
                    string target = FilePathForKey(key);
                    string temp = Path.ChangeExtension(target, "." + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        Dictionary<string, object> payload = new Dictionary<string, object>(StringComparer.Ordinal);
                        payload["timestamp"] = item.Timestamp;
                        payload["catalog"] = ToObjList(item.Catalog);
                        File.WriteAllText(temp, JsonUtil.Stringify(payload, false), new UTF8Encoding(false));
                        FileSafety.AtomicReplace(temp, target, 4);
                        _dirty.Remove(key);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    }
                }
            }
        }
    }
}
