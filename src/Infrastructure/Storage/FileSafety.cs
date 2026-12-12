using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CpaManager
{
    public static class FileSafety
    {
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static bool IsReservedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int dot = name.IndexOf('.');
            string stem = dot >= 0 ? name.Substring(0, dot) : name;
            return ReservedNames.Contains(stem);
        }

        public static string SafeRelative(string value)
        {
            if (value == null) throw new ArgumentException("无效的相对路径：");
            string normalized = value.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal) ||
                (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':'))
            {
                throw new ArgumentException("无效的相对路径：" + value);
            }
            string[] parts = normalized.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (string.IsNullOrEmpty(p) || p == "." || p == ".." || p.EndsWith(".", StringComparison.Ordinal) || p.EndsWith(" ", StringComparison.Ordinal) || IsReservedName(p))
                {
                    throw new ArgumentException("无效的相对路径：" + value);
                }
                for (int j = 0; j < p.Length; j++)
                {
                    char c = p[j];
                    if (c < 32 || c == ':' || c == '*' || c == '?' || c == '<' || c == '>' || c == '|' || c == '"')
                    {
                        throw new ArgumentException("无效的相对路径：" + value);
                    }
                }
            }
            return string.Join("/", parts);
        }

        public static string RelativeToFullPath(string root, string safeRelative)
        {
            string[] parts = safeRelative.Split('/');
            string current = root;
            for (int i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
            }
            return current;
        }

        public static bool IsReparsePoint(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                FileAttributes attrs = File.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return false;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static string GetFinalPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full))
            {
                Stack<string> tail = new Stack<string>();
                string cur = full;
                while (!string.IsNullOrEmpty(cur))
                {
                    string parent = Path.GetDirectoryName(cur);
                    string name = Path.GetFileName(cur);
                    if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name)) break;
                    tail.Push(name);
                    cur = parent;
                    if (Directory.Exists(cur))
                    {
                        string resolvedBase = GetFinalPath(cur);
                        while (tail.Count > 0)
                        {
                            resolvedBase = Path.Combine(resolvedBase, tail.Pop());
                        }
                        return resolvedBase;
                    }
                }
                return full;
            }
            IntPtr handle = CreateFileW(full, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
            {
                return full;
            }
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                if (len == 0) return full;
                if (len >= sb.Capacity)
                {
                    sb = new StringBuilder((int)len + 4);
                    len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                    if (len == 0) return full;
                }
                string resolved = sb.ToString();
                if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    resolved = @"\\" + resolved.Substring(8);
                }
                else if (resolved.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
                {
                    resolved = resolved.Substring(4);
                }
                return resolved;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public static bool IsWithinRoot(string root, string target)
        {
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string t = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(r, t, StringComparison.OrdinalIgnoreCase)) return true;
            return t.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static bool HasReparsePointBetween(string root, string target)
        {
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cursor = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (!string.IsNullOrEmpty(cursor) && !string.Equals(cursor, r, StringComparison.OrdinalIgnoreCase))
            {
                if (IsReparsePoint(cursor)) return true;
                string parent = Path.GetDirectoryName(cursor);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase)) break;
                cursor = parent;
            }
            return false;
        }

        public static void AtomicReplace(string tempPath, string targetPath, int retries)
        {
            for (int attempt = 0; attempt < retries; attempt++)
            {
                try
                {
                    if (File.Exists(targetPath))
                    {
                        try
                        {
                            FileAttributes attrs = File.GetAttributes(targetPath);
                            if ((attrs & FileAttributes.ReadOnly) != 0)
                            {
                                File.SetAttributes(targetPath, attrs & ~FileAttributes.ReadOnly);
                            }
                        }
                        catch { }
                        File.Replace(tempPath, targetPath, null, true);
                    }
                    else
                    {
                        File.Move(tempPath, targetPath);
                    }
                    return;
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt == retries - 1) throw;
                    Thread.Sleep(50);
                }
                catch (IOException)
                {
                    if (attempt == retries - 1) throw;
                    Thread.Sleep(50);
                }
            }
        }

        public static void AtomicWriteText(string targetPath, string content)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir ?? ".", ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(temp, content, new UTF8Encoding(false));
                AtomicReplace(temp, targetPath, 4);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public static void AtomicWriteBytes(string targetPath, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir ?? ".", ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(temp, bytes);
                AtomicReplace(temp, targetPath, 4);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                return BytesToHex(hash);
            }
        }

        public static string Sha256File(string path, Action checkCancel)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] buffer = new byte[256 * 1024];
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (checkCancel != null) checkCancel();
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BytesToHex(sha.Hash);
            }
        }

        public static string BytesToHex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
