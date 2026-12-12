using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Threading;

namespace CpaManager
{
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
}
