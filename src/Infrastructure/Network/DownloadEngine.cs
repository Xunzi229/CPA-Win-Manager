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
