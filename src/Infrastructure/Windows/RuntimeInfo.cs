using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace CpaManager
{
    public static class RuntimeInfo
    {
        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr pszPath);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsWow64Process2(IntPtr hProcess, out ushort pProcessMachine, out ushort pNativeMachine);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string DefaultDownloadDirectory()
        {
            try
            {
                Guid downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                IntPtr ptr;
                if (SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    try
                    {
                        string path = Marshal.PtrToStringUni(ptr);
                        if (!string.IsNullOrEmpty(path)) return path;
                    }
                    finally
                    {
                        CoTaskMemFree(ptr);
                    }
                }
            }
            catch
            {
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static string WindowsArchitecture()
        {
            string machine = "";
            try
            {
                ushort procMachine, nativeMachine;
                if (IsWow64Process2(GetCurrentProcess(), out procMachine, out nativeMachine))
                {
                    if (nativeMachine == 0x8664) machine = "AMD64";
                    else if (nativeMachine == 0xAA64) machine = "ARM64";
                    else if (nativeMachine == 0x014c) machine = "X86";
                }
            }
            catch (EntryPointNotFoundException)
            {
                machine = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            }
            catch
            {
                machine = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            }
            if (string.IsNullOrEmpty(machine))
            {
                machine = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            }
            string upper = machine.ToUpperInvariant();
            if (upper == "AMD64") return "amd64";
            if (upper == "ARM64") return "arm64";
            if (upper == "X86" || upper == "I386") return "x86";
            throw new InvalidOperationException("不支持的 Windows 系统架构：" + (string.IsNullOrEmpty(machine) ? "未知" : machine) + "。");
        }

        public static string ExecutableArchitecture(string path)
        {
            try
            {
                using (FileStream fs = File.OpenRead(path))
                {
                    byte[] dos = new byte[64];
                    if (fs.Read(dos, 0, 64) != 64 || dos[0] != 'M' || dos[1] != 'Z') return null;
                    int peOffset = BitConverter.ToInt32(dos, 60);
                    if (peOffset < 0 || peOffset > 1024 * 1024) return null;
                    fs.Seek(peOffset, SeekOrigin.Begin);
                    byte[] peHeader = new byte[24];
                    if (fs.Read(peHeader, 0, 24) != 24) return null;
                    if (peHeader[0] != 'P' || peHeader[1] != 'E' || peHeader[2] != 0 || peHeader[3] != 0) return null;
                    ushort machine = BitConverter.ToUInt16(peHeader, 4);
                    ushort optSize = BitConverter.ToUInt16(peHeader, 20);
                    if (machine == 0x8664) return "amd64";
                    if (machine == 0xAA64) return "arm64";
                    if (machine == 0x014c)
                    {
                        // Check if managed AnyCPU PE (PE32 with CLR header and ILONLY without 32BITREQUIRED)
                        ushort numSections = BitConverter.ToUInt16(peHeader, 6);
                        if (optSize >= 216)
                        {
                            byte[] opt = new byte[optSize];
                            if (fs.Read(opt, 0, optSize) == optSize)
                            {
                                ushort magic = BitConverter.ToUInt16(opt, 0);
                                int ddOffset = (magic == 0x10B) ? 96 : 112;
                                if (ddOffset + 14 * 8 + 8 <= optSize)
                                {
                                    uint clrRva = BitConverter.ToUInt32(opt, ddOffset + 14 * 8);
                                    uint clrSize = BitConverter.ToUInt32(opt, ddOffset + 14 * 8 + 4);
                                    if (clrRva != 0 && clrSize >= 20)
                                    {
                                        uint cor20Flags = ReadCor20Flags(fs, peOffset + 24 + optSize, numSections, clrRva);
                                        bool ilOnly = (cor20Flags & 0x00000001u) != 0;
                                        bool req32 = (cor20Flags & 0x00000002u) != 0;
                                        if (ilOnly && !req32)
                                        {
                                            // AnyCPU .NET IL assembly can run natively on x64 and arm64
                                            return "anycpu";
                                        }
                                        return "x86";
                                    }
                                }
                            }
                        }
                        return "x86";
                    }
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static uint ReadCor20Flags(FileStream fs, long sectionTableOffset, ushort numSections, uint clrRva)
        {
            try
            {
                fs.Seek(sectionTableOffset, SeekOrigin.Begin);
                byte[] sec = new byte[40];
                for (int i = 0; i < numSections && i < 96; i++)
                {
                    if (fs.Read(sec, 0, 40) != 40) return 0;
                    uint virtSize = BitConverter.ToUInt32(sec, 8);
                    uint virtAddr = BitConverter.ToUInt32(sec, 12);
                    uint rawSize = BitConverter.ToUInt32(sec, 16);
                    uint rawPtr = BitConverter.ToUInt32(sec, 20);
                    uint span = virtSize > rawSize ? virtSize : rawSize;
                    if (clrRva >= virtAddr && clrRva < virtAddr + span && rawPtr != 0)
                    {
                        long fileOffset = (long)rawPtr + (long)(clrRva - virtAddr);
                        fs.Seek(fileOffset, SeekOrigin.Begin);
                        byte[] cor20 = new byte[20];
                        if (fs.Read(cor20, 0, 20) == 20)
                        {
                            return BitConverter.ToUInt32(cor20, 16);
                        }
                        return 0;
                    }
                }
            }
            catch
            {
            }
            return 0;
        }

        public static bool ArchitectureCompatible(string path)
        {
            string installed = ExecutableArchitecture(path);
            return installed == null || installed == "anycpu" || installed == WindowsArchitecture();
        }

        public static void GetDpiScale(Visual visual, out double scaleX, out double scaleY)
        {
            scaleX = 1.0;
            scaleY = 1.0;
            try
            {
                if (visual != null)
                {
                    PresentationSource src = PresentationSource.FromVisual(visual);
                    if (src != null && src.CompositionTarget != null)
                    {
                        Matrix m = src.CompositionTarget.TransformToDevice;
                        if (m.M11 > 0.1 && m.M22 > 0.1)
                        {
                            scaleX = m.M11;
                            scaleY = m.M22;
                            return;
                        }
                    }
                }
            }
            catch { }

            IntPtr hdc = IntPtr.Zero;
            try
            {
                hdc = GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    int dpiX = GetDeviceCaps(hdc, 88); // LOGPIXELSX
                    int dpiY = GetDeviceCaps(hdc, 90); // LOGPIXELSY
                    if (dpiX > 0) scaleX = dpiX / 96.0;
                    if (dpiY > 0) scaleY = dpiY / 96.0;
                }
            }
            catch { }
            finally
            {
                if (hdc != IntPtr.Zero)
                {
                    try { ReleaseDC(IntPtr.Zero, hdc); } catch { }
                }
            }
        }

        public static void MonitorWorkAreaDip(double dipX, double dipY, Visual visual,
            double fbLeft, double fbTop, double fbRight, double fbBottom,
            out double left, out double top, out double right, out double bottom)
        {
            double sx, sy;
            GetDpiScale(visual, out sx, out sy);
            int px = (int)Math.Round(dipX * sx);
            int py = (int)Math.Round(dipY * sy);
            int pFbL = (int)Math.Round(fbLeft * sx);
            int pFbT = (int)Math.Round(fbTop * sy);
            int pFbR = (int)Math.Round(fbRight * sx);
            int pFbB = (int)Math.Round(fbBottom * sy);
            int pL, pT, pR, pB;
            MonitorWorkArea(px, py, pFbL, pFbT, pFbR, pFbB, out pL, out pT, out pR, out pB);
            left = pL / sx;
            top = pT / sy;
            right = pR / sx;
            bottom = pB / sy;
        }

        public static void MonitorWorkArea(int x, int y, int fbLeft, int fbTop, int fbRight, int fbBottom,
                                           out int left, out int top, out int right, out int bottom)
        {
            POINT pt = new POINT();
            pt.X = x;
            pt.Y = y;
            IntPtr handle = MonitorFromPoint(pt, 2);
            MONITORINFO info = new MONITORINFO();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (handle != IntPtr.Zero && GetMonitorInfoW(handle, ref info))
            {
                left = info.rcWork.Left;
                top = info.rcWork.Top;
                right = info.rcWork.Right;
                bottom = info.rcWork.Bottom;
                return;
            }
            left = fbLeft;
            top = fbTop;
            right = fbRight;
            bottom = fbBottom;
        }

        public static string[] CommandLineToArgs(string cmdLine)
        {
            int count;
            IntPtr ptr = CommandLineToArgvW(cmdLine, out count);
            if (ptr == IntPtr.Zero) throw new InvalidOperationException("无法解析原程序的配置参数。");
            try
            {
                string[] args = new string[count];
                for (int i = 0; i < count; i++)
                {
                    IntPtr strPtr = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                    args[i] = Marshal.PtrToStringUni(strPtr);
                }
                return args;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
    }
}
