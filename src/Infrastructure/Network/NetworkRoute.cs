using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace CpaManager
{
    public static class GitHubMirrorUtil
    {
        public static readonly KeyValuePair<string, string>[] MirrorSources = new KeyValuePair<string, string>[]
        {
            new KeyValuePair<string, string>("GitHub 官方源", ""),
            new KeyValuePair<string, string>("GitHub 镜像 · gh-proxy.com", "https://gh-proxy.com/"),
            new KeyValuePair<string, string>("GitHub 镜像 · ghfast.top", "https://ghfast.top/")
        };

        public static string NormalizeMirror(string value)
        {
            if (value == null) throw new ArgumentException("请填写 GitHub 反代地址。");
            string trimmed = value.Trim();
            if (string.IsNullOrEmpty(trimmed)) return "";
            if (trimmed.IndexOf('?') >= 0 || trimmed.IndexOf('#') >= 0 || trimmed.IndexOf('\\') >= 0)
            {
                throw new ArgumentException("请填写有效的 HTTP/HTTPS 反代地址，例如 https://gh-proxy.com/，不含账号、查询参数或片段。");
            }
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i]))
                {
                    throw new ArgumentException("请填写有效的 HTTP/HTTPS 反代地址，例如 https://gh-proxy.com/，不含账号、查询参数或片段。");
                }
            }
            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri) ||
                (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrEmpty(uri.Host) ||
                !string.IsNullOrEmpty(uri.UserInfo) ||
                trimmed.IndexOf('@') >= 0)
            {
                throw new ArgumentException("请填写有效的 HTTP/HTTPS 反代地址，例如 https://gh-proxy.com/，不含账号、查询参数或片段。");
            }
            if (uri.Port == 0)
            {
                throw new ArgumentException("请填写有效的 HTTP/HTTPS 反代地址，例如 https://gh-proxy.com/，不含账号、查询参数或片段。");
            }
            return trimmed.TrimEnd('/') + "/";
        }

        public static string MirrorUrl(string url, string mirror)
        {
            if (string.IsNullOrEmpty(mirror) || string.IsNullOrEmpty(url)) return url;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return url;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return url;
            string host = uri.Host.ToLowerInvariant();
            bool downloadable = false;
            if (host == "github.com")
            {
                string[] parts = uri.AbsolutePath.Split('/');
                downloadable = (parts.Length >= 6 && parts[3] == "releases" &&
                                (parts[4] == "download" || (parts[4] == "latest" && parts[5] == "download"))) ||
                               (parts.Length >= 5 && parts[3] == "archive");
            }
            else if (host == "raw.githubusercontent.com")
            {
                downloadable = true;
            }
            return downloadable ? (mirror + url) : url;
        }

        private static readonly Regex SafeUrlUserInfoRegex = new Regex(@"(?i)(https?://)[^/@\s]+@", RegexOptions.Compiled);

        public static string SafeUrl(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string candidate = value.Contains("://") ? value : ("http://" + value);
            Uri uri;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri))
            {
                string sanitized = SafeUrlUserInfoRegex.Replace(candidate, "$1");
                int q = sanitized.IndexOf('?');
                return q >= 0 ? (sanitized.Substring(0, q) + "?[已隐藏参数]") : sanitized;
            }
            string host = uri.Host ?? "";
            if (host.Contains(":") && !host.StartsWith("[", StringComparison.Ordinal))
            {
                host = "[" + host + "]";
            }
            string portPart = uri.IsDefaultPort ? "" : (":" + uri.Port.ToString(CultureInfo.InvariantCulture));
            string path = uri.AbsolutePath ?? "";
            bool hasQuery = !string.IsNullOrEmpty(uri.Query);
            return uri.Scheme + "://" + host + portPart + path + (hasQuery ? "?[已隐藏参数]" : "");
        }

        public static NetworkRoute LoggedRoute(NetworkRoute route, Action<double?, string> report)
        {
            Action<double?, string> logger = (route != null && route.Report != null) ? route.Report : report;
            NetworkRoute r = route != null
                ? route.WithReport(logger)
                : new NetworkRoute("", "", false, logger);
            string official = !string.IsNullOrEmpty(r.Proxy) ? SafeUrl(r.Proxy) : "直连";
            string mirror = !string.IsNullOrEmpty(r.GitHubMirror) ? SafeUrl(r.GitHubMirror) : "GitHub 官方源";
            string mirrorProxy = r.MirrorUseProxy ? official : "直连";
            if (logger != null)
            {
                logger(null, string.Format(CultureInfo.InvariantCulture,
                    "网络设置：官方源/版本查询 HTTP 代理={0}；下载源={1}；镜像 HTTP 代理={2}。",
                    official, mirror, mirrorProxy));
            }
            return r;
        }

        private static readonly HashSet<int> FallbackStatusCodes = new HashSet<int>(new int[]
        {
            401, 403, 404, 408, 410, 429, 500, 502, 503, 504
        });

        public static T DownloadFallback<T>(NetworkRoute route, Action<double?, string> report, Func<NetworkRoute, T> operation)
        {
            NetworkRoute activeRoute = LoggedRoute(route, report);
            string mirror = activeRoute.GitHubMirror;
            string reason = null;
            Exception firstError = null;
            try
            {
                return operation(activeRoute);
            }
            catch (HttpStatusException ex)
            {
                if (string.IsNullOrEmpty(mirror) || !FallbackStatusCodes.Contains(ex.StatusCode))
                {
                    throw;
                }
                reason = "HTTP " + ex.StatusCode.ToString(CultureInfo.InvariantCulture);
                firstError = ex;
            }
            catch (WebException wex)
            {
                if (string.IsNullOrEmpty(mirror)) throw;
                reason = wex.Status.ToString();
                firstError = wex;
            }
            catch (IOException ioex)
            {
                if (string.IsNullOrEmpty(mirror)) throw;
                reason = ioex.Message;
                firstError = ioex;
            }

            string mirrorHost = "";
            Uri mUri;
            if (Uri.TryCreate(mirror, UriKind.Absolute, out mUri)) mirrorHost = mUri.Host;
            if (report != null)
            {
                report(null, string.Format(CultureInfo.InvariantCulture,
                    "GitHub 镜像 {0} 下载异常（{1}），正在回退 GitHub 官方源（保留当前 HTTP/HTTPS 代理）…",
                    mirrorHost, reason));
            }
            NetworkRoute fallbackRoute = LoggedRoute(activeRoute.WithoutMirror(activeRoute.Report), report);
            try
            {
                return operation(fallbackRoute);
            }
            catch (HttpStatusException fallbackHttp)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "镜像下载失败（{0}），回退 GitHub 官方源仍失败（HTTP {1}）。请检查网络代理或更换下载源。",
                    reason, fallbackHttp.StatusCode), fallbackHttp);
            }
            catch (WebException fallbackWeb)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "镜像下载失败（{0}），回退 GitHub 官方源仍无法连接。请检查网络代理或更换下载源。",
                    reason), fallbackWeb);
            }
            catch (Exception fallbackErr)
            {
                if (fallbackErr is DownloadCancelled || fallbackErr is InvalidOperationException) throw;
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "镜像下载失败（{0}），回退 GitHub 官方源仍失败（{1}）。",
                    reason, fallbackErr.Message), firstError);
            }
        }
    }

    public sealed class NetworkRoute
    {
        public string Proxy { get; private set; }
        public string GitHubMirror { get; private set; }
        public bool MirrorUseProxy { get; private set; }
        public Action<double?, string> Report { get; private set; }
        internal DownloadControl Control { get; private set; }

        public NetworkRoute(string proxy, string githubMirror, bool mirrorUseProxy, Action<double?, string> report)
        {
            Proxy = (proxy ?? "").Trim();
            GitHubMirror = GitHubMirrorUtil.NormalizeMirror(githubMirror ?? "");
            MirrorUseProxy = mirrorUseProxy;
            Report = report;
        }

        internal NetworkRoute WithControl(DownloadControl control)
        {
            return new NetworkRoute(Proxy, GitHubMirror, MirrorUseProxy, Report) { Control = control };
        }

        public NetworkRoute WithReport(Action<double?, string> report)
        {
            return new NetworkRoute(Proxy, GitHubMirror, MirrorUseProxy, report ?? Report) { Control = Control };
        }

        public NetworkRoute WithoutMirror(Action<double?, string> report)
        {
            return new NetworkRoute(Proxy, "", MirrorUseProxy, report ?? Report) { Control = Control };
        }
    }
}
