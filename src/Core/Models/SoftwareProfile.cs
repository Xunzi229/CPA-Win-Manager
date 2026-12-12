using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal sealed class SoftwareProfile
    {
        private static readonly string[] CustomTextFields = { "repository", "directory", "mode", "preserve" };
        public readonly Dictionary<string, object> Data;

        public SoftwareProfile(Dictionary<string, object> data)
        {
            if (data == null) throw new ArgumentNullException("data");
            Data = data;
        }

        public string Id { get { return JsonUtil.GetString(Data, "id", ""); } }
        public string Name { get { return JsonUtil.GetString(Data, "name", ""); } }
        public string Repository { get { return JsonUtil.GetString(Data, "repository", ""); } }
        public string Directory { get { return JsonUtil.GetString(Data, "directory", ""); } }
        public string LocalVersion { get { return JsonUtil.GetString(Data, "local_version", null); } }
        public string InstalledId { get { return JsonUtil.GetString(Data, "installed_id", ""); } }
        public string PreferredAsset { get { return JsonUtil.GetString(Data, "preferred_asset", ""); } }
        public string SelectedAsset { get { return JsonUtil.GetString(Data, "selected_asset", ""); } }
        public string SelectedVersion { get { return JsonUtil.GetString(Data, "selected_version", ""); } }
        public Dictionary<string, object> Release { get { return JsonUtil.GetDict(Data, "release"); } }
        public string LatestVersion
        {
            get { return JsonUtil.GetString(Data, "latest_version", null); }
            set { Data["latest_version"] = value; }
        }
        public List<object> History
        {
            get { return JsonUtil.GetList(Data, "history"); }
            set { Data["history"] = value; }
        }
        public bool Pinned { get { return Flag("pinned"); } }
        public bool SelectedPrerelease { get { return Flag("selected_prerelease"); } }

        private bool Flag(string key)
        {
            bool value;
            return JsonUtil.TryGetExactBool(Data, key, out value) && value;
        }

        public Dictionary<string, object> FindSelectedAsset(Dictionary<string, object> release)
        {
            List<object> assets = JsonUtil.GetList(release, "assets");
            string name = SelectedAsset;
            if (assets == null || name.Length == 0) return null;
            foreach (object item in assets)
            {
                Dictionary<string, object> asset = item as Dictionary<string, object>;
                if (JsonUtil.GetString(asset, "name", "") == name) return asset;
            }
            return null;
        }

        public SoftwareProfile Snapshot()
        {
            return new SoftwareProfile((Dictionary<string, object>)JsonUtil.DeepClone(Data));
        }

        public static SoftwareProfile FromCustomSettings(object value)
        {
            Dictionary<string, object> data = value as Dictionary<string, object>;
            if (JsonUtil.GetString(data, "name", null) == null) return null;
            foreach (string key in CustomTextFields)
            {
                object field;
                if (data.TryGetValue(key, out field) && !(field is string)) return null;
            }
            return new SoftwareProfile((Dictionary<string, object>)JsonUtil.DeepClone(data));
        }

        public void SelectInstaller(Dictionary<string, object> release, string asset)
        {
            Data["release"] = release;
            Data["selected_version"] = JsonUtil.GetString(release, "tag", "");
            Data["selected_asset"] = asset;
        }

        public void SelectPortable(string tag, bool prerelease, string asset)
        {
            Data["selected_version"] = tag;
            Data["selected_prerelease"] = prerelease;
            Data["selected_asset"] = asset;
        }
    }
}
