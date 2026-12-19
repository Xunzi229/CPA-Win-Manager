using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CpaManager.Tests
{
    internal static class ViewModelTests
    {
        private static readonly OperationLog Log = new OperationLog("测试", delegate { }, null);

        private static void Drain(BlockingCollection<Action> events, Func<bool> complete)
        {
            while (!complete())
            {
                Action drain;
                Assert.IsTrue(events.TryTake(out drain, 5000), "expected a posted UI event");
                drain();
            }
        }

        public static void SettingsTransactions()
        {
            using (var temp = new TempDir())
            {
                string file = Path.Combine(temp.Path, SettingsStore.SettingsFilename);
                var settings = new ManagerSettings(temp.Path, false);
                int changes = 0, tabChanges = 0;
                settings.PreferencesChanged += changed => { if (changed) changes++; };
                settings.VisibleTabsChanged += delegate { tabChanges++; };
                settings.SetVisibleTabs(new List<string> { "plus" });
                settings.SetSettings(false, "", temp.Path, "4", true, "", false);
                var session = settings.Releases.Current;
                Assert.IsTrue(changes == 1 && tabChanges == 1, "preferences published after commit");
                var restored = new ManagerSettings(temp.Path, true);
                Assert.IsTrue(restored.IncludePrerelease && restored.VisibleTabs[0] == "plus", "preferences round trip");
                restored.SetVisibleTabs(new List<string> { "cli" });
                Assert.Equal("plus", new ManagerSettings(temp.Path, true).VisibleTabs[0], "smoke mode never writes");

                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    settings.Save();
                    Assert.Throws(typeof(IOException), () => settings.SetVisibleTabs(new List<string> { "cli" }), "locked settings file");
                    Assert.Throws(typeof(IOException), () => settings.SetSettings(false, "", Path.Combine(temp.Path, "other"),
                        "2", false, "", false), "failed preference transaction");
                }
                Assert.IsTrue(settings.VisibleTabs[0] == "plus" && tabChanges == 1, "tabs rolled back without publishing");
                Assert.IsTrue(settings.Releases.Current == session && changes == 1 && settings.InstallerDownloadDirectory == temp.Path &&
                    settings.DownloadWorkers == 4, "release session and network options rolled back together");
            }
        }

        private sealed class Projects : IProjectOperations
        {
            public Action<ProjectOperation> Run;
            public ProjectSnapshot Capture(string target)
            {
                return new ProjectSnapshot { Installed = true, Running = false, Service = target, Local = "v1.0.0" };
            }

            public void Execute(ProjectOperation operation) { Run(operation); }
        }

        public static void ProjectStateAndVersions()
        {
            using (var temp = new TempDir())
            using (var events = new BlockingCollection<Action>())
            {
                var settings = new ManagerSettings(temp.Path, false);
                var operations = new Projects { Run = job => job.Versions("v1.0.0", "v2.0.0") };
                using (var model = new ProjectViewModel("cli", settings, Log, events.Add, () => false, true, operations))
                {
                    model.ChangeFolder("first");
                    model.ChangeFolder("second");
                    Drain(events, () => !model.Checking);
                    Assert.Equal(Path.Combine(temp.Path, "second"), model.Service, "late scan cannot overwrite the selected directory");
                    Assert.IsTrue(model.StartCommand.CanExecute(null) && !model.StopCommand.CanExecute(null), "service command states");
                    model.CheckCommand.Execute(null);
                    Assert.IsTrue(model.Busy && !model.CheckCommand.CanExecute(null), "reject duplicate checks");
                    settings.SetSettings(false, "", temp.Path, "4", true, "", false);
                    Drain(events, () => !model.Busy);
                    Assert.IsFalse(model.HasUpdate || settings.ProjectProfiles["cli"].ContainsKey("latest"), "discard stale version event");
                    model.CheckCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(model.HasUpdate && model.InstallCommand.CanExecute(null), "fresh update enables upgrade");
                    var saved = new ManagerSettings(temp.Path, true).ProjectProfiles["cli"];
                    Assert.Equal("second", JsonUtil.GetString(saved, "directory", ""), "preserve relative directory");
                    Assert.Equal("v2.0.0", JsonUtil.GetString(JsonUtil.GetDict(saved, "latest"), model.Target.ToLowerInvariant(), ""), "cache version by directory");
                }
            }
        }

        public static void ProjectProgressAndCancellation()
        {
            using (var temp = new TempDir())
            using (var events = new BlockingCollection<Action>())
            using (var next = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                var settings = new ManagerSettings(temp.Path, true);
                int errors = 0;
                var log = new OperationLog("测试", delegate { }, delegate { errors++; });
                var operations = new Projects();
                operations.Run = delegate(ProjectOperation job)
                {
                    job.Report(30, "正在下载");
                    next.Wait(5000);
                    job.Report(72, "正在下载");
                    finish.Wait(5000);
                    job.Control.CheckCancel();
                };
                using (var model = new ProjectViewModel("plus", settings, log, events.Add, () => false, true, operations))
                {
                    var center = new TaskCenterViewModel(() => false);
                    model.Center = center;
                    model.InstallCommand.Execute(null);
                    Drain(events, () => model.Percent == 30);
                    Assert.IsTrue(model.CanPause && model.CanCancel && model.ShowProgress, "transfer commands enabled");
                    var active = center.Items[0];
                    Assert.IsTrue(active.CanPause && active.CanCancel && active.Name == "CPA-Manager-Plus", "project download shown in task center");
                    active.PauseCommand.Execute(null);
                    Assert.IsTrue(model.IsPaused && model.PauseLabel == "▶", "shared pause command");
                    model.PauseCommand.Execute(null);
                    next.Set();
                    Drain(events, () => model.Percent == 72);
                    Assert.IsFalse(model.CanPause || active.CanPause, "project threshold is distinct from software pages");
                    active.CancelCommand.Execute(null);
                    finish.Set();
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(active.Outcome == TaskOutcome.Cancelled && !active.CanRetry, "project cancellation recorded");
                    Assert.IsTrue(!model.ShowProgress && !model.CanCancel && errors == 0, "cancellation releases controls without error dialog");
                    operations.Run = delegate { throw new IOException("failure"); };
                    model.CheckCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(errors == 1 && model.Status.Contains("failure"), "failure reported once");
                    Assert.IsTrue(center.Items[0].CanRetry, "failed project checks can retry");
                    operations.Run = delegate { };
                    center.RetryFailedCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(center.Items[0].Outcome == TaskOutcome.Success && !center.RetryFailedCommand.CanExecute(null), "project retry completes once");
                }
            }
        }

        private sealed class UpdateHarness : IManagerUpdater, IManagerUpdateHost
        {
            public bool IsClosing { get; set; }
            public bool SaveAllowed = true;
            public bool Confirmed = true;
            public string Blocked;
            public TimeSpan? Delay;
            public int Checks;
            public int Downloads;
            public int Launches;
            public bool Closed;
            public bool FailCheck;

            public void ScheduleCheck(TimeSpan? delay) { Delay = delay; }
            public bool SavePendingSettings() { return SaveAllowed; }
            public bool ConfirmUpdate(string tag) { return Confirmed; }
            public string PrepareForRestart() { return Blocked; }
            public void CloseForUpdate() { Closed = true; }

            public ManagerReleaseInfo Check(NetworkRoute route, bool prerelease)
            {
                Checks++;
                if (FailCheck) throw new IOException("offline");
                return new ManagerReleaseInfo("v2.0.0", "package", "checksums");
            }

            public string Prepare(ManagerReleaseInfo release, NetworkRoute route, Action<double?, string> report, int workers, DownloadControl control)
            {
                Downloads++;
                report(50, "下载中");
                control.BeginCommit();
                return "verified-stage";
            }

            public void Launch(string stage)
            {
                Assert.Equal("verified-stage", stage, "launch only verified stage");
                Launches++;
            }
        }

        public static void ManagerCheckLifecycle()
        {
            using (var temp = new TempDir())
            using (var events = new BlockingCollection<Action>())
            {
                var settings = new ManagerSettings(temp.Path, false);
                var host = new UpdateHarness();
                using (var model = new ManagerUpdateViewModel(settings, "1.0.0", Log, host, host, events.Add))
                {
                    model.AutoCheck();
                    Assert.IsTrue(model.Busy && model.IsIndeterminate && !model.CheckCommand.CanExecute(null), "check starts once");
                    Action oldResult;
                    Assert.IsTrue(events.TryTake(out oldResult, 5000), "check result queued");
                    settings.SetSettings(false, "", temp.Path, "4", true, "", false);
                    oldResult();
                    Assert.IsTrue(settings.Releases.ManagerRelease == null && !model.Busy, "old preference cannot supply an update");
                    model.CheckCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(model.InstallCommand.CanExecute(null) && model.Status.Contains("v2.0.0"), "new release published");
                    var restored = new ManagerSettings(temp.Path, true);
                    Assert.IsTrue(restored.Releases.ManagerLastCheck.HasValue && restored.Releases.ManagerRelease != null, "check persisted");
                    model.AutoCheck();
                    Assert.IsTrue(host.Checks == 2 && host.Delay == TimeSpan.FromMinutes(5), "not due, bounded reschedule");
                    host.FailCheck = true;
                    model.CheckCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(model.Status.Contains("offline") && model.CheckCommand.CanExecute(null), "check failure releases busy state");
                }
            }
        }

        public static void ManagerUpdateBindings()
        {
            using (var temp = new TempDir())
            using (var events = new BlockingCollection<Action>())
            {
                var settings = new ManagerSettings(temp.Path, true);
                var host = new UpdateHarness();
                using (var model = new ManagerUpdateViewModel(settings, "1.0.0", Log, host, host, events.Add))
                {
                    var app = Application.Current;
                    ShutdownMode previous = app.ShutdownMode;
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    var owner = new Window { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                    try
                    {
                        owner.Show();
                        var dialog = new SettingsWindow(owner, settings, model, Log);
                        var body = (StackPanel)dialog.Content;
                        StackPanel update = null;
                        foreach (UIElement child in body.Children)
                        {
                            var group = child as GroupBox;
                            var content = group == null ? null : group.Content as StackPanel;
                            if (content != null && content.DataContext == model) update = content;
                        }
                        Assert.IsTrue(update != null, "settings uses the shared update model");
                        var status = (TextBlock)update.Children[0];
                        var progress = (ProgressBar)update.Children[1];
                        var actions = (StackPanel)update.Children[2];
                        var check = (Button)actions.Children[0];
                        var install = (Button)actions.Children[1];
                        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
                        Assert.IsTrue(check.IsEnabled && !install.IsEnabled && status.Text == model.Status, "initial update bindings");
                        check.Command.Execute(null);
                        Assert.IsTrue(progress.Visibility == Visibility.Visible && progress.IsIndeterminate && !check.IsEnabled, "busy bindings");
                        Drain(events, () => !model.Busy);
                        Assert.IsTrue(install.IsEnabled && status.Text.Contains("v2.0.0") && progress.Visibility == Visibility.Collapsed, "release bindings");
                        dialog.Close();
                    }
                    finally
                    {
                        owner.Close();
                        app.ShutdownMode = previous;
                    }
                }
            }
        }

        public static void ManagerRestartGuards()
        {
            using (var temp = new TempDir())
            using (var events = new BlockingCollection<Action>())
            {
                var settings = new ManagerSettings(temp.Path, true);
                settings.Releases.ManagerRelease = new ManagerReleaseInfo("v2.0.0", "package", "checksums");
                var host = new UpdateHarness { SaveAllowed = false };
                using (var model = new ManagerUpdateViewModel(settings, "1.0.0", Log, host, host, events.Add))
                {
                    model.InstallCommand.Execute(null);
                    host.SaveAllowed = true;
                    host.Confirmed = false;
                    model.InstallCommand.Execute(null);
                    Assert.IsTrue(!model.Busy && host.Downloads == 0, "save and confirmation precede download");
                    host.Confirmed = true;
                    host.Blocked = "设置保存失败";
                    bool progress = false;
                    model.PropertyChanged += delegate { if (model.Percent == 50) progress = true; };
                    model.InstallCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(progress && host.Launches == 0 && !host.Closed && model.Status == host.Blocked, "failed final save prevents launch");
                    host.Blocked = null;
                    model.InstallCommand.Execute(null);
                    Drain(events, () => !model.Busy);
                    Assert.IsTrue(host.Launches == 1 && host.Closed, "launch once before closing");
                }
            }
        }
    }
}
