using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CpaManager
{
    public static class AppPaths
    {
        private static string _rootOverride;

        public static string Root
        {
            get
            {
                if (!string.IsNullOrEmpty(_rootOverride))
                {
                    return _rootOverride;
                }
                string exe = ExecutablePath;
                return Path.GetDirectoryName(exe);
            }
            set
            {
                _rootOverride = string.IsNullOrEmpty(value) ? null : Path.GetFullPath(value);
            }
        }

        public static string ExecutablePath
        {
            get
            {
                try
                {
                    Assembly asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                    if (asm != null && !string.IsNullOrEmpty(asm.Location))
                    {
                        return Path.GetFullPath(asm.Location);
                    }
                }
                catch
                {
                }
                return Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName);
            }
        }

        public static ImageSource LoadEmbeddedIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string[] names = asm.GetManifestResourceNames();
                string target = null;
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i].EndsWith("app-icon.ico", StringComparison.OrdinalIgnoreCase))
                    {
                        target = names[i];
                        break;
                    }
                }
                if (target != null)
                {
                    using (Stream s = asm.GetManifestResourceStream(target))
                    {
                        if (s != null)
                        {
                            BitmapDecoder decoder = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            if (decoder.Frames.Count > 0)
                            {
                                BitmapFrame best = decoder.Frames[0];
                                for (int i = 1; i < decoder.Frames.Count; i++)
                                {
                                    if (decoder.Frames[i].PixelWidth > best.PixelWidth)
                                    {
                                        best = decoder.Frames[i];
                                    }
                                }
                                best.Freeze();
                                return best;
                            }
                        }
                    }
                }
                string diskIcon = Path.Combine(Root, "assets", "app-icon.ico");
                if (File.Exists(diskIcon))
                {
                    using (FileStream fs = File.OpenRead(diskIcon))
                    {
                        BitmapDecoder decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        if (decoder.Frames.Count > 0)
                        {
                            BitmapFrame frame = decoder.Frames[0];
                            frame.Freeze();
                            return frame;
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }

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

    public static class RepositoryUtil
    {
        private static readonly Regex SegmentRegex = new Regex("^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);

        public static string Normalize(string value)
        {
            if (value == null) throw new ArgumentException("GitHub 地址必须是文本。");
            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) ||
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("请填写 https://github.com/作者/仓库 或其 Releases 地址。");
            }
            string[] parts = uri.AbsolutePath.Trim('/').Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !SegmentRegex.IsMatch(parts[0]) || !SegmentRegex.IsMatch(parts[1]))
            {
                throw new ArgumentException("请填写 https://github.com/作者/仓库 或其 Releases 地址。");
            }
            string owner = parts[0];
            string repo = parts[1];
            if (repo.EndsWith(".git", StringComparison.Ordinal))
            {
                repo = repo.Substring(0, repo.Length - 4);
            }
            if (owner == "." || owner == ".." || string.IsNullOrEmpty(repo) || repo == "." || repo == "..")
            {
                throw new ArgumentException("GitHub 仓库地址无效。");
            }
            return "https://github.com/" + owner + "/" + repo;
        }

        public static string TryExtractGitHubRepo(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) ||
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string[] parts = uri.AbsolutePath.Trim('/').Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            try
            {
                return Normalize("https://github.com/" + parts[0] + "/" + parts[1]);
            }
            catch
            {
                return null;
            }
        }
    }

    public sealed class VersionKey : IComparable<VersionKey>
    {
        public int[] Numbers;
        public bool IsRelease;
        public List<KeyValuePair<int, string>> PreIdentifiers;
        public int[] PreIntValues;

        public int CompareTo(VersionKey other)
        {
            if (other == null) return 1;
            int maxLen = Math.Max(Numbers.Length, other.Numbers.Length);
            for (int i = 0; i < maxLen; i++)
            {
                int a = i < Numbers.Length ? Numbers[i] : 0;
                int b = i < other.Numbers.Length ? other.Numbers[i] : 0;
                if (a != b) return a.CompareTo(b);
            }
            if (IsRelease != other.IsRelease)
            {
                return IsRelease ? 1 : -1;
            }
            int minPre = Math.Min(PreIdentifiers.Count, other.PreIdentifiers.Count);
            for (int i = 0; i < minPre; i++)
            {
                int ta = PreIdentifiers[i].Key;
                int tb = other.PreIdentifiers[i].Key;
                if (ta != tb) return ta.CompareTo(tb);
                if (ta == 0)
                {
                    int cmp = PreIntValues[i].CompareTo(other.PreIntValues[i]);
                    if (cmp != 0) return cmp;
                }
                else
                {
                    int cmp = string.CompareOrdinal(PreIdentifiers[i].Value, other.PreIdentifiers[i].Value);
                    if (cmp != 0) return cmp;
                }
            }
            return PreIdentifiers.Count.CompareTo(other.PreIdentifiers.Count);
        }
    }

    public static class VersionUtil
    {
        private static readonly Regex SemVerRegex = new Regex(
            @"^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$",
            RegexOptions.Compiled);

        private static readonly Regex LooseVerRegex = new Regex(
            @"(?:^v?|[-_ ]v?)(\d+(?:\.\d+)+)(?:-([0-9a-z.-]+))?(?:\+[0-9a-z.-]+)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DatedBetaRegex = new Regex(
            @"^beta\.\d{8}(?:\.\d+)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static VersionKey ParseSemVer(string version)
        {
            if (string.IsNullOrEmpty(version)) return null;
            Match m = SemVerRegex.Match(version.Trim());
            if (!m.Success) return null;
            int n1, n2, n3;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n1) ||
                !int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n2) ||
                !int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n3))
            {
                return null;
            }
            string pre = m.Groups[4].Success ? m.Groups[4].Value : "";
            return BuildKey(new int[] { n1, n2, n3 }, pre, false);
        }

        public static VersionKey ParseLooseVer(string version)
        {
            if (string.IsNullOrEmpty(version)) return null;
            Match m = LooseVerRegex.Match(version.Trim());
            if (!m.Success) return null;
            string[] parts = m.Groups[1].Value.Split('.');
            List<int> nums = new List<int>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                int val;
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) return null;
                nums.Add(val);
            }
            while (nums.Count > 1 && nums[nums.Count - 1] == 0)
            {
                nums.RemoveAt(nums.Count - 1);
            }
            string pre = m.Groups[2].Success ? m.Groups[2].Value : "";
            if (!string.IsNullOrEmpty(pre) && DatedBetaRegex.IsMatch(pre))
            {
                pre = "";
            }
            return BuildKey(nums.ToArray(), pre, true);
        }

        private static VersionKey BuildKey(int[] numbers, string prerelease, bool caseFoldPre)
        {
            VersionKey key = new VersionKey();
            key.Numbers = numbers;
            key.IsRelease = string.IsNullOrEmpty(prerelease);
            key.PreIdentifiers = new List<KeyValuePair<int, string>>();
            if (string.IsNullOrEmpty(prerelease))
            {
                key.PreIntValues = new int[0];
                return key;
            }
            string[] parts = prerelease.Split('.');
            key.PreIntValues = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                bool allDigits = part.Length > 0;
                for (int j = 0; j < part.Length; j++)
                {
                    if (part[j] < '0' || part[j] > '9')
                    {
                        allDigits = false;
                        break;
                    }
                }
                int iv;
                if (allDigits && int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv))
                {
                    key.PreIdentifiers.Add(new KeyValuePair<int, string>(0, part));
                    key.PreIntValues[i] = iv;
                }
                else
                {
                    key.PreIdentifiers.Add(new KeyValuePair<int, string>(1, caseFoldPre ? part.ToLowerInvariant() : part));
                }
            }
            return key;
        }

        public static bool HasUpdate(string local, string latest)
        {
            VersionKey lk = ParseSemVer(local);
            VersionKey rk = ParseSemVer(latest);
            return lk != null && rk != null && rk.CompareTo(lk) > 0;
        }

        public static bool AlreadyCurrent(string local, string latest)
        {
            VersionKey lk = ParseSemVer(local);
            VersionKey rk = ParseSemVer(latest);
            return lk != null && rk != null && lk.CompareTo(rk) >= 0;
        }

        public static bool InstalledUpdateAvailable(string local, string latest)
        {
            VersionKey lkSem = ParseSemVer(local);
            VersionKey rkSem = ParseSemVer(latest);
            if (lkSem != null && rkSem != null && !lkSem.IsRelease && !rkSem.IsRelease)
            {
                return rkSem.CompareTo(lkSem) > 0;
            }
            VersionKey lk = ParseLooseVer(local);
            VersionKey rk = ParseLooseVer(latest);
            return lk != null && rk != null && rk.CompareTo(lk) > 0;
        }

        public static bool InstalledVersionGe(string local, string latest)
        {
            VersionKey lkSem = ParseSemVer(local);
            VersionKey rkSem = ParseSemVer(latest);
            if (lkSem != null && rkSem != null && !lkSem.IsRelease && !rkSem.IsRelease)
            {
                return lkSem.CompareTo(rkSem) >= 0;
            }
            VersionKey lk = ParseLooseVer(local);
            VersionKey rk = ParseLooseVer(latest);
            if (lk != null && rk != null)
            {
                return lk.CompareTo(rk) >= 0;
            }
            if (local != null && latest != null)
            {
                string cl = local.Trim().TrimStart('v', 'V');
                string cr = latest.Trim().TrimStart('v', 'V');
                if (!string.IsNullOrEmpty(cl) && cl == cr) return true;
            }
            return false;
        }

        private static readonly Regex SizeRegex = new Regex(@"^(\d+(?:\.\d+)?)\s*(B|K[i]?B|M[i]?B|G[i]?B|T[i]?B)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex LeadingVRegex = new Regex(@"^[vV](?=\d)", RegexOptions.Compiled);
        private static readonly Regex DigitSplitRegex = new Regex(@"(\d+)", RegexOptions.Compiled);

        public static int CompareTableCell(string a, string b, string column)
        {
            string ta = (a ?? "").Trim();
            if (ta.StartsWith("↑ ", StringComparison.Ordinal)) ta = ta.Substring(2).Trim();
            string tb = (b ?? "").Trim();
            if (tb.StartsWith("↑ ", StringComparison.Ordinal)) tb = tb.Substring(2).Trim();

            if (column == "size")
            {
                double sa, sb;
                bool ha = TryParseSizeBytes(ta, out sa);
                bool hb = TryParseSizeBytes(tb, out sb);
                if (ha != hb) return ha ? -1 : 1;
                if (!ha) return 0;
                return sa.CompareTo(sb);
            }

            bool emptyA = string.IsNullOrEmpty(ta) || ta == "—" || ta == "尚无记录";
            bool emptyB = string.IsNullOrEmpty(tb) || tb == "—" || tb == "尚无记录";
            if (emptyA != emptyB) return emptyA ? 1 : -1;
            if (emptyA) return 0;

            if (column == "local" || column == "latest" || column == "version" || column == "downloaded")
            {
                ta = LeadingVRegex.Replace(ta, "");
                tb = LeadingVRegex.Replace(tb, "");
            }

            return NaturalCompare(ta, tb);
        }

        public static bool TryParseSizeBytes(string text, out double bytes)
        {
            bytes = 0;
            Match m = SizeRegex.Match(text);
            if (!m.Success) return false;
            double val;
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return false;
            string unit = m.Groups[2].Value.ToLowerInvariant();
            double mult = 1;
            if (unit.StartsWith("k", StringComparison.Ordinal)) mult = 1024.0;
            else if (unit.StartsWith("m", StringComparison.Ordinal)) mult = 1024.0 * 1024.0;
            else if (unit.StartsWith("g", StringComparison.Ordinal)) mult = 1024.0 * 1024.0 * 1024.0;
            else if (unit.StartsWith("t", StringComparison.Ordinal)) mult = 1024.0 * 1024.0 * 1024.0 * 1024.0;
            bytes = val * mult;
            return true;
        }

        public static int NaturalCompare(string a, string b)
        {
            string[] pa = DigitSplitRegex.Split(a);
            string[] pb = DigitSplitRegex.Split(b);
            int ia = 0, ib = 0;
            while (ia < pa.Length && ib < pb.Length)
            {
                while (ia < pa.Length && string.IsNullOrEmpty(pa[ia])) ia++;
                while (ib < pb.Length && string.IsNullOrEmpty(pb[ib])) ib++;
                if (ia >= pa.Length || ib >= pb.Length) break;
                string sa = pa[ia++];
                string sb = pb[ib++];
                long na, nb;
                bool da = long.TryParse(sa, NumberStyles.Integer, CultureInfo.InvariantCulture, out na);
                bool db = long.TryParse(sb, NumberStyles.Integer, CultureInfo.InvariantCulture, out nb);
                if (da && db)
                {
                    if (na != nb) return na.CompareTo(nb);
                }
                else if (da != db)
                {
                    return da ? -1 : 1;
                }
                else
                {
                    int cmp = string.Compare(sa.ToLowerInvariant(), sb.ToLowerInvariant(), StringComparison.Ordinal);
                    if (cmp != 0) return cmp;
                }
            }
            while (ia < pa.Length && string.IsNullOrEmpty(pa[ia])) ia++;
            while (ib < pb.Length && string.IsNullOrEmpty(pb[ib])) ib++;
            return (ia < pa.Length ? 1 : 0).CompareTo(ib < pb.Length ? 1 : 0);
        }
    }

    public static class WindowStateUtil
    {
        public static bool ValidWindowState(Dictionary<string, object> value)
        {
            if (value == null) return false;
            long? w = JsonUtil.GetLong(value, "width");
            long? h = JsonUtil.GetLong(value, "height");
            long? x = JsonUtil.GetLong(value, "x");
            long? y = JsonUtil.GetLong(value, "y");
            if (!w.HasValue || !h.HasValue || !x.HasValue || !y.HasValue) return false;
            if (w.Value <= 0 || h.Value <= 0) return false;
            object maxObj;
            if (value.TryGetValue("maximized", out maxObj) && !(maxObj is bool)) return false;
            return true;
        }

        public static Dictionary<string, object> RestoreWindowState(Dictionary<string, object> value, int left, int top, int right, int bottom)
        {
            int availableWidth = Math.Max(1, right - left - 32);
            int availableHeight = Math.Max(1, bottom - top - 56);
            bool valid = ValidWindowState(value);
            int width = valid
                ? Math.Min(availableWidth, Math.Max(Math.Min(800, availableWidth), JsonUtil.GetInt(value, "width", 940)))
                : Math.Min(940, availableWidth);
            int height = valid
                ? Math.Min(availableHeight, Math.Max(Math.Min(730, availableHeight), JsonUtil.GetInt(value, "height", 820)))
                : Math.Min(820, availableHeight);
            int x = valid ? JsonUtil.GetInt(value, "x", left) : left + (right - left - width - 16) / 2;
            int y = valid ? JsonUtil.GetInt(value, "y", top) : top + (bottom - top - height - 40) / 2;
            bool maximized = valid && JsonUtil.GetBool(value, "maximized", false);
            Dictionary<string, object> res = new Dictionary<string, object>(StringComparer.Ordinal);
            res["width"] = (long)width;
            res["height"] = (long)height;
            res["x"] = (long)Math.Max(left, Math.Min(x, right - width - 16));
            res["y"] = (long)Math.Max(top, Math.Min(y, bottom - height - 40));
            res["maximized"] = maximized;
            return res;
        }
    }

    public sealed class UpdateLock : IDisposable
    {
        private FileStream _stream;
        private bool _locked;

        public UpdateLock(string root)
        {
            Directory.CreateDirectory(root);
            string lockPath = Path.Combine(root, "update.lock");
            _stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            try
            {
                if (_stream.Length == 0)
                {
                    _stream.WriteByte((byte)'0');
                    _stream.Flush();
                }
                _stream.Lock(0, 1);
                _locked = true;
            }
            catch (IOException)
            {
                _stream.Dispose();
                _stream = null;
                throw new InvalidOperationException("另一个更新任务正在运行。");
            }
            catch (UnauthorizedAccessException)
            {
                _stream.Dispose();
                _stream = null;
                throw new InvalidOperationException("另一个更新任务正在运行。");
            }
        }

        public void Dispose()
        {
            if (_stream != null)
            {
                try
                {
                    if (_locked) _stream.Unlock(0, 1);
                }
                catch { }
                try { _stream.Dispose(); } catch { }
                _stream = null;
                _locked = false;
            }
        }
    }

    public static class DpapiHelper
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DATA_BLOB pDataIn, string szDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private const int CRYPTPROTECT_UI_FORBIDDEN = 1;

        public static byte[] Protect(byte[] data)
        {
            DATA_BLOB inBlob = new DATA_BLOB();
            DATA_BLOB outBlob = new DATA_BLOB();
            inBlob.cbData = data.Length;
            inBlob.pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            try
            {
                if (data.Length > 0) Marshal.Copy(data, 0, inBlob.pbData, data.Length);
                if (!CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取或保存 Windows 加密的登录 Key。");
                }
                byte[] output = new byte[outBlob.cbData];
                if (outBlob.cbData > 0) Marshal.Copy(outBlob.pbData, output, 0, outBlob.cbData);
                return output;
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        public static byte[] Unprotect(byte[] data)
        {
            DATA_BLOB inBlob = new DATA_BLOB();
            DATA_BLOB outBlob = new DATA_BLOB();
            inBlob.cbData = data.Length;
            inBlob.pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            try
            {
                if (data.Length > 0) Marshal.Copy(data, 0, inBlob.pbData, data.Length);
                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "旧版加密配置解密失败。");
                }
                byte[] output = new byte[outBlob.cbData];
                if (outBlob.cbData > 0) Marshal.Copy(outBlob.pbData, output, 0, outBlob.cbData);
                return output;
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
    }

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

    public sealed class SingleInstance : IDisposable
    {
        public const string WindowTitle = "开源软件管理器";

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

    public sealed class VersionCache
    {
        private readonly object _lock = new object();
        private string _lastSig;
        private string _lastVal;

        public string Read(string target, string executable, Func<string, string> reader)
        {
            string exePath = Path.Combine(target, executable);
            if (!File.Exists(exePath)) return null;
            FileInfo fi = new FileInfo(exePath);
            string resolved = FileSafety.GetFinalPath(exePath).ToLowerInvariant();
            string sig = resolved + "|" + fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + fi.Length.ToString(CultureInfo.InvariantCulture);
            lock (_lock)
            {
                if (_lastSig != sig)
                {
                    string val = reader(target);
                    if (val != null)
                    {
                        _lastSig = sig;
                        _lastVal = val;
                    }
                    return val;
                }
                return _lastVal;
            }
        }
    }

    public static class ZipExtractHelper
    {
        public static void ExtractZip(string archivePath, string stageDir, int maxEntries, long maxTotalBytes)
        {
            if (string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
            {
                throw new FileNotFoundException("找不到安装包文件。", archivePath);
            }
            Directory.CreateDirectory(stageDir);

            bool needTarFallback = false;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;

            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                if (maxEntries > 0 && archive.Entries.Count > maxEntries)
                {
                    throw new InvalidOperationException("安装包文件数量超过限制。");
                }

                List<KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>> validated =
                    new List<KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>>(archive.Entries.Count);

                // Phase A1: validate all entries before writing anything
                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = archive.Entries[i];
                    string rawName = entry.FullName.Replace('\\', '/');
                    bool isDir = rawName.EndsWith("/", StringComparison.Ordinal);
                    string trimmed = rawName.TrimEnd('/');
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixType == 0xA000)
                    {
                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                    }

                    string relative = FileSafety.SafeRelative(trimmed);
                    string key = relative.ToLowerInvariant();
                    total += entry.Length;
                    if (!seen.Add(key) || (maxTotalBytes > 0 && total > maxTotalBytes))
                    {
                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                    }

                    validated.Add(new KeyValuePair<ZipArchiveEntry, KeyValuePair<string, bool>>(
                        entry, new KeyValuePair<string, bool>(relative, isDir)));
                }

                // Phase A2: try managed ZipArchive extraction
                long actualTotal = 0;
                byte[] buffer = new byte[65536];
                for (int i = 0; i < validated.Count; i++)
                {
                    ZipArchiveEntry entry = validated[i].Key;
                    string relative = validated[i].Value.Key;
                    bool isDir = validated[i].Value.Value;
                    string target = FileSafety.RelativeToFullPath(stageDir, relative);
                    if (isDir)
                    {
                        Directory.CreateDirectory(target);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        try
                        {
                            using (Stream src = entry.Open())
                            using (FileStream dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                int read;
                                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    actualTotal += read;
                                    if (maxTotalBytes > 0 && actualTotal > maxTotalBytes)
                                    {
                                        throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                                    }
                                    dst.Write(buffer, 0, read);
                                }
                            }
                        }
                        catch (InvalidDataException)
                        {
                            needTarFallback = true;
                            break;
                        }
                        catch (NotSupportedException)
                        {
                            needTarFallback = true;
                            break;
                        }
                    }
                }
            }

            if (needTarFallback)
            {
                ExtractWithSystemTar(archivePath, stageDir, maxEntries, maxTotalBytes);
            }
        }

        private static string ResolveTarExecutable()
        {
            string systemTar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(systemTar)) return systemTar;
            string searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string directory in searchPath.Split(Path.PathSeparator))
            {
                string path = directory.Trim().Trim('"');
                try
                {
                    if (!Path.IsPathRooted(path)) continue;
                    string candidate = Path.Combine(path, "tar.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        private static void RecreateEmptyDirectory(string directory)
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            Directory.CreateDirectory(directory);
        }

        private static int RunTar(string tarExe, string arguments, string workingDir, int timeoutMs, out string stdout, out string stderr)
        {
            bool timedOut;
            int code = ProcessRunner.Run(tarExe, arguments, workingDir, timeoutMs, Encoding.UTF8, out stdout, out stderr, out timedOut);
            if (timedOut)
            {
                throw new InvalidOperationException("解压压缩包超时。");
            }
            return code;
        }

        private static void ExtractWithSystemTar(string archivePath, string stageDir, int maxEntries, long maxTotalBytes)
        {
            string tarExe = ResolveTarExecutable();
            if (string.IsNullOrEmpty(tarExe))
            {
                throw new InvalidDataException("压缩包使用了不受支持的压缩算法，且系统未找到可用的 tar.exe。");
            }

            RecreateEmptyDirectory(stageDir);

            string cleanArchive = Path.GetFullPath(archivePath);
            string cleanStage = Path.GetFullPath(stageDir);

            string detailOut;
            string detailErr;
            int detailRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-tvf \"{0}\"", cleanArchive), null, 60000, out detailOut, out detailErr);
            if (detailRc == 0 && !string.IsNullOrEmpty(detailOut))
            {
                string[] detailLines = detailOut.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < detailLines.Length; i++)
                {
                    string dl = detailLines[i].TrimStart();
                    if (string.IsNullOrEmpty(dl)) continue;
                    if (dl[0] == 'l' || dl[0] == 'h')
                    {
                        throw new InvalidOperationException("压缩包包含不安全的链接条目：" + dl);
                    }
                }
            }

            string listOut;
            string listErr;
            int listRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-tf \"{0}\"", cleanArchive), null, 60000, out listOut, out listErr);
            if (listRc != 0)
            {
                string detail = string.IsNullOrWhiteSpace(listErr) ? listOut.Trim() : listErr.Trim();
                throw new InvalidDataException("无法读取压缩包内容：" + detail);
            }

            string[] rawLines = listOut.Replace("\r\n", "\n").Split('\n');
            int entryCount = 0;
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;
                entryCount++;
                if (maxEntries > 0 && entryCount > maxEntries)
                {
                    throw new InvalidOperationException("安装包文件数量超过限制。");
                }
                string norm = line.Replace('\\', '/');
                if (norm.StartsWith("/", StringComparison.Ordinal) ||
                    (norm.Length >= 2 && char.IsLetter(norm[0]) && norm[1] == ':'))
                {
                    throw new InvalidOperationException("压缩包包含不安全的路径：" + line);
                }
                string[] segs = norm.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int s = 0; s < segs.Length; s++)
                {
                    if (segs[s] == "..")
                    {
                        throw new InvalidOperationException("压缩包包含不安全的路径：" + line);
                    }
                }
            }

            string exOut;
            string exErr;
            int exRc = RunTar(tarExe, string.Format(CultureInfo.InvariantCulture, "-xf \"{0}\"", cleanArchive), cleanStage, 300000, out exOut, out exErr);
            if (exRc != 0)
            {
                RecreateEmptyDirectory(stageDir);
                string detail = string.IsNullOrWhiteSpace(exErr) ? exOut.Trim() : exErr.Trim();
                throw new InvalidDataException("解压压缩包失败：" + detail);
            }

            // Post-extraction disk audit: verify no reparse points, no path escapes, valid filenames and within limits
            string resolvedStage = FileSafety.GetFinalPath(stageDir);
            string basePrefix = Path.GetFullPath(stageDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            string[] dirs = Directory.GetDirectories(stageDir, "*", SearchOption.AllDirectories);
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i];
                if (FileSafety.IsReparsePoint(d) || !FileSafety.IsWithinRoot(resolvedStage, FileSafety.GetFinalPath(d)))
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("压缩包包含不安全的链接或目录：" + d);
                }
                try
                {
                    string rel = Path.GetFullPath(d).Substring(basePrefix.Length + 1).Replace('\\', '/');
                    FileSafety.SafeRelative(rel);
                }
                catch
                {
                    RecreateEmptyDirectory(stageDir);
                    throw;
                }
            }

            string[] files = Directory.GetFiles(stageDir, "*", SearchOption.AllDirectories);
            if (maxEntries > 0 && files.Length > maxEntries)
            {
                RecreateEmptyDirectory(stageDir);
                throw new InvalidOperationException("安装包文件数量超过限制。");
            }
            long extractedTotal = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                if (FileSafety.IsReparsePoint(f) || !FileSafety.IsWithinRoot(resolvedStage, FileSafety.GetFinalPath(f)))
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("压缩包包含不安全的链接或文件：" + f);
                }
                try
                {
                    string rel = Path.GetFullPath(f).Substring(basePrefix.Length + 1).Replace('\\', '/');
                    FileSafety.SafeRelative(rel);
                }
                catch
                {
                    RecreateEmptyDirectory(stageDir);
                    throw;
                }
                extractedTotal += new FileInfo(f).Length;
                if (maxTotalBytes > 0 && extractedTotal > maxTotalBytes)
                {
                    RecreateEmptyDirectory(stageDir);
                    throw new InvalidOperationException("安装包包含重复路径、链接或解压体积超过 2 GB。");
                }
            }
        }
    }

    public static class ProcessRunner
    {
        public static int Run(
            string fileName,
            string arguments,
            string workingDirectory,
            int timeoutMs,
            Encoding encoding,
            out string stdout,
            out string stderr,
            out bool timedOut)
        {
            ProcessStartInfo psi = new ProcessStartInfo(fileName, arguments ?? "");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (!string.IsNullOrEmpty(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }
            if (encoding != null)
            {
                psi.StandardOutputEncoding = encoding;
                psi.StandardErrorEncoding = encoding;
            }

            string outStr = "";
            string errStr = "";
            timedOut = false;
            using (Process p = Process.Start(psi))
            {
                Thread outReader = new Thread(delegate()
                {
                    try { outStr = p.StandardOutput.ReadToEnd(); } catch { }
                });
                Thread errReader = new Thread(delegate()
                {
                    try { errStr = p.StandardError.ReadToEnd(); } catch { }
                });
                outReader.IsBackground = true;
                errReader.IsBackground = true;
                outReader.Start();
                errReader.Start();

                if (!p.WaitForExit(timeoutMs))
                {
                    timedOut = true;
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                    outReader.Join(1000);
                    errReader.Join(1000);
                    stdout = outStr ?? "";
                    stderr = errStr ?? "";
                    return -1;
                }
                outReader.Join(2000);
                errReader.Join(2000);
                stdout = outStr ?? "";
                stderr = errStr ?? "";
                return p.ExitCode;
            }
        }
    }
}
