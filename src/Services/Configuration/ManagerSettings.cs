using System;
using System.Collections.Generic;
using System.IO;

namespace CpaManager
{
    internal sealed class ManagerSettings
    {
        private readonly string _settingsFile;
        private readonly bool _readOnly;
        private Dictionary<string, object> _savedSettings;

        public event Action VisibleTabsChanged;
        public event Action<int> TableRowHeightChanged;
        public event Action<bool> PreferencesChanged;
        public string Root { get; private set; }
        public string ResetWarning { get; private set; }
        public OperationFailure WorkerSettingFailure { get; private set; }
        public Dictionary<string, object> WindowPreferences { get; set; }
        public SoftwareProfileStore ProfileStore { get; private set; }
        public Dictionary<string, Dictionary<string, object>> ProjectProfiles { get; private set; }
        public Dictionary<string, object> ProxySettings { get; private set; }
        internal ReleaseState Releases { get; private set; }
        public bool IncludePrerelease { get { return Releases.Current.IncludePrerelease; } }
        public List<string> VisibleTabs { get; private set; }
        public List<string> TabOrder { get; private set; }
        public int DownloadWorkers { get; private set; }
        public int TableHeightPortable { get; set; }
        public int TableHeightInstaller { get; set; }
        public int TableRowHeight { get; set; }
        public int LogHeight { get; set; }
        public List<Dictionary<string, object>> CustomProfiles { get; private set; }
        public List<Dictionary<string, object>> PendingLegacyInstallers { get; private set; }
        public List<Dictionary<string, object>> InstallerProfiles { get; private set; }
        public string InstallerDownloadDirectory { get; private set; }
        public bool ProxyEnabled { get { return JsonUtil.GetBool(ProxySettings, "enabled", false); } }
        public string ProxyUrl { get { return JsonUtil.GetString(ProxySettings, "url", ""); } }
        public string GitHubMirror { get { return JsonUtil.GetString(ProxySettings, "github_mirror", ""); } }
        public bool MirrorUseProxy { get { return JsonUtil.GetBool(ProxySettings, "mirror_use_proxy", false); } }

        public ManagerSettings(string root, bool readOnly)
        {
            Root = root;
            _readOnly = readOnly;
            _settingsFile = Path.Combine(root, SettingsStore.SettingsFilename);
            ProfileStore = new SoftwareProfileStore(Path.Combine(root, ".release-cache"));
            ProjectProfiles = AppConfig.DefaultProfiles(root);

            Dictionary<string, object> saved;
            try
            {
                saved = SettingsStore.ReadSettings(
                    _settingsFile,
                    !readOnly,
                    Path.Combine(root, SettingsStore.LegacySettingsFilename),
                    delegate(string backup)
                    {
                        ResetWarning = "旧配置无法解密（可能重装过系统或更换了 Windows 用户），已备份为：\n" + backup + "\n\n将使用默认配置启动。";
                    });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("配置读取失败：" + ex.Message, ex);
            }

            foreach (string key in new string[] { "cli", "plus" })
            {
                Dictionary<string, object> val = JsonUtil.GetDict(saved, key);
                if (val != null && val.ContainsKey("directory") && val["directory"] is string)
                {
                    object checksObj;
                    if (!val.TryGetValue("checks", out checksObj) || checksObj is Dictionary<string, object>)
                    {
                        foreach (KeyValuePair<string, object> kv in val)
                        {
                            ProjectProfiles[key][kv.Key] = JsonUtil.DeepClone(kv.Value);
                        }
                    }
                }
                if (JsonUtil.GetDict(ProjectProfiles[key], "latest") == null)
                {
                    ProjectProfiles[key]["latest"] = new Dictionary<string, object>(StringComparer.Ordinal);
                }
            }

            ProxySettings = AppConfig.SharedProxySettings(saved, ProjectProfiles);
            Releases = new ReleaseState(saved, GitHubBackend.FetchCatalog);
            TabOrder = AppConfig.ParseTabKeys(JsonUtil.GetList(saved, "tab_order"));
            foreach (string key in AppConfig.TabKeys)
                if (!TabOrder.Contains(key)) TabOrder.Add(key);
            var visible = AppConfig.ParseTabKeys(JsonUtil.GetList(saved, "visible_tabs"));
            if (visible.Count == 0) visible.AddRange(new[] { "portable", "package" });
            VisibleTabs = TabOrder.FindAll(visible.Contains);
            WindowPreferences = JsonUtil.GetDict(saved, "window");

            object savedWorkersObj;
            saved.TryGetValue("download_workers", out savedWorkersObj);
            try { DownloadWorkers = AppConfig.ParseDownloadWorkers(savedWorkersObj, DownloadEngine.DefaultWorkers); }
            catch (ArgumentException error)
            {
                DownloadWorkers = DownloadEngine.DefaultWorkers;
                WorkerSettingFailure = OperationFailure.FromException(error);
            }

            TableHeightPortable = AppConfig.ClampRows(saved.ContainsKey("table_height_portable") ? saved["table_height_portable"] : null, AppConfig.DefaultPortableRows);
            TableHeightInstaller = AppConfig.ClampRows(saved.ContainsKey("table_height_installer") ? saved["table_height_installer"] : null, AppConfig.DefaultInstallerRows);
            TableRowHeight = AppConfig.ClampRowHeight(saved.ContainsKey("table_row_height") ? saved["table_row_height"] : null, AppConfig.DefaultRowHeight);
            LogHeight = AppConfig.ClampLogLines(saved.ContainsKey("log_height") ? saved["log_height"] : null, AppConfig.DefaultLogLines);

            CustomProfiles = new List<Dictionary<string, object>>();
            List<object> rawCustom = JsonUtil.GetList(saved, "custom_software");
            if (rawCustom != null)
            {
                foreach (object item in rawCustom)
                {
                    SoftwareProfile profile = SoftwareProfile.FromCustomSettings(item);
                    if (profile != null) CustomProfiles.Add(profile.Data);
                }
            }

            string sharedDir = JsonUtil.GetString(saved, "installer_download_directory", "");
            string legacyDir = null;
            for (int index = 0; index < CustomProfiles.Count; index++)
            {
                if (JsonUtil.GetString(CustomProfiles[index], "mode", "") == "安装器")
                {
                    string directory = JsonUtil.GetString(CustomProfiles[index], "directory", "");
                    if (!string.IsNullOrEmpty(directory)) { legacyDir = directory; break; }
                }
            }
            if (string.IsNullOrEmpty(legacyDir)) legacyDir = RuntimeInfo.DefaultDownloadDirectory();
            InstallerDownloadDirectory = !string.IsNullOrWhiteSpace(sharedDir) ? sharedDir : legacyDir;

            List<Dictionary<string, object>> legacyInstallers = new List<Dictionary<string, object>>();
            for (int index = 0; index < CustomProfiles.Count; index++)
            {
                if (JsonUtil.GetString(CustomProfiles[index], "mode", "") == "安装器")
                {
                    legacyInstallers.Add(CustomProfiles[index]);
                }
            }
            List<object> installerSaved = JsonUtil.GetList(saved, "installer_software");
            InstallerProfiles = InstallerBackend.LoadProfiles(installerSaved, legacyInstallers);

            HashSet<string> migrated = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < InstallerProfiles.Count; index++)
            {
                migrated.Add(InstallerBackend.RepoKey(JsonUtil.GetString(InstallerProfiles[index], "repository", "")));
            }
            PendingLegacyInstallers = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> filteredCustom = new List<Dictionary<string, object>>();
            for (int index = 0; index < CustomProfiles.Count; index++)
            {
                Dictionary<string, object> row = CustomProfiles[index];
                if (JsonUtil.GetString(row, "mode", "") == "安装器")
                {
                    string repo = JsonUtil.GetString(row, "repository", "");
                    if (!string.IsNullOrEmpty(repo) && InstallerMigrated(repo, migrated)) continue;
                    PendingLegacyInstallers.Add(row);
                }
                else
                {
                    row.Remove("pattern");
                    filteredCustom.Add(row);
                }
            }
            CustomProfiles = filteredCustom;
            ProfileStore.Restore(CustomProfiles, InstallerProfiles, IncludePrerelease);
            foreach (Dictionary<string, object> prof in ProjectProfiles.Values)
            {
                prof.Remove("proxy");
                prof.Remove("proxy_enabled");
            }
        }

        private static bool InstallerMigrated(string repository, HashSet<string> migrated)
        {
            try { return migrated.Contains(InstallerBackend.RepoKey(repository)); }
            catch { return false; }
        }

        public NetworkRoute BuildNetworkRoute()
        {
            return new NetworkRoute(ProxyEnabled ? ProxyUrl.Trim() : "", GitHubMirror, MirrorUseProxy, null);
        }

        public void SetTableRowHeight(int height, bool persist, OperationLog log)
        {
            TableRowHeight = AppConfig.ClampRowHeight(height, AppConfig.DefaultRowHeight);
            if (TableRowHeightChanged != null) TableRowHeightChanged(TableRowHeight);
            if (persist) SavePreference("表格行高保存失败", log);
        }

        public void SetTableHeight(bool portable, int rows, OperationLog log)
        {
            if (portable) TableHeightPortable = AppConfig.ClampRows(rows, AppConfig.DefaultPortableRows);
            else TableHeightInstaller = AppConfig.ClampRows(rows, AppConfig.DefaultInstallerRows);
            SavePreference("表格高度保存失败", log);
        }

        public void SavePreference(string context, OperationLog log)
        {
            try { Save(); }
            catch (Exception error) { log.Report(context, error); }
        }

        public void SetVisibleTabs(List<string> tabs, List<string> order = null)
        {
            var nextOrder = order ?? TabOrder;
            var selected = nextOrder.FindAll(tabs.Contains);
            if (selected.Count == 0) throw new ArgumentException("至少保留一个功能页面。");
            List<string> old = VisibleTabs;
            var oldOrder = TabOrder;
            VisibleTabs = selected;
            TabOrder = nextOrder;
            try
            {
                Save();
            }
            catch
            {
                VisibleTabs = old;
                TabOrder = oldOrder;
                throw;
            }
            if (VisibleTabsChanged != null) VisibleTabsChanged();
        }

        public void SetSettings(bool enabled, string url, string downloadDirectory, string downloadWorkersRaw, bool includePrerelease, string githubMirror, bool mirrorUseProxy)
        {
            string mirror = GitHubMirrorUtil.NormalizeMirror(githubMirror ?? "");
            string cleanUrl = (url ?? "").Trim();
            if (enabled)
            {
                if (string.IsNullOrEmpty(cleanUrl)) throw new ArgumentException("启用代理时请填写地址。");
                HttpEngine.ValidateProxy(cleanUrl);
            }
            Dictionary<string, object> oldProxy = ProxySettings;
            string oldDir = InstallerDownloadDirectory;
            int oldWorkers = DownloadWorkers;

            string rawDir = string.IsNullOrWhiteSpace(downloadDirectory) ? RuntimeInfo.DefaultDownloadDirectory() : downloadDirectory.Trim();
            string resolvedDir = Path.GetFullPath(rawDir);
            if (File.Exists(resolvedDir)) throw new ArgumentException("下载目录不能是文件，请选择文件夹。");
            int workers = AppConfig.ParseDownloadWorkers(downloadWorkersRaw, oldWorkers);

            Dictionary<string, object> nextProxy = new Dictionary<string, object>(StringComparer.Ordinal);
            nextProxy["enabled"] = enabled;
            nextProxy["url"] = cleanUrl;
            if (!string.IsNullOrEmpty(mirror)) nextProxy["github_mirror"] = mirror;
            if (mirrorUseProxy) nextProxy["mirror_use_proxy"] = true;

            ProxySettings = nextProxy;
            InstallerDownloadDirectory = resolvedDir;
            DownloadWorkers = workers;

            bool preChanged;
            try
            {
                preChanged = Releases.SavePreferences(includePrerelease, ProjectProfiles.Values, CustomProfiles, InstallerProfiles, Save);
            }
            catch
            {
                ProxySettings = oldProxy;
                InstallerDownloadDirectory = oldDir;
                DownloadWorkers = oldWorkers;
                throw;
            }
            if (PreferencesChanged != null) PreferencesChanged(preChanged);
        }

        public void Save()
        {
            if (_readOnly) return;
            Dictionary<string, object> rootObj = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, object>> kv in ProjectProfiles)
            {
                rootObj[kv.Key] = kv.Value;
            }
            rootObj["proxy_settings"] = ProxySettings;
            Releases.WriteTo(rootObj);

            rootObj["visible_tabs"] = new List<object>(VisibleTabs);
            rootObj["tab_order"] = new List<object>(TabOrder);

            rootObj["download_workers"] = (long)DownloadWorkers;
            rootObj["table_height_portable"] = (long)TableHeightPortable;
            rootObj["table_height_installer"] = (long)TableHeightInstaller;
            rootObj["table_row_height"] = (long)TableRowHeight;
            rootObj["log_height"] = (long)LogHeight;

            ProfileStore.WriteTo(rootObj, CustomProfiles, PendingLegacyInstallers, InstallerProfiles, IncludePrerelease);

            rootObj["installer_download_directory"] = InstallerDownloadDirectory;
            rootObj["window"] = WindowPreferences;

            if (JsonUtil.JsonEquals(rootObj, _savedSettings)) return;
            SettingsStore.WriteSettings(_settingsFile, JsonUtil.Stringify(rootObj, true));
            _savedSettings = (Dictionary<string, object>)JsonUtil.DeepClone(rootObj);
        }
    }
}
