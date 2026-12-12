using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal delegate void SoftwareTaskHandler(SoftwareJob job, string eventName, object value, Dictionary<string, object> current);

    internal sealed class InstallerDownloadResult
    {
        public readonly List<object> History;
        public readonly string Path;
        public readonly bool Launch;

        public InstallerDownloadResult(Dictionary<string, object> profile, string path, bool launch)
        {
            History = JsonUtil.GetList(profile, "history") ?? new List<object>();
            Path = path;
            Launch = launch;
        }
    }

    internal sealed class SoftwareTaskBatch
    {
        private readonly SoftwareTasks _tasks;
        private readonly string _page;
        private readonly List<Dictionary<string, object>> _profiles;
        private readonly ReleaseState _releases;
        private readonly ReleaseSession _session;
        private readonly NetworkRoute _route;
        private readonly int _workers;
        private readonly bool _allRows;

        public SoftwareTaskBatch(SoftwareTasks tasks, string page, List<Dictionary<string, object>> profiles,
            ReleaseState releases, NetworkRoute route, int workers, bool allRows)
        {
            _tasks = tasks;
            _page = page;
            _profiles = profiles;
            _releases = releases;
            _session = releases.Current;
            _route = route;
            _workers = workers;
            _allRows = allRows;
        }

        private delegate void Operation(NetworkRoute route, DownloadControl control, Action<string, object> emit,
            Action<double?, string> progress);

        private bool Submit(Dictionary<string, object> profile, string kind, string prefix, Operation run, SoftwareTaskHandler handle)
        {
            string id = JsonUtil.GetString(profile, "id", "");
            string repository = JsonUtil.GetString(profile, "repository", "");
            return _tasks.Submit(_page, id, kind,
                delegate(Action<string, object> emit, DownloadControl control)
                {
                    control.CheckCancel();
                    NetworkRoute logged = GitHubMirrorUtil.LoggedRoute(_route, (percent, text) => emit("log", prefix + text));
                    run(logged, control, emit, (percent, text) => emit("progress", new KeyValuePair<double?, string>(percent, prefix + text)));
                },
                delegate(SoftwareJob job, string eventName, object value)
                {
                    Dictionary<string, object> current = SoftwareProfiles.FindById(_profiles, id, repository);
                    bool releaseResult = eventName == "catalog" || eventName == "profile";
                    if (releaseResult && (current == null || _session != _releases.Current))
                    {
                        string reason = current == null ? "软件源已更改" : "版本偏好已更改";
                        handle(job, "stale_release", reason + "，已忽略旧检查结果，请重新检查。", current);
                        return;
                    }
                    handle(job, eventName, value, current);
                });
        }

        public bool CheckPortable(Dictionary<string, object> profile, SoftwareTaskHandler handle)
        {
            string repository = JsonUtil.GetString(profile, "repository", "");
            return Submit(profile, "check", "", delegate(NetworkRoute route, DownloadControl control,
                Action<string, object> emit, Action<double?, string> progress)
            {
                List<Dictionary<string, object>> catalog = _session.Catalog(repository, route, !_allRows);
                if (control.IsCancelled) throw new DownloadCancelled("版本检查已取消。");
                emit("catalog", catalog);
            }, handle);
        }

        public bool InstallPortable(Dictionary<string, object> profile, Dictionary<string, object> release,
            Dictionary<string, object> asset, string target, string preserve, SoftwareTaskHandler handle)
        {
            Dictionary<string, object> releaseCopy = (Dictionary<string, object>)JsonUtil.DeepClone(release);
            Dictionary<string, object> assetCopy = (Dictionary<string, object>)JsonUtil.DeepClone(asset);
            return Submit(profile, "download", "", delegate(NetworkRoute route, DownloadControl control,
                Action<string, object> emit, Action<double?, string> progress)
            {
                PortableBackend.Install(releaseCopy, assetCopy, target, preserve, route, progress, control, _workers);
                emit("installed", null);
            }, handle);
        }

        public bool RunInstaller(Dictionary<string, object> row, string action, string directory,
            List<InstalledRecord> installedSnapshot, SoftwareTaskHandler handle)
        {
            Dictionary<string, object> snapshot = (Dictionary<string, object>)JsonUtil.DeepClone(row);
            string prefix = JsonUtil.GetString(snapshot, "name", "") + "：";
            bool check = action == "check";
            return Submit(row, check ? "check" : "download", prefix, delegate(NetworkRoute route, DownloadControl control,
                Action<string, object> emit, Action<double?, string> progress)
            {
                Dictionary<string, object> profile = snapshot;
                if (check || action == "update" || action == "download" || JsonUtil.GetDict(profile, "release") == null)
                {
                    profile = InstallerBackend.Refresh(profile, route, _session, check && !_allRows, action == "install");
                    control.CheckCancel();
                    emit("profile", profile);
                }
                if (check) return;
                if (action == "download")
                {
                    if (InstalledSoftware.IsProfileUpToDate(profile, installedSnapshot))
                    {
                        emit("skip_installed", profile);
                        return;
                    }
                    if (InstallerBackend.SelectedAsset(profile) == null || InstallerBackend.CachedDownload(profile, true) != null) return;
                }
                emit("transfer", null);
                string path;
                profile = InstallerBackend.Prepare(profile, directory, route, progress, control, _workers, out path);
                emit("downloaded", new InstallerDownloadResult(profile, path, action == "install" || action == "update"));
            }, handle);
        }
    }
}
