using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CpaManager
{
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
}
