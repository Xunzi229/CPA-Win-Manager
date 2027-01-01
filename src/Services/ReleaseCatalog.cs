using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal sealed class ReleaseCatalog
    {
        public readonly List<Dictionary<string, object>> Records;
        public readonly bool TemporaryPrerelease;

        public ReleaseCatalog(List<Dictionary<string, object>> records, bool temporaryPrerelease = false)
        {
            if (records == null) throw new ArgumentNullException("records");
            Records = records;
            TemporaryPrerelease = temporaryPrerelease;
        }

        public int Count { get { return Records.Count; } }
        public Dictionary<string, object> Latest { get { return Count == 0 ? null : Records[0]; } }
        public string Repository { get { return JsonUtil.GetString(Latest, "repository", ""); } }
        public string RedirectedRepository { get { return JsonUtil.GetString(Latest, "canonical_repository", ""); } }

        public ReleaseCatalog UseRedirectedRepository()
        {
            string repository = RedirectedRepository;
            // 原目录仍由旧地址的会话缓存持有。
            var records = Records.ConvertAll(record =>
            {
                var copy = new Dictionary<string, object>(record);
                copy["repository"] = repository;
                copy.Remove("canonical_repository");
                return copy;
            });
            if (!GitHubBackend.ValidCatalog(records, repository))
                throw new InvalidOperationException("迁移后的附件地址与新仓库不一致，请重新检查。");
            return new ReleaseCatalog(records, TemporaryPrerelease);
        }

        public List<string> Tags()
        {
            return Records.ConvertAll(record => JsonUtil.GetString(record, "tag", ""));
        }

        public Dictionary<string, object> Find(string tag)
        {
            return Records.Find(record => JsonUtil.GetString(record, "tag", "") == tag);
        }

        public Dictionary<string, object> PreferredPortable(SoftwareProfile profile)
        {
            return GitHubBackend.SelectPreferredRelease(Records, "便携安装", profile.Data);
        }

        public ReleaseSelection SelectInstaller(SoftwareProfile profile, bool restoreSelection)
        {
            string tag = restoreSelection ? profile.SelectedVersion : "";
            Dictionary<string, object> release = tag.Length > 0 ? Find(tag)
                : GitHubBackend.SelectPreferredRelease(Records, "安装器", profile.Data);
            if (release == null) throw new InvalidOperationException("原选择的版本已不可用，请检查版本并重新选择。");
            return ReleaseSelection.Installer(profile, release, tag.Length > 0 ? profile.SelectedAsset : "");
        }
    }

    internal sealed class InstallerRefresh
    {
        public readonly ReleaseCatalog Catalog;
        public readonly ReleaseSelection Selection;

        public InstallerRefresh(ReleaseCatalog catalog, ReleaseSelection selection)
        {
            Catalog = catalog;
            Selection = selection;
        }

        public void ApplyTo(SoftwareProfile profile)
        {
            profile.SelectInstaller(Selection.Release, Selection.AssetName);
        }
    }

    internal sealed class ReleaseSelection
    {
        public readonly Dictionary<string, object> Release;
        public readonly string Tag;
        public readonly List<Dictionary<string, object>> Candidates;
        public readonly int AssetIndex;
        public readonly string AssetName;

        private ReleaseSelection(SoftwareProfile profile, Dictionary<string, object> release, string mode, string requiredAsset)
        {
            Release = release;
            Tag = JsonUtil.GetString(release, "tag", "");
            Candidates = GitHubBackend.Candidates(release, mode);
            Dictionary<string, object> asset = requiredAsset.Length == 0
                ? GitHubBackend.SelectAsset(profile.Data, release, Candidates, mode)
                : Candidates.Find(item => JsonUtil.GetString(item, "name", "") == requiredAsset);
            if (requiredAsset.Length > 0 && asset == null)
                throw new InvalidOperationException("原选择的附件已不可用，请检查版本并重新选择。");
            AssetIndex = Candidates.IndexOf(asset);
            AssetName = JsonUtil.GetString(asset, "name", "");
        }

        public static ReleaseSelection Installer(SoftwareProfile profile, Dictionary<string, object> release, string requiredAsset = "")
        {
            return new ReleaseSelection(profile, release, "安装器", requiredAsset);
        }

        public static ReleaseSelection Portable(SoftwareProfile profile, Dictionary<string, object> release)
        {
            return new ReleaseSelection(profile, release, "便携安装", "");
        }
    }
}
