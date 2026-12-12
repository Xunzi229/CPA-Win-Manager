using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CpaManager
{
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

    public sealed class HttpResponseWrapper : IDisposable
    {
        private readonly HttpWebRequest _request;
        private readonly DownloadControl _control;
        public HttpWebResponse Response { get; private set; }
        public Stream Stream { get; private set; }
        public int StatusCode { get; private set; }
        public string FinalUrl { get; private set; }
        public WebHeaderCollection Headers { get { return Response.Headers; } }

        public HttpResponseWrapper(HttpWebResponse response, string finalUrl) : this(response, finalUrl, null, null) { }

        internal HttpResponseWrapper(HttpWebResponse response, string finalUrl, HttpWebRequest request, DownloadControl control)
        {
            Response = response;
            _request = request;
            _control = control;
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
            if (_control != null) _control.RegisterRequest(_request);
        }

        internal int Read(byte[] buffer)
        {
            if (_control != null) _control.CheckCancel();
            int read;
            try { read = Stream.Read(buffer, 0, buffer.Length); }
            catch
            {
                if (_control != null && _control.IsCancelled) _control.CheckCancel();
                throw;
            }
            if (_control != null) _control.CheckCancel();
            return read;
        }

        public void Dispose()
        {
            if (_control != null) _control.UnregisterRequest(_request);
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
            cancel = cancel ?? r.Control;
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
                    if (cancel != null && cancel.IsCancelled)
                    {
                        if (resp != null) resp.Close();
                        cancel.CheckCancel();
                    }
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

                return new HttpResponseWrapper(resp, currentUrl, req, cancel);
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
            if (cancel == null && route != null) cancel = route.Control;
            if (cancel != null) cancel.CheckCancel();
            using (HttpResponseWrapper resp = Open(url, route, userAgent, null, 45000, cancel))
            using (MemoryStream ms = new MemoryStream())
            {
                finalUrl = resp.FinalUrl;
                byte[] buf = new byte[65536];
                int read;
                long total = 0;
                while ((read = resp.Read(buf)) > 0)
                {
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
                        DownloadControl.Delay(300, route == null ? null : route.Control);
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
}
