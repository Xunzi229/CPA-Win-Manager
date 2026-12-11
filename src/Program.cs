using System;
using System.Globalization;
using System.Windows;

namespace CpaManager
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try { AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false); } catch { }
            HttpEngine.InitializeSecurity();

            string smokeReport = null;
            int? waitForPid = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--smoke-report" && i + 1 < args.Length)
                {
                    smokeReport = args[++i];
                }
                else if (args[i] == "--wait-for-pid" && i + 1 < args.Length)
                {
                    int pid;
                    if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out pid))
                    {
                        waitForPid = pid;
                    }
                }
            }

            if (waitForPid.HasValue)
            {
                try
                {
                    Elevation.WaitForPreviousManager(waitForPid.Value, 120);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, SingleInstance.WindowTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return 1;
                }
            }

            if (!string.IsNullOrEmpty(smokeReport))
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                AppTheme.ApplyToApplication(app);
                MainWindow win = new MainWindow(smokeReport);
                return app.Run(win);
            }

            string executable = AppPaths.ExecutablePath;
            using (SingleInstance instance = new SingleInstance(executable))
            {
                if (!instance.IsFirst)
                {
                    SingleInstance.FocusExistingWindow(executable, 5.0);
                    return 0;
                }
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                AppTheme.ApplyToApplication(app);
                MainWindow win = new MainWindow(null);
                return app.Run(win);
            }
        }
    }
}
