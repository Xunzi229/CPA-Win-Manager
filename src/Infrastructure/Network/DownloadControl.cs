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
        internal Action CommitStarted { get; set; }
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
                if (!_isCancelled && !_disposed)
                {
                    _activeRequests.Add(req);
                    return;
                }
            }
            try { req.Abort(); } catch { }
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
                if (_activeRequests.Count == 0) return;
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

        public bool CanPause { get { return CanCancel; } }

        public bool CanCancel
        {
            get { lock (_phaseLock) { return _phase == "running" && !_isCancelled && !_disposed; } }
        }

        public void SetCancelled()
        {
            RequestCancel();
        }

        public bool RequestCancel()
        {
            lock (_phaseLock)
            {
                if (_phase == "committing") return false;
                if (_isCancelled) return true;
                _isCancelled = true;
                _isPaused = false;
                Monitor.PulseAll(_phaseLock);
            }
            AbortActiveRequests();
            return true;
        }

        public void BeginCommit()
        {
            lock (_phaseLock)
            {
                CheckCancel();
                _phase = "committing";
            }
            if (CommitStarted != null) CommitStarted();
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
                _isPaused = false;
                Monitor.PulseAll(_phaseLock);
            }
        }

        public void Pause()
        {
            lock (_phaseLock)
            {
                if (CanPause) _isPaused = true;
            }
        }

        public void Resume()
        {
            lock (_phaseLock)
            {
                _isPaused = false;
                Monitor.PulseAll(_phaseLock);
            }
        }

        public void CheckCancel()
        {
            if (_isPaused)
            {
                lock (_phaseLock)
                {
                    while (_isPaused) Monitor.Wait(_phaseLock);
                }
            }
            if (_isCancelled || _disposed)
            {
                throw new DownloadCancelled("下载已中断，缓存已保留；支持分段的附件可在下次继续下载。");
            }
        }

        internal static void Delay(int milliseconds, DownloadControl control)
        {
            if (control == null)
            {
                Thread.Sleep(milliseconds);
                return;
            }
            lock (control._phaseLock)
            {
                control.CheckCancel();
                Monitor.Wait(control._phaseLock, milliseconds);
                control.CheckCancel();
            }
        }

        public void Dispose()
        {
            lock (_phaseLock)
            {
                if (_disposed) return;
                _disposed = true;
                _isPaused = false;
                Monitor.PulseAll(_phaseLock);
            }
            AbortActiveRequests();
        }
    }
}
