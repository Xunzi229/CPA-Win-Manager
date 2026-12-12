using System;
using System.Text.RegularExpressions;

namespace CpaManager
{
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
}
