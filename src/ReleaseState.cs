using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal delegate List<Dictionary<string, object>> CatalogFetcher(string repo, NetworkRoute route, bool includePrerelease);

    internal sealed class ReleaseSession
    {
        private readonly ReleaseCache _catalogs = new ReleaseCache(null);
        private readonly CatalogFetcher _fetch;
        public bool IncludePrerelease { get; private set; }

        public ReleaseSession(bool includePrerelease, CatalogFetcher fetch)
        {
            IncludePrerelease = includePrerelease;
            _fetch = fetch;
        }

        public List<Dictionary<string, object>> Catalog(string repository, NetworkRoute route, bool force)
        {
            string repo = RepositoryUtil.Normalize(repository);
            if (!force)
            {
                List<Dictionary<string, object>> cached = _catalogs.Get(repo, IncludePrerelease, GitHubBackend.CatalogCacheTtlSeconds);
                if (cached.Count > 0)
                {
                    if (route != null && route.Report != null) route.Report(null, "命中版本缓存：" + repo + "，跳过联网查询。");
                    return cached;
                }
            }
            List<Dictionary<string, object>> catalog = _fetch(repo, route, IncludePrerelease);
            _catalogs.Put(repo, catalog, IncludePrerelease, null);
            return catalog;
        }
    }

    internal sealed class ReleaseState
    {
        private readonly CatalogFetcher _fetch;
        public ReleaseSession Current { get; private set; }
        public double? ManagerLastCheck { get; set; }
        public string[] ManagerRelease { get; set; }

        public ReleaseState(Dictionary<string, object> saved, CatalogFetcher fetch)
        {
            _fetch = fetch;
            Current = new ReleaseSession(JsonUtil.GetBool(saved, "include_prerelease", false), fetch);
            ManagerLastCheck = JsonUtil.GetDouble(saved, "manager_last_check");
            List<object> cached = JsonUtil.GetList(saved, "manager_release");
            if (cached != null && cached.Count >= 3 && cached[0] is string && cached[1] is string && cached[2] is string)
            {
                ManagerRelease = new string[] { (string)cached[0], (string)cached[1], (string)cached[2] };
            }
        }

        public void WriteTo(Dictionary<string, object> settings)
        {
            settings["include_prerelease"] = Current.IncludePrerelease;
            settings["manager_last_check"] = ManagerLastCheck;
            settings["manager_release"] = ManagerRelease == null ? null : new List<object>(ManagerRelease);
        }

        public bool SavePreferences(bool includePrerelease, IEnumerable<Dictionary<string, object>> projects,
            IEnumerable<Dictionary<string, object>> portable, IEnumerable<Dictionary<string, object>> installers, Action save)
        {
            if (includePrerelease == Current.IncludePrerelease)
            {
                save();
                return false;
            }

            ReleaseSession previous = Current;
            double? lastCheck = ManagerLastCheck;
            string[] release = ManagerRelease;
            List<Action> restore = new List<Action>();
            try
            {
                Current = new ReleaseSession(includePrerelease, _fetch);
                ManagerLastCheck = null;
                ManagerRelease = null;
                Invalidate(projects, restore, "checks", "latest");
                Invalidate(portable, restore, "latest_version", "selected_version", "selected_prerelease", "selected_asset", "release_catalog");
                Invalidate(installers, restore, "release", "release_catalog", "selected_version", "selected_asset");
                save();
            }
            catch
            {
                Current = previous;
                ManagerLastCheck = lastCheck;
                ManagerRelease = release;
                foreach (Action undo in restore) undo();
                throw;
            }
            return true;
        }

        private static void Invalidate(IEnumerable<Dictionary<string, object>> profiles, List<Action> restore, params string[] fields)
        {
            foreach (Dictionary<string, object> profile in profiles)
            {
                foreach (string field in fields)
                {
                    object value;
                    if (!profile.TryGetValue(field, out value)) continue;
                    restore.Add(delegate { profile[field] = value; });
                    profile.Remove(field);
                }
            }
        }
    }
}
