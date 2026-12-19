using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal delegate void SoftwareTaskHandler(SoftwareJob job, SoftwareTaskEvent message, SoftwareProfile current);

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

        private delegate void Operation(NetworkRoute route, DownloadControl control, Action<SoftwareTaskEvent> emit,
            Action<double?, string> progress);

        private bool Submit(SoftwareProfile profile, SoftwareJobKind kind, string prefix, Operation run, SoftwareTaskHandler handle,
            bool downloadOnly = false, string downloadDirectory = null)
        {
            string id = profile.Id;
            string repository = profile.Repository;
            return _tasks.Submit(_page, id, kind,
                delegate(Action<SoftwareTaskEvent> emit, DownloadControl control)
                {
                    NetworkRoute logged = GitHubMirrorUtil.LoggedRoute(_route, (percent, text) => emit(SoftwareTaskEvent.Log(prefix + text)));
                    run(logged.WithControl(control), control, emit, (percent, text) => emit(SoftwareTaskEvent.Progress(percent, prefix + text)));
                },
                delegate(SoftwareJob job, SoftwareTaskEvent message)
                {
                    if (message.Kind == SoftwareEventKind.Queued)
                    {
                        job.DownloadOnly = downloadOnly;
                        job.DownloadDirectory = downloadDirectory;
                    }
                    Dictionary<string, object> row = SoftwareProfiles.FindById(_profiles, id, repository);
                    if (message.IsReleaseResult && (row == null || _session != _releases.Current))
                    {
                        string reason = row == null ? "软件源已更改" : "版本偏好已更改";
                        message = SoftwareTaskEvent.StaleRelease(reason + "，已忽略旧检查结果，请重新检查。");
                    }
                    SoftwareProfile current = profile;
                    if (!ReferenceEquals(row, profile.Data)) current = row == null ? null : new SoftwareProfile(row);
                    handle(job, message, current);
                });
        }

        public bool CheckPortable(SoftwareProfile profile, SoftwareTaskHandler handle)
        {
            string repository = profile.Repository;
            return Submit(profile, SoftwareJobKind.Check, "", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                ReleaseCatalog catalog = _session.Catalog(repository, route, !_allRows);
                if (control.IsCancelled) throw new DownloadCancelled("版本检查已取消。");
                emit(SoftwareTaskEvent.CatalogReady(catalog));
            }, handle);
        }

        public bool InstallPortable(SoftwareProfile profile, Dictionary<string, object> release,
            Dictionary<string, object> asset, string target, string preserve, SoftwareTaskHandler handle)
        {
            Dictionary<string, object> releaseCopy = (Dictionary<string, object>)JsonUtil.DeepClone(release);
            Dictionary<string, object> assetCopy = (Dictionary<string, object>)JsonUtil.DeepClone(asset);
            return Submit(profile, SoftwareJobKind.Download, "", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                PortableBackend.Install(releaseCopy, assetCopy, target, preserve, route, progress, control, _workers);
                emit(SoftwareTaskEvent.Installed);
            }, handle);
        }

        public bool RunInstaller(SoftwareProfile row, InstallerAction action, string directory,
            List<InstalledRecord> installedSnapshot, SoftwareTaskHandler handle, bool retryDownload = false)
        {
            if (action == InstallerAction.Uninstall) throw new ArgumentOutOfRangeException("action");
            SoftwareProfile snapshot = row.Snapshot();
            bool check = action == InstallerAction.Check;
            SoftwareJobKind kind = check ? SoftwareJobKind.Check : SoftwareJobKind.Download;
            return Submit(row, kind, snapshot.Name + "：", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                if (action != InstallerAction.Install || snapshot.Release == null)
                {
                    InstallerRefresh refresh = InstallerBackend.Refresh(snapshot, route, _session, retryDownload || (check && !_allRows),
                        retryDownload || action == InstallerAction.Install);
                    control.CheckCancel();
                    refresh.ApplyTo(snapshot);
                    emit(SoftwareTaskEvent.Refreshed(refresh));
                }
                if (check) return;
                if (action == InstallerAction.Download)
                {
                    if (InstalledSoftware.IsProfileUpToDate(snapshot.Data, installedSnapshot))
                    {
                        emit(SoftwareTaskEvent.SkipInstalled(snapshot));
                        return;
                    }
                    if (InstallerBackend.SelectedAsset(snapshot.Data) == null)
                    {
                        emit(SoftwareTaskEvent.Skipped("没有匹配的安装包。"));
                        return;
                    }
                    if (InstallerBackend.CachedDownload(snapshot.Data, true) != null)
                    {
                        emit(SoftwareTaskEvent.Skipped("安装包已下载并通过校验。"));
                        return;
                    }
                }
                emit(SoftwareTaskEvent.Transfer);
                string path;
                Dictionary<string, object> prepared = InstallerBackend.Prepare(snapshot.Data, directory, route, progress, control, _workers, out path);
                bool launch = action == InstallerAction.Install || action == InstallerAction.Update;
                emit(SoftwareTaskEvent.Downloaded(new InstallerDownloadResult(prepared, path, launch)));
            }, handle, action == InstallerAction.Download, directory);
        }
    }
}
