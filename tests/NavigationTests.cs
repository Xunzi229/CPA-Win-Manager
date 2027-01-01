using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CpaManager.Tests
{
    internal static class NavigationTests
    {
        private static readonly OperationLog TestLog = new OperationLog("导航", delegate { }, null);

        private sealed class Page : TaskProgressViewModel, IManagerPage
        {
            public Page(string key) : base(key, TestLog, "") { RootElement = new Grid(); }
            string IManagerPage.PageKey { get { return PageKey; } }
            public UIElement RootElement { get; private set; }
            public bool Busy { get; set; }
            public bool Checking { get; set; }
            public bool PendingDownloads { get; set; }
            public override bool CanCancel { get { return Busy || PendingDownloads; } }
            public int Stops;
            public int Saves;
            public int Disposals;
            public bool RejectSave;
            public readonly List<bool> Activation = new List<bool>();

            public string TargetDirectory() { return PageKey; }
            public void SetActive(bool active) { Activation.Add(active); }
            public void TogglePause() { PauseCommand.Execute(null); }
            public override void RequestStop() { Stops++; }
            public bool Persist(bool quiet) { Saves++; return !RejectSave; }
            public void DisposeResources() { Disposals++; }
            public void Changed() { RefreshControls(); }
        }

        public static void PageNavigationAndTaskRouting()
        {
            using (var temp = new TempDir())
            {
                var settings = new ManagerSettings(temp.Path, true);
                var panel = new LogPanelControl(delegate { }, 6, 6);
                var pages = new PageNavigator(settings, panel, TestLog);
                var portable = new Page("custom");
                var installer = new Page("installers");
                var cli = new Page("cli");
                Assert.Throws(typeof(ArgumentException), () => pages.Register("portable", portable, installer), "reject mismatched task model");
                pages.Register("cli", cli, cli);
                pages.Register("package", installer, installer);
                pages.Register("portable", portable, portable);
                Assert.Throws(typeof(ArgumentException), () => pages.Register("package", installer, installer), "unique navigation key");
                pages.Start();
                pages.Start();
                Assert.IsTrue(pages.ActivePage == portable && portable.Activation.Count == 1, "first visible tab activated once");
                var portableTab = (TabItem)pages.Tabs.Items[0];
                var installerTab = (TabItem)pages.Tabs.Items[1];
                var cliTab = (TabItem)pages.Tabs.Items[2];
                Assert.IsTrue(cliTab.Visibility == Visibility.Collapsed && cli.Activation.Count == 0, "hidden tab follows default order");
                pages.Tabs.SelectedIndex = 1;
                Assert.IsTrue(pages.ActivePage == installer && portable.Activation.Count == 2 && !portable.Activation[1], "deactivate before switching");
                settings.SetVisibleTabs(new List<string> { "portable", "package" }, new List<string> { "package", "plus", "cli", "portable" });
                Assert.IsTrue(pages.Tabs.Items[0] == installerTab && pages.Tabs.Items[1] == cliTab && pages.Tabs.Items[2] == portableTab,
                    "move existing tabs including hidden pages and skip unregistered pages");
                Assert.IsTrue(pages.Tabs.SelectedItem == installerTab && pages.ActivePage == installer && installer.Activation.Count == 1,
                    "reordering preserves selection without restarting the active page");
                var report = new Dictionary<string, object>();
                pages.WriteSmokeReport(report);
                Assert.Equal("安装向导软件,免安装软件", string.Join(",", (List<object>)report["tabs"]), "smoke reflects visible tab order");
                portable.PendingDownloads = true;
                portable.Changed();
                Assert.IsTrue(pages.TaskPage == portable && panel.StopButtonVisible, "fallback to background task");
                installer.Busy = true;
                Assert.IsTrue(pages.TaskPage == installer, "selected page takes precedence");
                settings.SetVisibleTabs(new List<string> { "portable" });
                Assert.IsTrue(pages.ActivePage == portable && (string)pages.Tabs.Tag == "SingleTab", "hidden selection falls back");
                portable.PendingDownloads = false;
                Assert.IsTrue(pages.HasWork && pages.TaskPage == installer && installer.Stops == 0, "hidden page still owns its work");
                settings.SetVisibleTabs(new List<string> { "portable", "package" });
                Assert.IsTrue(pages.Tabs.Tag == null && pages.ActivePage == portable && portable.Activation.Count == 3, "preserve current selection");
                pages.SetSuspended(true);
                Assert.IsTrue(pages.ActivePage == null && pages.HasWork, "suspending polling does not cancel work");
                pages.SetSuspended(false);
                Assert.IsTrue(pages.ActivePage == portable, "resume selected page");
                installer.Busy = false;
                installer.Changed();
                Assert.IsFalse(panel.StopButtonVisible, "completion hides controls");
                settings.SetVisibleTabs(new List<string> { "cli", "package" });
                Assert.IsTrue(pages.ActivePage == installer && cliTab.Visibility == Visibility.Visible, "hidden selection falls back in configured order");
                pages.Dispose();
                pages.Dispose();
                Assert.Throws(typeof(ObjectDisposedException), pages.Start, "no subscriptions after disposal");
                settings.SetVisibleTabs(new List<string> { "package" });
                Assert.IsTrue(pages.ActivePage == null && portable.Disposals == 1 && installer.Disposals == 1, "dispose and detach exactly once");
            }
        }

        public static void WindowInteractionOwnership()
        {
            using (var temp = new TempDir())
            {
                var settings = new ManagerSettings(temp.Path, true);
                var app = Application.Current;
                var previous = app.ShutdownMode;
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var owner = new Window { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                var pages = new PageNavigator(settings, new LogPanelControl(delegate { }, 6, 6), TestLog);
                var windows = new WindowInteractions(owner, settings, TestLog);
                var lifecycle = new ManagerLifecycle(owner, settings, windows, pages, TestLog, delegate { }, true);
                try
                {
                    owner.Show();
                    SettingsWindow first = null;
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        bool saved = false;
                        owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                        {
                            var dialog = (SettingsWindow)owner.OwnedWindows[0];
                            try
                            {
                                dialog.Opacity = 0;
                                bool duplicate = false;
                                var guard = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                                {
                                    foreach (Window child in owner.OwnedWindows)
                                    {
                                        if (child == dialog) continue;
                                        duplicate = true;
                                        child.Close();
                                    }
                                }));
                                windows.ShowSettings(lifecycle.Update);
                                guard.Abort();
                                saved = !duplicate && dialog.Owner == owner && dialog != first && owner.OwnedWindows.Count == 1
                                    && windows.SaveSettings(false) && dialog.IsVisible && windows.SaveSettings(true);
                                first = dialog;
                            }
                            finally { if (dialog.IsVisible) dialog.Close(); }
                        }));
                        windows.ShowSettings(lifecycle.Update);
                        Assert.IsTrue(saved && owner.OwnedWindows.Count == 0, "one owned dialog, save in place, close and reopen");
                    }
                }
                finally
                {
                    owner.Close();
                    app.ShutdownMode = previous;
                }
            }
        }

        public static void CloseRetryAndCleanup()
        {
            using (var temp = new TempDir())
            {
                var settings = new ManagerSettings(temp.Path, true);
                settings.SetVisibleTabs(new List<string> { "cli" });
                var app = Application.Current;
                var previous = app.ShutdownMode;
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var owner = new Window { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                var pages = new PageNavigator(settings, new LogPanelControl(delegate { }, 6, 6), TestLog);
                var page = new Page("cli") { Checking = true, RejectSave = true };
                var windows = new WindowInteractions(owner, settings, TestLog);
                var lifecycle = new ManagerLifecycle(owner, settings, windows, pages, TestLog, delegate { }, false);
                bool closed = false;
                owner.Closed += delegate { closed = true; };
                try
                {
                    pages.Register("cli", page, page);
                    pages.Start();
                    owner.Content = pages.Tabs;
                    owner.Show();
                    lifecycle.ScheduleCheck(null);
                    owner.Close();
                    owner.Close();
                    Assert.IsTrue(lifecycle.IsClosing && page.Stops == 1 && page.Saves == 0, "defer close, stop only once");
                    lifecycle.PostTaskEvents(delegate { page.Checking = false; });
                    lifecycle.PostTaskEvents(delegate { });
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    Assert.IsTrue(!closed && !lifecycle.IsClosing && page.Saves == 1 && pages.ActivePage == page, "failed save resumes without duplicate close");
                    Assert.IsTrue(lifecycle.Update.CheckCommand.CanExecute(null), "update command restored after failed close");
                    page.RejectSave = false;
                    owner.Close();
                    Assert.IsTrue(closed && page.Disposals == 1 && page.Saves == 2, "next close saves and releases resources");
                    bool late = false;
                    lifecycle.PostTaskEvents(delegate { late = true; });
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    Assert.IsFalse(late, "ignore callbacks after close");
                }
                finally
                {
                    page.RejectSave = false;
                    page.Checking = false;
                    if (!closed) owner.Close();
                    app.ShutdownMode = previous;
                }
            }
        }
    }
}
