using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CpaManager
{
    public sealed class SingleInstance : IDisposable
    {
        public const string WindowTitle = "OpenShelf";

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateMutexW(IntPtr lpMutexAttributes, bool bInitialOwner, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private const int ERROR_ALREADY_EXISTS = 183;
        private const int SW_RESTORE = 9;

        private IntPtr _handle;
        public bool IsFirst { get; private set; }

        public SingleInstance(string executablePath)
        {
            string resolved = Path.GetFullPath(executablePath).ToLowerInvariant();
            string name = "Local\\CPA-Unified-Manager-" + FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(resolved));
            _handle = CreateMutexW(IntPtr.Zero, false, name);
            int lastErr = Marshal.GetLastWin32Error();
            if (_handle == IntPtr.Zero)
            {
                if (lastErr == 5)
                {
                    IsFirst = false;
                    return;
                }
                throw new Win32Exception(lastErr);
            }
            IsFirst = lastErr != ERROR_ALREADY_EXISTS;
        }

        public static bool FocusExistingWindow(string executablePath, double timeoutSeconds)
        {
            string target = Path.GetFullPath(executablePath).ToLowerInvariant();
            string procName = Path.GetFileNameWithoutExtension(target);
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                HashSet<uint> pids = new HashSet<uint>();
                Process[] all = string.IsNullOrEmpty(procName) ? Process.GetProcesses() : Process.GetProcessesByName(procName);
                for (int i = 0; i < all.Length; i++)
                {
                    try
                    {
                        string path = ProcessServiceHelper.TryGetProcessImagePath(all[i].Id);
                        if (!string.IsNullOrEmpty(path) && string.Equals(Path.GetFullPath(path).ToLowerInvariant(), target, StringComparison.Ordinal))
                        {
                            pids.Add((uint)all[i].Id);
                        }
                    }
                    catch { }
                    finally { try { all[i].Dispose(); } catch { } }
                }
                IntPtr found = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hwnd, IntPtr lparam)
                {
                    uint pid;
                    GetWindowThreadProcessId(hwnd, out pid);
                    if (pids.Contains(pid))
                    {
                        int len = GetWindowTextLengthW(hwnd);
                        if (len > 0)
                        {
                            StringBuilder sb = new StringBuilder(len + 1);
                            GetWindowTextW(hwnd, sb, sb.Capacity);
                            string title = sb.ToString();
                            if (title == WindowTitle || title.StartsWith(WindowTitle + " v", StringComparison.Ordinal))
                            {
                                found = hwnd;
                                return false;
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);
                if (found != IntPtr.Zero)
                {
                    ShowWindow(found, SW_RESTORE);
                    SetForegroundWindow(found);
                    return true;
                }
                if (sw.Elapsed.TotalSeconds >= timeoutSeconds)
                {
                    return false;
                }
                Thread.Sleep(100);
            }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}
