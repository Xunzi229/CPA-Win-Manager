using System.Windows;

namespace CpaManager
{
    public interface IManagerPage
    {
        string PageKey { get; }
        bool Busy { get; }
        bool Checking { get; }
        bool PendingDownloads { get; }
        bool CanPause { get; }
        bool IsPaused { get; }
        bool CanCancel { get; }
        UIElement RootElement { get; }
        string TargetDirectory();
        bool Persist(bool quiet);
        void TogglePause();
        void RequestStop();
        void SetActive(bool active);
        void DisposeResources();
    }
}
