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
        private readonly HashSet<string> _configuredRepositories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
            foreach (var row in profiles)
                _configuredRepositories.Add(RepositoryUtil.TryExtractGitHubRepo(JsonUtil.GetString(row, "repository", "")));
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

        public bool CheckPortable(SoftwareProfile profile, SoftwareTaskHandler handle, bool prereleaseOnce = false)
        {
            string repository = profile.Repository;
            string directory = profile.Directory;
            return Submit(profile, SoftwareJobKind.Check, "", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                ReleaseCatalog catalog = CheckCatalog(repository, route, prereleaseOnce);
                MigrateInstallation(directory, RepositoryUtil.Normalize(repository), catalog.Repository, route, emit);
                control.CheckCancel();
                emit(SoftwareTaskEvent.CatalogReady(catalog));
            }, handle);
        }

        private ReleaseCatalog CheckCatalog(string repository, NetworkRoute route, bool prereleaseOnce)
        {
            ReleaseCatalog catalog = _session.Catalog(repository, route, !_allRows, prereleaseOnce);
            string target = catalog.RedirectedRepository;
            if (target.Length == 0) return catalog;
            if (_configuredRepositories.Contains(target))
                throw new InvalidOperationException("迁移后的 GitHub 地址已由另一行使用：" + target);
            return catalog.UseRedirectedRepository();
        }

        private void MigrateInstallation(string directory, string source, string target, NetworkRoute route, Action<SoftwareTaskEvent> emit)
        {
            PortableBackend.MigrateRepository(directory, target, delegate(string old)
            {
                if (string.Equals(source, old, StringComparison.OrdinalIgnoreCase)) return target;
                if (_configuredRepositories.Contains(old)) return null;
                try { return _session.Catalog(old, route, false).RedirectedRepository; }
                catch (DownloadCancelled) { throw; }
                catch (Exception error)
                {
                    emit(SoftwareTaskEvent.Log("无法确认旧仓库迁移，保留原安装记录：" + old + "，" + error.Message));
                    return null;
                }
            }, text => emit(SoftwareTaskEvent.Log(text)));
        }

        public bool InstallPortable(SoftwareProfile profile, Dictionary<string, object> release,
            Dictionary<string, object> asset, string target, string preserve, SoftwareTaskHandler handle)
        {
            Dictionary<string, object> releaseCopy = (Dictionary<string, object>)JsonUtil.DeepClone(release);
            Dictionary<string, object> assetCopy = (Dictionary<string, object>)JsonUtil.DeepClone(asset);
            return Submit(profile, SoftwareJobKind.Download, "", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                string repository = RepositoryUtil.Normalize(JsonUtil.GetString(releaseCopy, "repository", ""));
                MigrateInstallation(target, repository, repository, route, emit);
                PortableBackend.Install(releaseCopy, assetCopy, target, preserve, route, progress, control, _workers);
                emit(SoftwareTaskEvent.Installed);
            }, handle);
        }

        public bool RunInstaller(SoftwareProfile row, InstallerAction action, string directory,
            List<InstalledRecord> installedSnapshot, SoftwareTaskHandler handle, bool retryDownload = false, bool prereleaseOnce = false)
        {
            if (action == InstallerAction.Uninstall) throw new ArgumentOutOfRangeException("action");
            SoftwareProfile snapshot = row.Snapshot();
            bool check = action == InstallerAction.Check;
            SoftwareJobKind kind = check ? SoftwareJobKind.Check : SoftwareJobKind.Download;
            return Submit(row, kind, snapshot.Name + "：", delegate(NetworkRoute route, DownloadControl control,
                Action<SoftwareTaskEvent> emit, Action<double?, string> progress)
            {
                if (check)
                {
                    ReleaseCatalog catalog = CheckCatalog(snapshot.Repository, route, prereleaseOnce);
                    emit(SoftwareTaskEvent.Refreshed(new InstallerRefresh(catalog, catalog.SelectInstaller(snapshot, false))));
                    return;
                }
                if (action != InstallerAction.Install || snapshot.Release == null)
                {
                    InstallerRefresh refresh = InstallerBackend.Refresh(snapshot, route, _session, retryDownload,
                        retryDownload || action == InstallerAction.Install);
                    control.CheckCancel();
                    refresh.ApplyTo(snapshot);
                    emit(SoftwareTaskEvent.Refreshed(refresh));
                }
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
