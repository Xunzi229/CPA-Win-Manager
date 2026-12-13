using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace CpaManager
{
    internal interface IPageRuntime
    {
        bool IsClosing { get; }
        bool Blocked { get; }
        void PostTaskEvents(Action drain);
    }

    internal sealed class ManagerLifecycle : IPageRuntime, IManagerUpdateHost
    {
        private readonly Window _window;
        private readonly ManagerSettings _settings;
        private readonly WindowInteractions _windows;
        private readonly PageNavigator _pages;
        private readonly OperationLog _log;
        private readonly Action _capture;
        private readonly DispatcherTimer _autoCheck = new DispatcherTimer();
        private readonly bool _smoke;
        private bool _cacheWriting;
        private bool _cacheWriteRequested;
        private bool _retryPosted;
        private bool _approved;
        private bool _closed;

        public ManagerUpdateViewModel Update { get; private set; }
        public bool IsClosing { get; private set; }
        public bool Blocked { get { return IsClosing || Update.Busy; } }

        public ManagerLifecycle(Window window, ManagerSettings settings, WindowInteractions windows, PageNavigator pages,
            OperationLog log, Action capture, bool smoke)
        {
            _window = window;
            _settings = settings;
            _windows = windows;
            _pages = pages;
            _log = log;
            _capture = capture;
            _smoke = smoke;
            Update = new ManagerUpdateViewModel(settings, AppVersion.CurrentVersion(), log, this, new ManagerUpdater(), PostTaskEvents);
            _autoCheck.Tick += delegate
            {
                _autoCheck.Stop();
                Update.AutoCheck();
            };
            _window.Loaded += OnLoaded;
            _window.StateChanged += OnStateChanged;
            _window.Closing += OnClosing;
            _window.Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            _window.Loaded -= OnLoaded;
            OnStateChanged(sender, args);
            if (_smoke) return;
            if (_settings.ProfileStore.HasLegacy) SaveCatalogs();
            ScheduleCheck(TimeSpan.FromSeconds(2));
        }

        private void OnStateChanged(object sender, EventArgs args)
        {
            _pages.SetSuspended(IsClosing || _window.WindowState == WindowState.Minimized);
        }

        public void PostTaskEvents(Action drain)
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                if (_closed) return;
                drain();
                _pages.RefreshControls();
                CloseWhenIdle();
            }));
        }

        private void ReportCacheErrors(string errors)
        {
            if (!string.IsNullOrEmpty(errors)) _log.Report("版本缓存写入失败，配置仍可保存", new OperationFailure(FailureKind.Storage, errors));
        }

        public async void SaveCatalogs()
        {
            if (_smoke || _closed) return;
            if (_cacheWriting)
            {
                _cacheWriteRequested = true;
                return;
            }
            _cacheWriting = true;
            try
            {
                do
                {
                    _cacheWriteRequested = false;
                    string errors = await WorkScheduler.Operations.Run(() => _settings.ProfileStore.Flush());
                    if (_closed) return;
                    ReportCacheErrors(errors);
                    if (_settings.ProfileStore.FinishMigration()) _settings.Save();
                } while (_cacheWriteRequested && _settings.ProfileStore.IsDirty);
            }
            catch (Exception error) { _log.Report("保存版本缓存或迁移配置失败", error); }
            finally
            {
                _cacheWriting = false;
                CloseWhenIdle();
            }
        }

        public void ScheduleCheck(TimeSpan? delay)
        {
            _autoCheck.Stop();
            if (!delay.HasValue || _smoke || IsClosing) return;
            _autoCheck.Interval = delay.Value;
            _autoCheck.Start();
        }

        public bool SavePendingSettings() { return _windows.SaveSettings(false); }

        public bool ConfirmUpdate(string tag)
        {
            if (_pages.HasWork)
            {
                _windows.Info("操作进行中", "请等待项目操作完成后更新管理器。");
                return false;
            }
            return _windows.Confirm("更新管理器",
                string.Format(CultureInfo.InvariantCulture,
                    "更新到 {0}？\n下载校验后管理器将自动关闭并重启。配置和两个项目的服务保持不变。\n\n是否立即开始异步下载并更新？",
                    tag), false);
        }

        public string PrepareForRestart()
        {
            if (_pages.HasWork || _cacheWriting)
                throw new InvalidOperationException("项目操作正在进行，请完成后重新更新管理器。");
            return SaveBeforeClose();
        }

        private string SaveBeforeClose()
        {
            _capture();
            if (!_windows.SaveSettings(true)) return "设置尚未保存，请处理后重试。";
            if (!_pages.Persist()) return "设置保存失败，已取消更新。";
            return null;
        }

        public void CloseForUpdate()
        {
            _approved = true;
            _window.Close();
        }

        private bool HasWork { get { return Update.Busy || _cacheWriting || _pages.HasWork; } }

        private void CloseWhenIdle()
        {
            if (!IsClosing || _closed || _retryPosted || HasWork) return;
            _retryPosted = true;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                _retryPosted = false;
                if (IsClosing && !_closed && !HasWork) _window.Close();
            }));
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (_approved || _smoke) return;
            _autoCheck.Stop();
            bool alreadyStopping = IsClosing;
            IsClosing = true;
            _pages.SetSuspended(true);
            if (HasWork)
            {
                args.Cancel = true;
                if (!alreadyStopping)
                {
                    Update.RequestStop();
                    _pages.RequestStop();
                }
                CloseWhenIdle();
                return;
            }

            if (_settings.ProfileStore.IsDirty) ReportCacheErrors(_settings.ProfileStore.Flush());
            if (SaveBeforeClose() == null) return;
            args.Cancel = true;
            IsClosing = false;
            OnStateChanged(sender, args);
            Update.ResumeAfterCloseCancelled();
        }

        private void OnClosed(object sender, EventArgs args)
        {
            _closed = true;
            IsClosing = true;
            _window.Loaded -= OnLoaded;
            _window.StateChanged -= OnStateChanged;
            _window.Closing -= OnClosing;
            _window.Closed -= OnClosed;
            _autoCheck.Stop();
            Update.Dispose();
            _pages.Dispose();
            if (!_smoke && _settings.ProfileStore.IsDirty) ReportCacheErrors(_settings.ProfileStore.Flush());
        }
    }
}
