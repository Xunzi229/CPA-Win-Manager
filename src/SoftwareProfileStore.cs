using System;
using System.Collections.Generic;
using System.IO;

namespace CpaManager
{
    internal sealed class SoftwareProfileStore
    {
        private readonly HashSet<Dictionary<string, object>> _legacy = new HashSet<Dictionary<string, object>>();
        public readonly ReleaseCache Portable;
        public readonly ReleaseCache Installers;

        public SoftwareProfileStore(string directory)
        {
            Portable = new ReleaseCache(directory);
            Installers = new ReleaseCache(Path.Combine(directory, "installers"));
        }

        public bool IsDirty { get { return Portable.IsDirty || Installers.IsDirty; } }
        public bool HasLegacy { get { return _legacy.Count > 0; } }

        public bool FinishMigration()
        {
            if (!HasLegacy || IsDirty) return false;
            _legacy.Clear();
            return true;
        }

        public void Restore(List<Dictionary<string, object>> portable, List<Dictionary<string, object>> installers, bool prerelease)
        {
            foreach (Dictionary<string, object> profile in portable) Import(profile, Portable, prerelease);
            foreach (Dictionary<string, object> profile in installers)
            {
                Import(profile, Installers, prerelease);
                string tag = JsonUtil.GetString(profile, "selected_version", "");
                if (tag.Length == 0) continue;
                List<Dictionary<string, object>> catalog = InstallerCatalog(profile, prerelease);
                profile["release"] = catalog.Find(item => JsonUtil.GetString(item, "tag", "") == tag);
                if (!string.IsNullOrEmpty(JsonUtil.GetString(profile, "selected_asset", "")) && InstallerBackend.SelectedAsset(profile) == null)
                    profile.Remove("release");
            }
        }

        private void Import(Dictionary<string, object> profile, ReleaseCache cache, bool prerelease)
        {
            string repo = JsonUtil.GetString(profile, "repository", "");
            Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
            List<object> raw = JsonUtil.GetList(profile, "release_catalog");
            profile.Remove("release");
            profile.Remove("release_catalog");
            if (string.IsNullOrWhiteSpace(repo) || (release == null && (raw == null || raw.Count == 0))) return;

            List<Dictionary<string, object>> catalog = new List<Dictionary<string, object>>();
            if (GitHubBackend.ValidCatalog(raw, repo))
            {
                foreach (object item in raw) catalog.Add((Dictionary<string, object>)item);
            }
            if (GitHubBackend.ValidRelease(release, repo))
            {
                string tag = JsonUtil.GetString(release, "tag", "");
                profile["selected_version"] = tag;
                int index = catalog.FindIndex(item => JsonUtil.GetString(item, "tag", "") == tag);
                if (index < 0) catalog.Add(release);
                else catalog[index] = release;
            }
            if (catalog.Count > 0 && cache.Put(repo, catalog, prerelease, null)) _legacy.Add(profile);
        }

        public List<Dictionary<string, object>> InstallerCatalog(Dictionary<string, object> profile, bool prerelease)
        {
            return Installers.Get(JsonUtil.GetString(profile, "repository", ""), prerelease, null);
        }

        public bool ApplyInstaller(Dictionary<string, object> profile, Dictionary<string, object> result, bool prerelease)
        {
            string repo = JsonUtil.GetString(profile, "repository", "");
            if (!Installers.Put(repo, InstallerBackend.Catalog(result), prerelease, null)) return false;
            profile["release"] = result["release"];
            profile["selected_version"] = result["selected_version"];
            profile["selected_asset"] = result["selected_asset"];
            return true;
        }

        public void WriteTo(Dictionary<string, object> settings, List<Dictionary<string, object>> portable,
            List<Dictionary<string, object>> pendingLegacy, List<Dictionary<string, object>> installers, bool prerelease)
        {
            List<object> custom = Snapshot(portable, Portable, prerelease);
            custom.AddRange(pendingLegacy);
            settings["custom_software"] = custom;
            settings["installer_software"] = Snapshot(installers, Installers, prerelease);
        }

        private List<object> Snapshot(List<Dictionary<string, object>> profiles, ReleaseCache cache, bool prerelease)
        {
            List<object> result = new List<object>(profiles.Count);
            foreach (Dictionary<string, object> profile in profiles)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(profile, StringComparer.Ordinal);
                copy.Remove("release");
                copy.Remove("release_catalog");
                Dictionary<string, object> release = JsonUtil.GetDict(profile, "release");
                if (release != null) copy["selected_version"] = JsonUtil.GetString(release, "tag", "");
                if (_legacy.Contains(profile))
                {
                    List<object> pending = cache.PendingCatalog(JsonUtil.GetString(profile, "repository", ""), prerelease);
                    if (pending != null)
                    {
                        copy["release_catalog"] = pending;
                        if (release != null) copy["release"] = release;
                    }
                }
                result.Add(copy);
            }
            return result;
        }

        public bool Clear()
        {
            _legacy.Clear();
            bool portableCleared = Portable.Clear();
            return Installers.Clear() && portableCleared;
        }

        public string Flush()
        {
            List<string> errors = new List<string>();
            foreach (ReleaseCache cache in new[] { Portable, Installers })
            {
                try { cache.Flush(); }
                catch (IOException error) { errors.Add(error.Message); }
                catch (UnauthorizedAccessException error) { errors.Add(error.Message); }
            }
            return string.Join("；", errors);
        }
    }
}
