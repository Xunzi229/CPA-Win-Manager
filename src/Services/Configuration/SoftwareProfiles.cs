using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal static class SoftwareProfiles
    {
        public static Dictionary<string, object> FindById(List<Dictionary<string, object>> profiles, string id, string repository = null)
        {
            foreach (Dictionary<string, object> profile in profiles)
            {
                if (JsonUtil.GetString(profile, "id", "") != id) continue;
                if (repository != null && JsonUtil.GetString(profile, "repository", "") != repository) return null;
                return profile;
            }
            return null;
        }

        public static Dictionary<string, object> FindByRepository(List<Dictionary<string, object>> profiles,
            string address, Dictionary<string, object> except = null)
        {
            string repository = RepositoryUtil.Normalize(address);
            foreach (Dictionary<string, object> profile in profiles)
            {
                if (ReferenceEquals(profile, except)) continue;
                string candidate;
                try { candidate = RepositoryUtil.Normalize(JsonUtil.GetString(profile, "repository", "")); }
                catch (ArgumentException) { continue; }
                if (string.Equals(candidate, repository, StringComparison.OrdinalIgnoreCase)) return profile;
            }
            return null;
        }
    }
}
