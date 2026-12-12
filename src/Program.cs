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

            try
            {
                HttpEngine.InitializeSecurity();
                if (waitForPid.HasValue) Elevation.WaitForPreviousManager(waitForPid.Value, 120);
                if (!string.IsNullOrEmpty(smokeReport)) return RunWindow(smokeReport);

                string executable = AppPaths.ExecutablePath;
                using (SingleInstance instance = new SingleInstance(executable))
                {
                    if (!instance.IsFirst)
                    {
                        SingleInstance.FocusExistingWindow(executable, 5.0);
                        return 0;
                    }
                    return RunWindow(null);
                }
            }
            catch (Exception error)
            {
                var log = new OperationLog(SingleInstance.WindowTitle, entry => Console.Error.Write(entry.Format()),
                    (title, message) => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error));
                log.Report("程序无法继续运行", error, string.IsNullOrEmpty(smokeReport));
                return 1;
            }
        }

        private static int RunWindow(string smokeReport)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            AppTheme.ApplyToApplication(app);
            return app.Run(new MainWindow(smokeReport));
        }
    }
}
