namespace CpaManager
{
    public enum SoftwareJobKind { Check, Download }

    internal enum InstallerAction { Check, Download, Install, Update, Uninstall }

    internal enum SoftwareEventKind
    {
        Queued, Started, Log, Progress, Transfer, TransferProgress, Committing,
        Catalog, InstallerRefresh, SkipInstalled, Skipped, Downloaded, Installed,
        StaleRelease, Error, Cancelled, Done
    }

    internal sealed class SoftwareTaskEvent
    {
        public readonly SoftwareEventKind Kind;
        public readonly string Text;
        public OperationFailure Failure { get; private set; }
        public double? Percent { get; private set; }
        public DownloadProgress Bytes { get; private set; }
        public ReleaseCatalog Catalog { get; private set; }
        public InstallerRefresh Refresh { get; private set; }
        public SoftwareProfile SkippedProfile { get; private set; }
        public InstallerDownloadResult Download { get; private set; }

        private SoftwareTaskEvent(SoftwareEventKind kind, string text = "")
        {
            Kind = kind;
            Text = text ?? "";
        }

        public static readonly SoftwareTaskEvent Queued = new SoftwareTaskEvent(SoftwareEventKind.Queued);
        public static readonly SoftwareTaskEvent Started = new SoftwareTaskEvent(SoftwareEventKind.Started);
        public static readonly SoftwareTaskEvent Transfer = new SoftwareTaskEvent(SoftwareEventKind.Transfer);
        public static readonly SoftwareTaskEvent Committing = new SoftwareTaskEvent(SoftwareEventKind.Committing);
        public static readonly SoftwareTaskEvent Installed = new SoftwareTaskEvent(SoftwareEventKind.Installed);
        public static readonly SoftwareTaskEvent Done = new SoftwareTaskEvent(SoftwareEventKind.Done);

        public static SoftwareTaskEvent Log(string text) { return new SoftwareTaskEvent(SoftwareEventKind.Log, text); }
        public static SoftwareTaskEvent Failed(OperationFailure failure)
        {
            SoftwareEventKind kind = failure.IsCancelled ? SoftwareEventKind.Cancelled : SoftwareEventKind.Error;
            return new SoftwareTaskEvent(kind, failure.Message) { Failure = failure };
        }

        public static SoftwareTaskEvent Cancelled(string text)
        {
            return Failed(new OperationFailure(FailureKind.Cancelled, text));
        }
        public static SoftwareTaskEvent StaleRelease(string text) { return new SoftwareTaskEvent(SoftwareEventKind.StaleRelease, text); }
        public static SoftwareTaskEvent Skipped(string text) { return new SoftwareTaskEvent(SoftwareEventKind.Skipped, text); }

        public static SoftwareTaskEvent Progress(double? percent, string text)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.Progress, text) { Percent = percent };
        }

        public static SoftwareTaskEvent TransferProgress(DownloadProgress progress)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.TransferProgress) { Bytes = progress };
        }

        public static SoftwareTaskEvent CatalogReady(ReleaseCatalog catalog)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.Catalog) { Catalog = catalog };
        }

        public static SoftwareTaskEvent Refreshed(InstallerRefresh refresh)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.InstallerRefresh) { Refresh = refresh };
        }

        public static SoftwareTaskEvent SkipInstalled(SoftwareProfile profile)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.SkipInstalled) { SkippedProfile = profile };
        }

        public static SoftwareTaskEvent Downloaded(InstallerDownloadResult result)
        {
            return new SoftwareTaskEvent(SoftwareEventKind.Downloaded) { Download = result };
        }

        public bool IsReleaseResult
        {
            get { return Kind == SoftwareEventKind.Catalog || Kind == SoftwareEventKind.InstallerRefresh; }
        }

        public bool DeliverAfterCancellation
        {
            get
            {
                return Kind == SoftwareEventKind.Error || Kind == SoftwareEventKind.Cancelled ||
                    Kind == SoftwareEventKind.Downloaded || Kind == SoftwareEventKind.Installed || Kind == SoftwareEventKind.Done;
            }
        }
    }
}
