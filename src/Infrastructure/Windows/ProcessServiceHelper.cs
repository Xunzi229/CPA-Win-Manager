using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CpaManager
{
    public sealed class DiscoveredServer
    {
        public int ProcessId;
        public string CommandLine;
        public Dictionary<string, string> Environment;
    }

    public sealed class TcpListenerInfo
    {
        public int Pid;
        public IPAddress Address;
        public int Port;
    }

    public static class ProcessServiceHelper
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;
        private const int ERROR_ACCESS_DENIED = 5;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out int lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, ref PROCESS_BASIC_INFORMATION processInformation, int processInformationLength, out int returnLength);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, out IntPtr wow64Peb, int processInformationLength, out int returnLength);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr Reserved1;
            public IntPtr PebBaseAddress;
            public IntPtr Reserved2_0;
            public IntPtr Reserved2_1;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        private const uint TH32CS_SNAPPROCESS = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        public static string TryGetProcessImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(h, 0, sb, ref size))
                {
                    return sb.ToString();
                }
                return null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        private static string GetProcessImagePathOrThrowOnDenied(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_ACCESS_DENIED)
                {
                    throw new InvalidOperationException("无法读取服务进程，请使用启动该服务的同一 Windows 用户运行管理器。");
                }
                return null;
            }
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(h, 0, sb, ref size))
                {
                    return sb.ToString();
                }
                return null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static List<DiscoveredServer> DiscoverServers(string root, string executable, bool includeEnvironment)
        {
            string expected = Path.GetFullPath(Path.Combine(root, executable));
            List<DiscoveredServer> servers = new List<DiscoveredServer>();
            string procBaseName = Path.GetFileNameWithoutExtension(executable);
            Process[] candidates = Process.GetProcessesByName(procBaseName);
            for (int i = 0; i < candidates.Length; i++)
            {
                Process p = candidates[i];
                try
                {
                    int pid = p.Id;
                    string path = GetProcessImagePathOrThrowOnDenied(pid);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!string.Equals(Path.GetFullPath(path), expected, StringComparison.OrdinalIgnoreCase)) continue;

                    string cmdLine;
                    Dictionary<string, string> env;
                    ReadProcessCommandAndEnv(pid, includeEnvironment, out cmdLine, out env);

                    DiscoveredServer srv = new DiscoveredServer();
                    srv.ProcessId = pid;
                    srv.CommandLine = cmdLine;
                    srv.Environment = env;
                    servers.Add(srv);
                }
                catch (ArgumentException)
                {
                    // Process exited
                }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
            return servers;
        }

        private static void ReadProcessCommandAndEnv(int pid, bool includeEnvironment, out string cmdLine, out Dictionary<string, string> env)
        {
            cmdLine = null;
            env = includeEnvironment ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
            IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_ACCESS_DENIED)
                {
                    throw new InvalidOperationException("无法读取服务进程，请使用启动该服务的同一 Windows 用户运行管理器。");
                }
                return;
            }
            try
            {
                bool isWow64 = false;
                if (Environment.Is64BitOperatingSystem)
                {
                    IsWow64Process(h, out isWow64);
                }
                if (Environment.Is64BitProcess && !isWow64)
                {
                    PROCESS_BASIC_INFORMATION pbi = new PROCESS_BASIC_INFORMATION();
                    int retLen;
                    if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf(typeof(PROCESS_BASIC_INFORMATION)), out retLen) == 0 && pbi.PebBaseAddress != IntPtr.Zero)
                    {
                        IntPtr procParams = ReadIntPtr64(h, new IntPtr(pbi.PebBaseAddress.ToInt64() + 0x20));
                        if (procParams != IntPtr.Zero)
                        {
                            cmdLine = ReadUnicodeString64(h, new IntPtr(procParams.ToInt64() + 0x70));
                            if (includeEnvironment)
                            {
                                IntPtr envPtr = ReadIntPtr64(h, new IntPtr(procParams.ToInt64() + 0x80));
                                long envSize = ReadInt64(h, new IntPtr(procParams.ToInt64() + 0x3F0));
                                if (envPtr != IntPtr.Zero && envSize > 0 && envSize <= 1024 * 1024)
                                {
                                    env = ReadEnvironmentBlock(h, envPtr, (int)envSize);
                                }
                            }
                        }
                    }
                }
                else if (isWow64 || !Environment.Is64BitProcess)
                {
                    IntPtr peb32 = IntPtr.Zero;
                    int retLen;
                    bool gotPeb = false;
                    if (isWow64)
                    {
                        gotPeb = NtQueryInformationProcess(h, 26, out peb32, IntPtr.Size, out retLen) == 0 && peb32 != IntPtr.Zero;
                    }
                    else
                    {
                        PROCESS_BASIC_INFORMATION pbi32 = new PROCESS_BASIC_INFORMATION();
                        gotPeb = NtQueryInformationProcess(h, 0, ref pbi32, Marshal.SizeOf(typeof(PROCESS_BASIC_INFORMATION)), out retLen) == 0 && pbi32.PebBaseAddress != IntPtr.Zero;
                        peb32 = pbi32.PebBaseAddress;
                    }
                    if (gotPeb)
                    {
                        uint procParams = ReadUInt32(h, new IntPtr(peb32.ToInt64() + 0x10));
                        if (procParams != 0)
                        {
                            cmdLine = ReadUnicodeString32(h, new IntPtr((long)procParams + 0x40));
                            if (includeEnvironment)
                            {
                                uint envPtr = ReadUInt32(h, new IntPtr((long)procParams + 0x48));
                                if (envPtr != 0)
                                {
                                    env = ReadEnvironmentBlock(h, new IntPtr((long)envPtr), 128 * 1024);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                CloseHandle(h);
            }

            if (string.IsNullOrEmpty(cmdLine))
            {
                cmdLine = TryGetCommandLineWmi(pid);
            }
        }

        private static string TryGetCommandLineWmi(int pid)
        {
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId = " + pid.ToString(CultureInfo.InvariantCulture)))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            object val = obj["CommandLine"];
                            if (val != null) return val.ToString();
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static IntPtr ReadIntPtr64(IntPtr hProcess, IntPtr address)
        {
            byte[] buf = new byte[8];
            int read;
            if (!ReadProcessMemory(hProcess, address, buf, 8, out read) || read != 8) return IntPtr.Zero;
            return new IntPtr(BitConverter.ToInt64(buf, 0));
        }

        private static long ReadInt64(IntPtr hProcess, IntPtr address)
        {
            byte[] buf = new byte[8];
            int read;
            if (!ReadProcessMemory(hProcess, address, buf, 8, out read) || read != 8) return 0;
            return BitConverter.ToInt64(buf, 0);
        }

        private static uint ReadUInt32(IntPtr hProcess, IntPtr address)
        {
            byte[] buf = new byte[4];
            int read;
            if (!ReadProcessMemory(hProcess, address, buf, 4, out read) || read != 4) return 0;
            return BitConverter.ToUInt32(buf, 0);
        }

        private static string ReadUnicodeString64(IntPtr hProcess, IntPtr address)
        {
            byte[] hdr = new byte[16];
            int read;
            if (!ReadProcessMemory(hProcess, address, hdr, 16, out read) || read != 16) return null;
            ushort length = BitConverter.ToUInt16(hdr, 0);
            IntPtr buffer = new IntPtr(BitConverter.ToInt64(hdr, 8));
            if (length == 0 || buffer == IntPtr.Zero) return "";
            byte[] data = new byte[length];
            if (!ReadProcessMemory(hProcess, buffer, data, length, out read) || read <= 0) return null;
            return Encoding.Unicode.GetString(data, 0, read);
        }

        private static string ReadUnicodeString32(IntPtr hProcess, IntPtr address)
        {
            byte[] hdr = new byte[8];
            int read;
            if (!ReadProcessMemory(hProcess, address, hdr, 8, out read) || read != 8) return null;
            ushort length = BitConverter.ToUInt16(hdr, 0);
            uint buffer = BitConverter.ToUInt32(hdr, 4);
            if (length == 0 || buffer == 0) return "";
            byte[] data = new byte[length];
            if (!ReadProcessMemory(hProcess, new IntPtr((long)buffer), data, length, out read) || read <= 0) return null;
            return Encoding.Unicode.GetString(data, 0, read);
        }

        private static Dictionary<string, string> ReadEnvironmentBlock(IntPtr hProcess, IntPtr envPtr, int maxBytes)
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            byte[] data = new byte[maxBytes];
            int totalRead = 0;
            const int chunk = 4096;
            while (totalRead < maxBytes)
            {
                int toRead = Math.Min(chunk, maxBytes - totalRead);
                byte[] buf = new byte[toRead];
                int read;
                if (!ReadProcessMemory(hProcess, new IntPtr(envPtr.ToInt64() + totalRead), buf, toRead, out read) || read <= 0)
                {
                    break;
                }
                Buffer.BlockCopy(buf, 0, data, totalRead, read);
                totalRead += read;
                string partial = Encoding.Unicode.GetString(data, 0, totalRead - (totalRead % 2));
                if (partial.IndexOf("\0\0", StringComparison.Ordinal) >= 0) break;
                if (read < toRead) break;
            }
            if (totalRead < 4) return dict;
            string all = Encoding.Unicode.GetString(data, 0, totalRead - (totalRead % 2));
            int doubleNull = all.IndexOf("\0\0", StringComparison.Ordinal);
            if (doubleNull >= 0) all = all.Substring(0, doubleNull);
            string[] entries = all.Split('\0');
            for (int i = 0; i < entries.Length; i++)
            {
                string entry = entries[i];
                if (string.IsNullOrEmpty(entry)) continue;
                int eq = entry.IndexOf('=', 1);
                if (eq > 0)
                {
                    dict[entry.Substring(0, eq)] = entry.Substring(eq + 1);
                }
            }
            return dict;
        }

        private static HashSet<int> GetProtectedPids()
        {
            HashSet<int> protectedPids = new HashSet<int>();
            int current = Process.GetCurrentProcess().Id;
            protectedPids.Add(current);
            try
            {
                Dictionary<int, int> parents = new Dictionary<int, int>();
                IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap != new IntPtr(-1) && snap != IntPtr.Zero)
                {
                    try
                    {
                        PROCESSENTRY32W entry = new PROCESSENTRY32W();
                        entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                        if (Process32FirstW(snap, ref entry))
                        {
                            do
                            {
                                parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                            } while (Process32NextW(snap, ref entry));
                        }
                    }
                    finally
                    {
                        CloseHandle(snap);
                    }
                }
                int cursor = current;
                for (int i = 0; i < 32; i++)
                {
                    int parent;
                    if (!parents.TryGetValue(cursor, out parent) || parent <= 0 || !protectedPids.Add(parent)) break;
                    cursor = parent;
                }
            }
            catch { }
            return protectedPids;
        }

        public static List<int> StopDirectoryProcesses(string root, int timeoutSeconds, IEnumerable<string> relativeFiles)
        {
            string rawRoot = Path.GetFullPath(root);
            string resolvedRoot = FileSafety.GetFinalPath(rawRoot);
            HashSet<string> targets = null;
            if (relativeFiles != null)
            {
                targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rel in relativeFiles)
                {
                    string combined = Path.Combine(resolvedRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                    targets.Add(FileSafety.GetFinalPath(combined));
                }
            }
            HashSet<int> protectedPids = GetProtectedPids();
            List<int> stopped = new List<int>();
            HashSet<int> stoppedSet = new HashSet<int>();

            for (int attempt = 0; attempt < 3; attempt++)
            {
                List<Process> matched = new List<Process>();
                Process[] all = Process.GetProcesses();
                for (int i = 0; i < all.Length; i++)
                {
                    Process proc = all[i];
                    try
                    {
                        int pid = proc.Id;
                        if (protectedPids.Contains(pid) || stoppedSet.Contains(pid))
                        {
                            proc.Dispose();
                            continue;
                        }
                        string path = TryGetProcessImagePath(pid);
                        if (string.IsNullOrEmpty(path))
                        {
                            proc.Dispose();
                            continue;
                        }
                        string candidate = Path.GetFullPath(path);
                        string resolvedCandidate = FileSafety.GetFinalPath(path);
                        if (targets != null && !targets.Contains(resolvedCandidate))
                        {
                            proc.Dispose();
                            continue;
                        }
                        if (FileSafety.IsWithinRoot(rawRoot, candidate) || FileSafety.IsWithinRoot(resolvedRoot, resolvedCandidate))
                        {
                            matched.Add(proc);
                        }
                        else
                        {
                            proc.Dispose();
                        }
                    }
                    catch
                    {
                        try { proc.Dispose(); } catch { }
                    }
                }
                if (matched.Count == 0) break;

                for (int i = 0; i < matched.Count; i++)
                {
                    Process proc = matched[i];
                    try
                    {
                        proc.Kill();
                    }
                    catch (Win32Exception ex)
                    {
                        int failedPid = proc.Id;
                        DisposeProcessList(matched);
                        throw new InvalidOperationException("无法结束占用安装目录的进程 PID " + failedPid + "，请以相同权限运行管理器。", ex);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }

                List<int> alive = new List<int>();
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < matched.Count; i++)
                {
                    Process proc = matched[i];
                    int rem = Math.Max(0, (timeoutSeconds * 1000) - (int)sw.ElapsedMilliseconds);
                    try
                    {
                        if (!proc.WaitForExit(rem)) alive.Add(proc.Id);
                    }
                    catch { }
                }
                if (alive.Count > 0)
                {
                    DisposeProcessList(matched);
                    throw new InvalidOperationException("以下进程仍在占用安装目录：" + string.Join(", ", alive));
                }
                for (int i = 0; i < matched.Count; i++)
                {
                    stopped.Add(matched[i].Id);
                    stoppedSet.Add(matched[i].Id);
                }
                DisposeProcessList(matched);
            }
            return stopped;
        }

        private static void DisposeProcessList(List<Process> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                try { list[i].Dispose(); } catch { }
            }
        }

        // Listening TCP sockets via iphlpapi.dll
        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint state;
            public uint localAddr;
            public uint localPort;
            public uint remoteAddr;
            public uint remotePort;
            public int owningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCP6ROW_OWNER_PID
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] localAddr;
            public uint localScopeId;
            public uint localPort;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] remoteAddr;
            public uint remoteScopeId;
            public uint remotePort;
            public uint state;
            public int owningPid;
        }

        public static List<TcpListenerInfo> ListeningSockets()
        {
            List<TcpListenerInfo> result = new List<TcpListenerInfo>();
            CollectTcpListeners(2, result);  // AF_INET
            CollectTcpListeners(23, result); // AF_INET6
            return result;
        }

        private static void CollectTcpListeners(int af, List<TcpListenerInfo> result)
        {
            for (int retry = 0; retry < 3; retry++)
            {
                int size = 0;
                uint err = GetExtendedTcpTable(IntPtr.Zero, ref size, true, af, 5 /* TCP_TABLE_OWNER_PID_LISTENER */, 0);
                if (err != 122 && err != 0) return; // ERROR_INSUFFICIENT_BUFFER = 122
                if (size <= 0) return;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    uint rc = GetExtendedTcpTable(buf, ref size, true, af, 5, 0);
                    if (rc == 122) continue;
                    if (rc != 0) return;
                    int count = Marshal.ReadInt32(buf);
                    IntPtr rowPtr = new IntPtr(buf.ToInt64() + 4);
                    int rowSize = (af == 2) ? Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID)) : Marshal.SizeOf(typeof(MIB_TCP6ROW_OWNER_PID));
                    for (int i = 0; i < count; i++)
                    {
                        if (af == 2)
                        {
                            MIB_TCPROW_OWNER_PID row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCPROW_OWNER_PID));
                            if (row.state == 2)
                            {
                                TcpListenerInfo info = new TcpListenerInfo();
                                info.Pid = row.owningPid;
                                info.Address = new IPAddress(row.localAddr);
                                info.Port = ((int)(row.localPort & 0xFF) << 8) | ((int)(row.localPort >> 8) & 0xFF);
                                result.Add(info);
                            }
                        }
                        else
                        {
                            MIB_TCP6ROW_OWNER_PID row = (MIB_TCP6ROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCP6ROW_OWNER_PID));
                            if (row.state == 2)
                            {
                                TcpListenerInfo info = new TcpListenerInfo();
                                info.Pid = row.owningPid;
                                info.Address = new IPAddress(row.localAddr);
                                info.Port = ((int)(row.localPort & 0xFF) << 8) | ((int)(row.localPort >> 8) & 0xFF);
                                result.Add(info);
                            }
                        }
                        rowPtr = new IntPtr(rowPtr.ToInt64() + rowSize);
                    }
                    return;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        public static string PortOwners(int port)
        {
            List<string> owners = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<TcpListenerInfo> listeners = ListeningSockets();
            for (int i = 0; i < listeners.Count; i++)
            {
                TcpListenerInfo conn = listeners[i];
                if (conn.Port != port) continue;
                string name = "未知程序";
                if (conn.Pid > 0)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(conn.Pid))
                        {
                            name = p.ProcessName + ".exe";
                        }
                    }
                    catch { }
                }
                string label = string.Format(CultureInfo.InvariantCulture, "{0}（PID {1}，{2}:{3}）", name, conn.Pid, conn.Address, port);
                if (seen.Add(label)) owners.Add(label);
            }
            owners.Sort(StringComparer.Ordinal);
            return string.Join("；", owners);
        }

        public static void EnsurePortAvailable(string host, int port, string configName)
        {
            string targetHost = string.IsNullOrEmpty(host) ? "::" : host;
            IPAddress[] addresses;
            try
            {
                IPAddress direct;
                if (IPAddress.TryParse(targetHost, out direct))
                {
                    addresses = new IPAddress[] { direct };
                }
                else
                {
                    addresses = Dns.GetHostAddresses(targetHost);
                }
            }
            catch
            {
                addresses = new IPAddress[] { IPAddress.IPv6Any };
            }
            List<Socket> probes = new List<Socket>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                for (int i = 0; i < addresses.Length; i++)
                {
                    IPAddress addr = addresses[i];
                    string key = addr.AddressFamily + ":" + addr;
                    if (!seen.Add(key)) continue;
                    Socket probe = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    probes.Add(probe);
                    probe.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
                    if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        try { probe.DualMode = true; } catch { }
                    }
                    try
                    {
                        probe.Bind(new IPEndPoint(addr, port));
                    }
                    catch (SocketException ex)
                    {
                        string owners = "";
                        try { owners = PortOwners(port); } catch { }
                        if (!string.IsNullOrEmpty(owners))
                        {
                            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "无法启动：端口 {0} 已被占用：{1}。请先释放端口或修改 {2}。", port, owners, configName));
                        }
                        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "无法绑定 {0}:{1}，端口可能被占用、被系统保留或地址不可用（错误 {2}）。", string.IsNullOrEmpty(host) ? "*" : host, port, ex.ErrorCode));
                    }
                }
            }
            finally
            {
                for (int i = 0; i < probes.Count; i++)
                {
                    try { probes[i].Close(); } catch { }
                }
            }
        }

        public static bool ProcessListens(int pid, string host, int port, List<TcpListenerInfo> listeners)
        {
            HashSet<IPAddress> allowed = new HashSet<IPAddress>();
            if (string.IsNullOrEmpty(host))
            {
                allowed.Add(IPAddress.Any);
                allowed.Add(IPAddress.IPv6Any);
            }
            else
            {
                IPAddress ip;
                if (IPAddress.TryParse(host, out ip))
                {
                    allowed.Add(ip);
                }
                else
                {
                    try
                    {
                        IPAddress[] resolved = Dns.GetHostAddresses(host);
                        for (int i = 0; i < resolved.Length; i++) allowed.Add(resolved[i]);
                    }
                    catch { }
                }
            }
            for (int i = 0; i < listeners.Count; i++)
            {
                TcpListenerInfo conn = listeners[i];
                if (conn.Pid == pid && conn.Port == port && allowed.Contains(conn.Address))
                {
                    return true;
                }
            }
            return false;
        }

        public sealed class PausedServicesScope : IDisposable
        {
            private readonly List<string> _stopped = new List<string>();
            private readonly Action<double?, string> _report;

            public PausedServicesScope(string root, IEnumerable<string> relativeFiles, Action<double?, string> report)
            {
                _report = report;
                List<string> matches = MatchingServices(root, relativeFiles);
                try
                {
                    for (int i = 0; i < matches.Count; i++)
                    {
                        string name = matches[i];
                        ChangeService(name, "stop", 30);
                        _stopped.Add(name);
                        if (_report != null) _report(81, "已停止占用安装目录的服务：" + name);
                    }
                }
                catch
                {
                    for (int i = _stopped.Count - 1; i >= 0; i--)
                    {
                        try { ChangeService(_stopped[i], "start", 15); } catch { }
                    }
                    _stopped.Clear();
                    throw;
                }
            }

            public void Dispose()
            {
                bool unwinding = Marshal.GetExceptionPointers() != IntPtr.Zero || Marshal.GetExceptionCode() != 0;
                List<string> failures = new List<string>();
                for (int i = _stopped.Count - 1; i >= 0; i--)
                {
                    string name = _stopped[i];
                    try
                    {
                        ChangeService(name, "start", 30);
                        if (_report != null) _report(100, "已恢复服务：" + name);
                    }
                    catch (Exception ex)
                    {
                        failures.Add(ex.Message);
                    }
                }
                if (failures.Count > 0 && !unwinding)
                {
                    throw new InvalidOperationException(string.Join("；", failures));
                }
            }

            private static string ExtractServiceExecutable(string pathName)
            {
                if (string.IsNullOrWhiteSpace(pathName)) return "";
                string trimmed = pathName.Trim();
                if (trimmed.StartsWith("\"", StringComparison.Ordinal))
                {
                    int end = trimmed.IndexOf('"', 1);
                    if (end > 1) return trimmed.Substring(1, end - 1);
                }
                int space = trimmed.IndexOf(' ');
                return space > 0 ? trimmed.Substring(0, space) : trimmed;
            }

            private static List<string> MatchingServices(string root, IEnumerable<string> relativeFiles)
            {
                List<string> matches = new List<string>();
                string resolvedRoot = FileSafety.GetFinalPath(root);
                HashSet<string> targets = null;
                if (relativeFiles != null)
                {
                    targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string rel in relativeFiles)
                    {
                        targets.Add(FileSafety.GetFinalPath(Path.Combine(resolvedRoot, rel.Replace('/', Path.DirectorySeparatorChar))));
                    }
                }
                try
                {
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT Name, PathName, State FROM Win32_Service WHERE State = 'Running'"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            using (obj)
                            {
                                try
                                {
                                    string name = Convert.ToString(obj["Name"]);
                                    string binPath = ExtractServiceExecutable(Convert.ToString(obj["PathName"]));
                                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(binPath)) continue;
                                    string resolved = FileSafety.GetFinalPath(binPath);
                                    bool hit = (targets == null) ? FileSafety.IsWithinRoot(resolvedRoot, resolved) : targets.Contains(resolved);
                                    if (hit) matches.Add(name);
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
                return matches;
            }

            private static string GetServiceState(string name)
            {
                using (ManagementObject obj = new ManagementObject("Win32_Service.Name='" + name.Replace("'", "''") + "'"))
                {
                    obj.Get();
                    return Convert.ToString(obj["State"]) ?? "";
                }
            }

            private static void ChangeService(string name, string action, int timeoutSeconds)
            {
                string scExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
                if (!File.Exists(scExe)) scExe = "sc.exe";
                string outStr;
                string errStr;
                bool timedOut;
                int exitCode = ProcessRunner.Run(scExe, action + " \"" + name + "\"", null, 15000, Encoding.Default, out outStr, out errStr, out timedOut);
                string expected = action == "stop" ? "Stopped" : "Running";
                if (string.Equals(GetServiceState(name), expected, StringComparison.OrdinalIgnoreCase)) return;
                if (exitCode != 0)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "无法{0}占用安装目录的服务 {1}，请以管理员身份运行管理器。", action == "stop" ? "停止" : "启动", name));
                }
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < timeoutSeconds)
                {
                    if (string.Equals(GetServiceState(name), expected, StringComparison.OrdinalIgnoreCase)) return;
                    Thread.Sleep(200);
                }
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "等待服务 {0} {1}超时。", name, action == "stop" ? "停止" : "启动"));
            }
        }
    }
}
