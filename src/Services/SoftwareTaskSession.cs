using System;
using System.Collections.Generic;

namespace CpaManager
{
    internal sealed class SoftwareTaskSession
    {
        public readonly SoftwareTasks Queue;
        private readonly SoftwareProfileStore _store;
        private readonly ReleaseState _releases;
        private readonly Func<NetworkRoute> _route;
        private readonly Func<int> _workers;
        public Guid ReleaseSessionId { get { return _releases.Current.Id; } }
        public event Action CatalogChanged;

        public SoftwareTaskSession(SoftwareTasks queue, SoftwareProfileStore store, ReleaseState releases,
            Func<NetworkRoute> route, Func<int> workers)
        {
            Queue = queue;
            _store = store;
            _releases = releases;
            _route = route;
            _workers = workers;
        }

        public SoftwareTaskBatch CreateBatch(string page, List<Dictionary<string, object>> profiles, bool allRows)
        {
            return new SoftwareTaskBatch(Queue, page, profiles, _releases, _route(), _workers(), allRows);
        }

        public ReleaseCatalog PortableCatalog(string repository)
        {
            return new ReleaseCatalog(_store.Portable.Get(repository, _releases.Current.IncludePrerelease, null));
        }

        public void SavePortableCatalog(SoftwareProfile profile, ReleaseCatalog catalog)
        {
            if (_store.SaveCatalog(profile, catalog, _store.Portable, _releases.Current.IncludePrerelease) &&
                !catalog.TemporaryPrerelease && CatalogChanged != null)
                CatalogChanged();
        }

        public ReleaseCatalog InstallerCatalog(SoftwareProfile profile)
        {
            return _store.InstallerCatalog(profile, _releases.Current.IncludePrerelease);
        }

        public bool ApplyInstaller(SoftwareProfile profile, InstallerRefresh refresh)
        {
            if (!_store.ApplyInstaller(profile, refresh, _releases.Current.IncludePrerelease)) return false;
            if (!refresh.Catalog.TemporaryPrerelease && CatalogChanged != null) CatalogChanged();
            return true;
        }
    }
}
