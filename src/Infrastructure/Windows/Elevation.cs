using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace CpaManager
{
    public static class Elevation
    {
        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr ShellExecuteW(
            IntPtr hwnd, string lpOperation, string lpFile, string lpParameters, string lpDirectory, int nShowCmd);

        public static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void LaunchElevatedManager()
        {
            string exe = AppPaths.ExecutablePath;
            int pid = Process.GetCurrentProcess().Id;
            string args = "--wait-for-pid " + pid.ToString(CultureInfo.InvariantCulture);
            IntPtr res = ShellExecuteW(IntPtr.Zero, "runas", exe, args, AppPaths.Root, 1);
            if (res.ToInt64() <= 32)
            {
                throw new IOException("未能以管理员身份启动管理器。");
            }
        }

        public static void WaitForPreviousManager(int pid, int timeoutSeconds)
        {
            try
            {
                string currentExe = Path.GetFullPath(AppPaths.ExecutablePath);
                string targetExe = ProcessServiceHelper.TryGetProcessImagePath(pid);
                if (!string.IsNullOrEmpty(targetExe) && !string.Equals(Path.GetFullPath(targetExe), currentExe, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                using (Process p = Process.GetProcessById(pid))
                {
                    if (!p.WaitForExit(timeoutSeconds * 1000))
                    {
                        throw new InvalidOperationException("旧管理器尚未退出，请关闭后重试。");
                    }
                }
            }
            catch (ArgumentException)
            {
                // Process already exited
            }
        }
    }
}
