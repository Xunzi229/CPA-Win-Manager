using System;

namespace CpaManager
{
    internal interface IManagerUpdater
    {
        ManagerReleaseInfo Check(NetworkRoute route, bool prerelease);
        string Prepare(ManagerReleaseInfo release, NetworkRoute route, Action<double?, string> report, int workers, DownloadControl control);
        void Launch(string stage);
    }

    internal sealed class ManagerUpdater : IManagerUpdater
    {
        public ManagerReleaseInfo Check(NetworkRoute route, bool prerelease)
        {
            return ManagerUpdateBackend.LatestRelease(route, prerelease);
        }

        public string Prepare(ManagerReleaseInfo release, NetworkRoute route, Action<double?, string> report, int workers, DownloadControl control)
        {
            return ManagerUpdateBackend.PrepareUpdate(AppPaths.Root, release, route, report, workers, control);
        }

        public void Launch(string stage)
        {
            ManagerUpdateBackend.LaunchUpdate(AppPaths.ExecutablePath, stage);
        }
    }
}
