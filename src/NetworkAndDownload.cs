using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CpaManager
{
    public sealed class NetworkRoute
    {
        public string Proxy { get; private set; }
        public string GitHubMirror { get; private set; }
        public bool MirrorUseProxy { get; private set; }
        public Action<double?, string> Report { get; private set; }

        public NetworkRoute(string proxy, string githubMirror, bool mirrorUseProxy, Action<double?, string> report)
        {
            Proxy = (proxy ?? "").Trim();
            GitHubMirror = GitHubMirrorUtil.NormalizeMirror(githubMirror ?? "");
            MirrorUseProxy = mirrorUseProxy;
            Report = report;
        }

        public NetworkRoute WithReport(Action<double?, string> report)
        {
            return new NetworkRoute(Proxy, GitHubMirror, MirrorUseProxy, report ?? Report);
        }

        public NetworkRoute WithoutMirror(Action<double?, string> report)
        {
            return new NetworkRoute(Proxy, "", MirrorUseProxy, report ?? Report);
        }
    }

    public sealed class HttpStatusException : Exception
    {
        public int StatusCode { get; private set; }
        public string RequestUrl { get; private set; }
        public string Reason { get; private set; }

        public HttpStatusException(string url, int statusCode, string reason)
            : base(string.Format(CultureInfo.InvariantCulture, "HTTP Error {0}: {1}", statusCode, reason))
        {
            RequestUrl = url ?? "";
            StatusCode = statusCode;
            Reason = reason ?? "";
        }
    }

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

    public sealed class HttpResponseWrapper : IDisposable
    {
        public HttpWebResponse Response { get; private set; }
        public Stream Stream { get; private set; }
        public int StatusCode { get; private set; }
        public string FinalUrl { get; private set; }
        public WebHeaderCollection Headers { get { return Response.Headers; } }

        public HttpResponseWrapper(HttpWebResponse response, string finalUrl)
        {
            Response = response;
            try
            {
                Stream = response.GetResponseStream();
            }
            catch
            {
                try { response.Close(); } catch { }
                throw;
            }
            StatusCode = (int)response.StatusCode;
            FinalUrl = finalUrl;
        }

        public void Dispose()
        {
            try { if (Stream != null) Stream.Dispose(); } catch { }
            try { if (Response != null) Response.Close(); } catch { }
        }
    }

    public static class HttpEngine
    {
        private static int _requestCounter = 0;

        public static void InitializeSecurity()
        {
            try
            {
                try
                {
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
                }
                catch
                {
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                }
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
        }

        public static WebProxy ValidateProxy(string proxy)
        {
            string trimmed = (proxy ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;
            if (!trimmed.Contains("://")) trimmed = "http://" + trimmed;
            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri) ||
                (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrEmpty(uri.Host))
            {
                throw new ArgumentException("请填写 HTTP/HTTPS 代理，例如 http://127.0.0.1:7890（不支持 SOCKS）。");
            }
            if (uri.Port <= 0 || uri.Port > 65535 || uri.IsDefaultPort && !trimmed.Contains(":80") && !trimmed.Contains(":443"))
            {
                throw new ArgumentException("代理地址需要有效端口，例如 http://127.0.0.1:7890。");
            }
            WebProxy wp = new WebProxy(uri.Scheme + "://" + uri.Host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                int colon = uri.UserInfo.IndexOf(':');
                string user = colon >= 0 ? Uri.UnescapeDataString(uri.UserInfo.Substring(0, colon)) : Uri.UnescapeDataString(uri.UserInfo);
                string pass = colon >= 0 ? Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1)) : "";
                wp.Credentials = new NetworkCredential(user, pass);
            }
            return wp;
        }

        public static HttpResponseWrapper Open(string url, NetworkRoute route, string userAgent, Dictionary<string, string> headers, int timeoutMs)
        {
            return Open(url, route, userAgent, headers, timeoutMs, null);
        }

        public static HttpResponseWrapper Open(string url, NetworkRoute route, string userAgent, Dictionary<string, string> headers, int timeoutMs, DownloadControl cancel)
        {
            NetworkRoute r = route ?? new NetworkRoute("", "", false, null);
            WebProxy configuredProxy = ValidateProxy(r.Proxy);
            string currentUrl = GitHubMirrorUtil.MirrorUrl(url, r.GitHubMirror);

            for (int redirectCount = 0; redirectCount < 10; redirectCount++)
            {
                if (cancel != null) cancel.CheckCancel();
                Uri reqUri;
                if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out reqUri) ||
                    (!string.Equals(reqUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(reqUri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("拒绝非 HTTP/HTTPS 请求地址。");
                }
                bool mirrored = !string.IsNullOrEmpty(r.GitHubMirror) &&
                    currentUrl.StartsWith(r.GitHubMirror, StringComparison.OrdinalIgnoreCase);

                int reqId = Interlocked.Increment(ref _requestCounter);
                Stopwatch sw = Stopwatch.StartNew();
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(reqUri);
                req.Method = "GET";
                req.UserAgent = string.IsNullOrEmpty(userAgent) ? "CLIProxyAPI-Updater/1.0" : userAgent;
                req.AllowAutoRedirect = false;
                req.AutomaticDecompression = DecompressionMethods.None;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.ServicePoint.Expect100Continue = false;

                bool useProxy = (!mirrored || r.MirrorUseProxy) && configuredProxy != null;
                req.Proxy = useProxy ? (IWebProxy)configuredProxy : null;

                string rangeHeader = null;
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> kv in headers)
                    {
                        if (string.Equals(kv.Key, "Range", StringComparison.OrdinalIgnoreCase))
                        {
                            rangeHeader = kv.Value;
                            Match rm = Regex.Match(kv.Value ?? "", @"^bytes=(\d+)-(\d*)$");
                            if (rm.Success)
                            {
                                long rStart = long.Parse(rm.Groups[1].Value, CultureInfo.InvariantCulture);
                                if (!string.IsNullOrEmpty(rm.Groups[2].Value))
                                {
                                    req.AddRange(rStart, long.Parse(rm.Groups[2].Value, CultureInfo.InvariantCulture));
                                }
                                else
                                {
                                    req.AddRange(rStart);
                                }
                            }
                            else
                            {
                                req.Headers["Range"] = kv.Value;
                            }
                        }
                        else if (string.Equals(kv.Key, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                        {
                            req.Headers["Accept-Encoding"] = kv.Value;
                        }
                        else
                        {
                            req.Headers[kv.Key] = kv.Value;
                        }
                    }
                }

                if (r.Report != null)
                {
                    string proxyText = useProxy ? GitHubMirrorUtil.SafeUrl(r.Proxy) : "直连";
                    string sourceText = mirrored ? "GitHub 镜像" : "GitHub 官方/原始地址";
                    string byteRange = string.IsNullOrEmpty(rangeHeader) ? "完整文件" : rangeHeader;
                    r.Report(null, string.Format(CultureInfo.InvariantCulture,
                        "网络请求 #{0}：GET {1} | 来源={2} | HTTP 代理={3} | Range={4}",
                        reqId, GitHubMirrorUtil.SafeUrl(currentUrl), sourceText, proxyText, byteRange));
                }

                HttpWebResponse resp = null;
                if (cancel != null) cancel.RegisterRequest(req);
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException wex)
                {
                    resp = wex.Response as HttpWebResponse;
                    if (resp != null)
                    {
                        int code = (int)resp.StatusCode;
                        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                        {
                            // Fall through to redirect handling
                        }
                        else
                        {
                            if (r.Report != null)
                            {
                                double secs = sw.Elapsed.TotalSeconds;
                                string len = resp.Headers["Content-Length"] ?? "未知";
                                string cr = resp.Headers["Content-Range"] ?? "无";
                                r.Report(null, string.Format(CultureInfo.InvariantCulture,
                                    "网络响应 #{0}：HTTP {1} | 耗时={2:F2}s | 字节数={3} | Content-Range={4}",
                                    reqId, code, secs, len, cr));
                                r.Report(null, string.Format(CultureInfo.InvariantCulture,
                                    "网络连接失败：{0} | 原因=HTTP {1} {2}",
                                    GitHubMirrorUtil.SafeUrl(currentUrl), code, resp.StatusDescription));
                            }
                            string desc = resp.StatusDescription;
                            resp.Close();
                            throw new HttpStatusException(currentUrl, code, desc);
                        }
                    }
                    else
                    {
                        if (r.Report != null)
                        {
                            r.Report(null, string.Format(CultureInfo.InvariantCulture,
                                "网络连接失败：{0} | 原因={1}",
                                GitHubMirrorUtil.SafeUrl(currentUrl), wex.Status));
                        }
                        throw;
                    }
                }
                finally
                {
                    if (cancel != null) cancel.UnregisterRequest(req);
                }

                int status = (int)resp.StatusCode;
                if (r.Report != null)
                {
                    double secs = sw.Elapsed.TotalSeconds;
                    string len = resp.Headers["Content-Length"] ?? "未知";
                    string cr = resp.Headers["Content-Range"] ?? "无";
                    r.Report(null, string.Format(CultureInfo.InvariantCulture,
                        "网络响应 #{0}：HTTP {1} | 耗时={2:F2}s | 字节数={3} | Content-Range={4}",
                        reqId, status, secs, len, cr));
                }

                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                {
                    string location = resp.Headers["Location"];
                    resp.Close();
                    if (string.IsNullOrEmpty(location))
                    {
                        throw new HttpStatusException(currentUrl, status, "Redirect without Location");
                    }
                    Uri nextUri = new Uri(reqUri, location);
                    if (!string.Equals(nextUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(nextUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("HTTP 重定向指向了不安全的协议。");
                    }
                    if (string.Equals(reqUri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(nextUri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("拒绝从 HTTPS 降级重定向到 HTTP。");
                    }
                    currentUrl = nextUri.AbsoluteUri;
                    continue;
                }

                return new HttpResponseWrapper(resp, currentUrl);
            }

            throw new InvalidOperationException("HTTP 重定向次数过多。");
        }

        public static string ReadText(string url, NetworkRoute route, string userAgent)
        {
            string unusedFinalUrl;
            return ReadText(url, route, userAgent, out unusedFinalUrl, null);
        }

        public static string ReadText(string url, NetworkRoute route, string userAgent, DownloadControl cancel)
        {
            string unusedFinalUrl;
            return ReadText(url, route, userAgent, out unusedFinalUrl, cancel);
        }

        public static string ReadText(string url, NetworkRoute route, string userAgent, out string finalUrl)
        {
            return ReadText(url, route, userAgent, out finalUrl, null);
        }

        public static string ReadText(string url, NetworkRoute route, string userAgent, out string finalUrl, DownloadControl cancel)
        {
            const int MaxTextBytes = 32 * 1024 * 1024;
            if (cancel != null) cancel.CheckCancel();
            using (HttpResponseWrapper resp = Open(url, route, userAgent, null, 45000, cancel))
            using (MemoryStream ms = new MemoryStream())
            {
                finalUrl = resp.FinalUrl;
                byte[] buf = new byte[65536];
                int read;
                long total = 0;
                while ((read = resp.Stream.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancel != null) cancel.CheckCancel();
                    total += read;
                    if (total > MaxTextBytes)
                    {
                        throw new InvalidOperationException("响应文本体积超出安全限制（32 MB）。");
                    }
                    ms.Write(buf, 0, read);
                }
                byte[] bytes = ms.ToArray();
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                {
                    return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
                }
                return Encoding.UTF8.GetString(bytes);
            }
        }

        public static string ReadReleaseText(string url, NetworkRoute route, string userAgent)
        {
            string unusedFinalUrl;
            return ReadReleaseText(url, route, userAgent, out unusedFinalUrl);
        }

        public static string ReadReleaseText(string url, NetworkRoute route, string userAgent, out string finalUrl)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return ReadText(url, route, userAgent, out finalUrl);
                }
                catch (Exception ex)
                {
                    bool retry = true;
                    HttpStatusException hex = ex as HttpStatusException;
                    if (hex != null)
                    {
                        retry = hex.StatusCode == 408 || hex.StatusCode == 429 ||
                                hex.StatusCode == 500 || hex.StatusCode == 502 ||
                                hex.StatusCode == 503 || hex.StatusCode == 504;
                    }
                    else if (!(ex is WebException) && !(ex is IOException))
                    {
                        throw;
                    }
                    if (attempt == 0 && retry)
                    {
                        Thread.Sleep(300);
                        continue;
                    }
                    string stage = url.Contains("/releases/expanded_assets/") ? "发布附件列表" : "发布页面";
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        "读取 GitHub {0}失败：{1}。请检查网络或代理后重试。", stage, ex.Message), ex);
                }
            }
            throw new InvalidOperationException("读取 GitHub 发布信息失败。");
        }
    }

    public sealed class DownloadCancelled : Exception
    {
        public DownloadCancelled(string message) : base(message) { }
    }

    public sealed class DownloadProgress
    {
        public long Received { get; private set; }
        public long Total { get; private set; }
        public bool Indeterminate { get { return Total <= 0; } }
        public double Percent { get { return Indeterminate ? 0 : Math.Min(100, 100.0 * Received / Total); } }
        public string Label
        {
            get { return Indeterminate ? DownloadEngine.SizeText(Received) : Math.Floor(Percent).ToString(CultureInfo.InvariantCulture) + "%"; }
        }

        public DownloadProgress(long received, long total)
        {
            Received = received;
            Total = total;
        }
    }

    public sealed class DownloadControl : IDisposable
    {
        public Action<DownloadProgress> TransferProgress;
        private readonly ManualResetEventSlim _cancelled = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _paused = new ManualResetEventSlim(false);
        private readonly object _phaseLock = new object();
        private readonly object _reqLock = new object();
        private readonly List<HttpWebRequest> _activeRequests = new List<HttpWebRequest>();
        private volatile bool _isCancelled;
        private volatile bool _isPaused;
        private volatile bool _disposed;
        private string _phase = "running";

        public void RegisterRequest(HttpWebRequest req)
        {
            if (req == null) return;
            lock (_reqLock)
            {
                if (_isCancelled || _isPaused || _disposed)
                {
                    try { req.Abort(); } catch { }
                    return;
                }
                _activeRequests.Add(req);
            }
        }

        public void UnregisterRequest(HttpWebRequest req)
        {
            if (req == null) return;
            lock (_reqLock)
            {
                _activeRequests.Remove(req);
            }
        }

        private void AbortActiveRequests()
        {
            HttpWebRequest[] snapshot;
            lock (_reqLock)
            {
                snapshot = _activeRequests.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i].Abort(); } catch { }
            }
        }

        public string Phase
        {
            get { lock (_phaseLock) { return _phase; } }
        }

        public bool IsCancelled
        {
            get { return _isCancelled; }
        }

        public bool IsPaused
        {
            get { return _isPaused; }
        }

        public void SetCancelled()
        {
            lock (_phaseLock)
            {
                _isCancelled = true;
                _isPaused = false;
                if (!_disposed)
                {
                    try { _cancelled.Set(); _paused.Reset(); } catch (ObjectDisposedException) { }
                }
            }
            AbortActiveRequests();
        }

        public bool RequestCancel()
        {
            bool accepted = false;
            lock (_phaseLock)
            {
                if (_phase != "committing")
                {
                    _isCancelled = true;
                    _isPaused = false;
                    if (!_disposed)
                    {
                        try { _cancelled.Set(); _paused.Reset(); } catch (ObjectDisposedException) { }
                    }
                    accepted = true;
                }
            }
            if (accepted) AbortActiveRequests();
            return accepted;
        }

        public void BeginCommit()
        {
            CheckCancel();
            lock (_phaseLock)
            {
                if (_isCancelled)
                {
                    throw new DownloadCancelled("任务已取消，下载缓存已保留。");
                }
                _isPaused = false;
                if (!_disposed)
                {
                    try { _paused.Reset(); } catch (ObjectDisposedException) { }
                }
                _phase = "committing";
            }
        }

        public void NextStage()
        {
            lock (_phaseLock)
            {
                _phase = "running";
            }
            CheckCancel();
        }

        public void Finish()
        {
            lock (_phaseLock)
            {
                _phase = "finished";
            }
        }

        public void Pause()
        {
            bool pausedNow = false;
            lock (_phaseLock)
            {
                if (_phase != "committing")
                {
                    _isPaused = true;
                    if (!_disposed)
                    {
                        try { _paused.Set(); } catch (ObjectDisposedException) { }
                    }
                    pausedNow = true;
                }
            }
            if (pausedNow) AbortActiveRequests();
        }

        public void Resume()
        {
            lock (_phaseLock)
            {
                _isPaused = false;
                if (!_disposed)
                {
                    try { _paused.Reset(); } catch (ObjectDisposedException) { }
                }
            }
        }

        public void CheckCancel()
        {
            while (_isPaused && !_isCancelled && !_disposed)
            {
                try { _cancelled.Wait(100); }
                catch (ObjectDisposedException) { break; }
            }
            if (_isCancelled)
            {
                throw new DownloadCancelled("下载已中断，缓存已保留；支持分段的附件可在下次继续下载。");
            }
        }

        public void Dispose()
        {
            lock (_phaseLock)
            {
                if (_disposed) return;
                _disposed = true;
                try { _cancelled.Dispose(); } catch { }
                try { _paused.Dispose(); } catch { }
            }
        }
    }

    public sealed class RangeUnsupportedException : Exception
    {
        public RangeUnsupportedException(string message) : base(message) { }
    }

    public static class DownloadEngine
    {
        public const int DefaultWorkers = 4;
        public const int MinWorkers = 1;
        public const int MaxWorkers = 16;

        public static string SizeText(long? size)
        {
            if (!size.HasValue || size.Value < 0) return "大小未知";
            long s = size.Value;
            if (s >= 1024L * 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:F2} GB", s / (1024.0 * 1024.0 * 1024.0));
            if (s >= 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:F2} MB", s / (1024.0 * 1024.0));
            if (s >= 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:F2} KB", s / 1024.0);
            return s.ToString(CultureInfo.InvariantCulture) + " B";
        }

        private static void CheckCancel(DownloadControl cancel)
        {
            if (cancel != null) cancel.CheckCancel();
        }

        private static HttpResponseWrapper ConnectWithRetry(string url, NetworkRoute route, Dictionary<string, string> headers, DownloadControl cancel)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                CheckCancel(cancel);
                try
                {
                    return HttpEngine.Open(url, route, "CLIProxyAPI-Updater/1.0", headers, 10000, cancel);
                }
                catch (HttpStatusException hex)
                {
                    CheckCancel(cancel);
                    if (hex.StatusCode == 401 || hex.StatusCode == 403 || hex.StatusCode == 404 || hex.StatusCode == 410 || hex.StatusCode == 429)
                    {
                        throw;
                    }
                    if (attempt == 2) throw;
                }
                catch (Exception ex)
                {
                    CheckCancel(cancel);
                    if (ex is DownloadCancelled) throw;
                    if (!(ex is WebException) && !(ex is IOException)) throw;
                    if (attempt == 2) throw;
                }
                Thread.Sleep(attempt == 0 ? 300 : 800);
            }
            throw new InvalidOperationException("连接失败。");
        }

        public static string Fetch(string url, string destination, Action<double?, string> report, NetworkRoute route, DownloadControl cancel, string cacheRoot, string identity, int workers)
        {
            CheckCancel(cancel);
            string effectiveCacheRoot = string.IsNullOrEmpty(cacheRoot) ? Path.Combine(AppPaths.Root, ".download-cache") : cacheRoot;
            string id = identity ?? "";
            string key = FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(url + "\n" + id));
            string cache = Path.Combine(effectiveCacheRoot, key);
            Directory.CreateDirectory(cache);

            string resultSha;
            using (new UpdateLock(cache))
            {
                bool ranged = false;
                long total = 0;
                string etag = "";
                string modified = "";
                HttpResponseWrapper directFullResponse = null;

                Dictionary<string, string> probeHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                probeHeaders["Range"] = "bytes=0-0";
                probeHeaders["Accept-Encoding"] = "identity";

                HttpResponseWrapper probeResp = ConnectWithRetry(url, route, probeHeaders, cancel);
                try
                {
                    string cr = probeResp.Headers["Content-Range"] ?? "";
                    Match m = Regex.Match(cr, @"^bytes 0-0/(\d+)$");
                    ranged = probeResp.StatusCode == 206 && m.Success;
                    if (ranged)
                    {
                        total = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        long cl;
                        if (long.TryParse(probeResp.Headers["Content-Length"] ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out cl))
                        {
                            total = cl;
                        }
                        if (probeResp.StatusCode == 200)
                        {
                            directFullResponse = probeResp;
                            probeResp = null;
                        }
                    }
                    if (probeResp != null)
                    {
                        etag = probeResp.Headers["ETag"] ?? "";
                        modified = probeResp.Headers["Last-Modified"] ?? "";
                    }
                    else if (directFullResponse != null)
                    {
                        etag = directFullResponse.Headers["ETag"] ?? "";
                        modified = directFullResponse.Headers["Last-Modified"] ?? "";
                    }
                }
                finally
                {
                    if (probeResp != null) probeResp.Dispose();
                }

                try
                {
                CheckCancel(cancel);
                string validator = (!string.IsNullOrEmpty(etag) && !etag.StartsWith("W/", StringComparison.Ordinal)) ? etag : modified;
                bool resumable = ranged && (!string.IsNullOrEmpty(validator) || !string.IsNullOrEmpty(id));

                int workerTarget = Math.Min(Math.Max(MinWorkers, workers), MaxWorkers);
                int count = ranged ? Math.Min(workerTarget, (int)Math.Max(1L, total / (1024L * 1024L))) : 1;
                if (count < 1) count = 1;

                long[][] ranges = new long[count][];
                for (int i = 0; i < count; i++)
                {
                    long s = (total * i) / count;
                    long e = (total * (i + 1)) / count - 1;
                    ranges[i] = new long[] { s, e };
                }

                Dictionary<string, object> metadata = new Dictionary<string, object>(StringComparer.Ordinal);
                metadata["url"] = url;
                metadata["identity"] = id;
                metadata["total"] = total;
                metadata["etag"] = etag;
                metadata["modified"] = modified;
                List<object> rangesList = new List<object>(count);
                for (int i = 0; i < count; i++)
                {
                    List<object> pair = new List<object>(2);
                    pair.Add(ranges[i][0]);
                    pair.Add(ranges[i][1]);
                    rangesList.Add(pair);
                }
                metadata["ranges"] = rangesList;

                string metadataPath = Path.Combine(cache, "metadata.json");
                Dictionary<string, object> previous = null;
                try
                {
                    if (File.Exists(metadataPath))
                    {
                        previous = JsonUtil.ParseDict(File.ReadAllText(metadataPath, Encoding.UTF8));
                    }
                }
                catch { previous = null; }

                if (!resumable || !JsonUtil.JsonEquals(previous, metadata))
                {
                    string[] oldParts = Directory.GetFiles(cache, "*.part");
                    for (int i = 0; i < oldParts.Length; i++)
                    {
                        try { File.Delete(oldParts[i]); } catch { }
                    }
                }

                FileSafety.AtomicWriteText(metadataPath, JsonUtil.Stringify(metadata, false));

                object progressLock = new object();
                long[] amounts = new long[count];
                Stopwatch sw = Stopwatch.StartNew();
                double lastReportSec = -1.0;
                long initialBytes = 0;
                int stoppedFlag = 0;

                for (int i = 0; i < count; i++)
                {
                    string partPath = Path.Combine(cache, i.ToString(CultureInfo.InvariantCulture) + ".part");
                    long expectedLen = ranges[i][1] - ranges[i][0] + 1;
                    long amount = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                    if (amount > expectedLen || !resumable)
                    {
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        amount = 0;
                    }
                    amounts[i] = amount;
                    initialBytes += amount;
                }

                Action<int, long, bool> reportProgress = delegate(int index, long amount, bool force)
                {
                    lock (progressLock)
                    {
                        amounts[index] = amount;
                        double now = sw.Elapsed.TotalSeconds;
                        if (!force && lastReportSec >= 0 && (now - lastReportSec) < 0.15) return;
                        lastReportSec = now;
                        long received = 0;
                        for (int k = 0; k < amounts.Length; k++) received += amounts[k];
                        double speed = Math.Max(0.0, (double)(received - initialBytes)) / Math.Max(now, 0.01);
                        string msg = "下载：" + SizeText(received);
                        if (total > 0) msg += " / " + SizeText(total);
                        msg += string.Format(CultureInfo.InvariantCulture, " · {0}/s · {1} 线程", SizeText((long)speed), count);
                        double? pct = total > 0 ? (double?)(10.0 + 60.0 * received / total) : null;
                        if (cancel != null && cancel.TransferProgress != null)
                            cancel.TransferProgress(new DownloadProgress(received, total));
                        if (report != null) report(pct, msg);
                    }
                };

                if (report != null)
                {
                    string initMsg = string.Format(CultureInfo.InvariantCulture, "使用 {0} 线程下载", count) +
                                     (initialBytes > 0 ? string.Format(CultureInfo.InvariantCulture, "，继续已下载的 {0}。", SizeText(initialBytes)) : "。");
                    report(10.0, initMsg);
                }

                if (ranged)
                {
                    if (directFullResponse != null)
                    {
                        directFullResponse.Dispose();
                        directFullResponse = null;
                    }
                    reportProgress(0, amounts[0], true);
                    Task[] tasks = new Task[count];
                    Exception[] errors = new Exception[count];
                    for (int i = 0; i < count; i++)
                    {
                        int partIndex = i;
                        tasks[i] = Task.Factory.StartNew(delegate()
                        {
                            try
                            {
                                long start = ranges[partIndex][0];
                                long end = ranges[partIndex][1];
                                long partTotal = end - start + 1;
                                string partPath = Path.Combine(cache, partIndex.ToString(CultureInfo.InvariantCulture) + ".part");
                                for (int attempt = 0; attempt < 3; attempt++)
                                {
                                    CheckCancel(cancel);
                                    if (Volatile.Read(ref stoppedFlag) != 0) return;
                                    long offset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                                    if (offset == partTotal) return;

                                    Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                    h["Range"] = string.Format(CultureInfo.InvariantCulture, "bytes={0}-{1}", start + offset, end);
                                    h["Accept-Encoding"] = "identity";
                                    if (!string.IsNullOrEmpty(validator)) h["If-Range"] = validator;

                                    try
                                    {
                                        using (HttpResponseWrapper resp = HttpEngine.Open(url, route, "CLIProxyAPI-Updater/1.0", h, 10000, cancel))
                                        {
                                            string expectedCr = string.Format(CultureInfo.InvariantCulture, "bytes {0}-{1}/{2}", start + offset, end, total);
                                            if (resp.StatusCode != 206) throw new RangeUnsupportedException("服务器没有接受分段请求。");
                                            if (!string.Equals(resp.Headers["Content-Range"], expectedCr, StringComparison.Ordinal))
                                            {
                                                throw new InvalidOperationException("服务器返回的下载范围不一致，已停止下载。");
                                            }
                                            if (!string.IsNullOrEmpty(etag) && resp.Headers["ETag"] != etag)
                                            {
                                                throw new InvalidOperationException("下载文件发生变化，请重新获取附件。");
                                            }
                                            if (string.IsNullOrEmpty(etag) && !string.IsNullOrEmpty(modified) && resp.Headers["Last-Modified"] != modified)
                                            {
                                                throw new InvalidOperationException("下载文件发生变化，请重新获取附件。");
                                            }
                                            using (FileStream output = new FileStream(partPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                                            {
                                                byte[] buf = new byte[64 * 1024];
                                                int read;
                                                while (true)
                                                {
                                                    CheckCancel(cancel);
                                                    if (Volatile.Read(ref stoppedFlag) != 0) return;
                                                    read = resp.Stream.Read(buf, 0, buf.Length);
                                                    if (read <= 0) break;
                                                    if (offset + read > partTotal)
                                                    {
                                                        throw new InvalidOperationException("下载分段长度异常。");
                                                    }
                                                    output.Write(buf, 0, read);
                                                    offset += read;
                                                    reportProgress(partIndex, offset, false);
                                                }
                                            }
                                        }
                                        if (offset != partTotal) throw new IOException("下载分段不完整。");
                                        reportProgress(partIndex, offset, true);
                                        return;
                                    }
                                    catch (HttpStatusException hex)
                                    {
                                        if (hex.StatusCode == 401 || hex.StatusCode == 403 || hex.StatusCode == 404 || hex.StatusCode == 410 || hex.StatusCode == 429)
                                        {
                                            throw;
                                        }
                                        if (attempt == 2) throw;
                                    }
                                    catch (Exception ex)
                                    {
                                        if (ex is DownloadCancelled || ex is RangeUnsupportedException || ex is InvalidOperationException) throw;
                                        if (attempt == 2) throw;
                                    }
                                    Thread.Sleep(attempt == 0 ? 300 : 800);
                                }
                                throw new InvalidOperationException("分段下载失败。");
                            }
                            catch (Exception ex)
                            {
                                Volatile.Write(ref stoppedFlag, 1);
                                errors[partIndex] = ex;
                            }
                        }, TaskCreationOptions.LongRunning);
                    }
                    Task.WaitAll(tasks);
                    CheckCancel(cancel);
                    List<Exception> actualErrors = new List<Exception>();
                    for (int i = 0; i < count; i++)
                    {
                        if (errors[i] != null) actualErrors.Add(errors[i]);
                    }
                    if (actualErrors.Count > 0)
                    {
                        bool allRangeUnsupported = true;
                        for (int i = 0; i < actualErrors.Count; i++)
                        {
                            if (!(actualErrors[i] is RangeUnsupportedException))
                            {
                                allRangeUnsupported = false;
                                break;
                            }
                        }
                        if (allRangeUnsupported)
                        {
                            ranged = false;
                        }
                        else
                        {
                            throw actualErrors[0];
                        }
                    }
                }

                List<string> partFiles = new List<string>();
                if (!ranged)
                {
                    count = 1;
                    if (report != null) report(null, "服务器不支持分段下载，使用单线程；中断后需重新下载。");
                    amounts = new long[1];
                    initialBytes = 0;
                    string singlePart = Path.Combine(cache, "single.part");
                    Dictionary<string, string> singleHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    singleHeaders["Accept-Encoding"] = "identity";
                    HttpResponseWrapper resp = directFullResponse;
                    directFullResponse = null;
                    if (resp == null)
                    {
                        resp = ConnectWithRetry(url, route, singleHeaders, cancel);
                    }
                    using (resp)
                    using (FileStream output = new FileStream(singlePart, FileMode.Create, FileAccess.Write, FileShare.Read))
                    {
                        long cl;
                        total = long.TryParse(resp.Headers["Content-Length"] ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out cl) ? cl : 0;
                        long received = 0;
                        reportProgress(0, received, true);
                        byte[] buf = new byte[64 * 1024];
                        int read;
                        while (true)
                        {
                            CheckCancel(cancel);
                            read = resp.Stream.Read(buf, 0, buf.Length);
                            if (read <= 0) break;
                            output.Write(buf, 0, read);
                            received += read;
                            reportProgress(0, received, false);
                        }
                        if (total > 0 && received != total)
                        {
                            throw new InvalidOperationException("下载不完整，请重试。");
                        }
                        reportProgress(0, received, true);
                    }
                    partFiles.Add(singlePart);
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        partFiles.Add(Path.Combine(cache, i.ToString(CultureInfo.InvariantCulture) + ".part"));
                    }
                }

                CheckCancel(cancel);
                if (cancel != null && cancel.TransferProgress != null) cancel.TransferProgress(null);
                string destDir = Path.GetDirectoryName(Path.GetFullPath(destination));
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                using (SHA256 sha = SHA256.Create())
                using (FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[256 * 1024];
                    for (int i = 0; i < partFiles.Count; i++)
                    {
                        using (FileStream src = File.OpenRead(partFiles[i]))
                        {
                            int read;
                            while ((read = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                CheckCancel(cancel);
                                output.Write(buf, 0, read);
                                sha.TransformBlock(buf, 0, read, null, 0);
                            }
                        }
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    resultSha = FileSafety.BytesToHex(sha.Hash);
                }

                for (int i = 0; i < partFiles.Count; i++)
                {
                    try { if (File.Exists(partFiles[i])) File.Delete(partFiles[i]); } catch { }
                }
                try { if (File.Exists(metadataPath)) File.Delete(metadataPath); } catch { }
                }
                finally
                {
                    if (directFullResponse != null) directFullResponse.Dispose();
                }
            }
            try
            {
                if (Directory.Exists(cache) && Directory.GetFiles(cache, "*.part").Length == 0)
                {
                    Directory.Delete(cache, true);
                }
            }
            catch { }
            return resultSha;
        }

        public static void Discard(string url, string identity, string cacheRoot)
        {
            string effectiveCacheRoot = string.IsNullOrEmpty(cacheRoot) ? Path.Combine(AppPaths.Root, ".download-cache") : cacheRoot;
            string id = identity ?? "";
            string key = FileSafety.Sha256Hex(Encoding.UTF8.GetBytes(url + "\n" + id));
            string cache = Path.Combine(effectiveCacheRoot, key);
            if (!Directory.Exists(cache)) return;
            using (new UpdateLock(cache))
            {
                string[] parts = Directory.GetFiles(cache, "*.part");
                for (int i = 0; i < parts.Length; i++)
                {
                    try { File.Delete(parts[i]); } catch { }
                }
                try
                {
                    string meta = Path.Combine(cache, "metadata.json");
                    if (File.Exists(meta)) File.Delete(meta);
                }
                catch { }
            }
            try { if (Directory.Exists(cache)) Directory.Delete(cache, true); } catch { }
        }
    }
}
