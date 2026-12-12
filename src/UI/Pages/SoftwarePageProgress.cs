using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace CpaManager
{
    internal sealed class SoftwarePageProgress
    {
        private readonly ProgressBar _bar;
        private readonly Button _pause;
        private readonly Action<string> _status;
        private readonly Action<string> _write;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastDownloadLog = -1.5;

        public SoftwarePageProgress(ProgressBar bar, Button pause, Action<string> status, Action<string> write)
        {
            _bar = bar;
            _pause = pause;
            _status = status;
            _write = write;
        }

        public void TogglePause(DownloadControl control)
        {
            if (control.IsPaused)
            {
                control.Resume();
                _pause.Content = "⏸";
                _status("正在继续下载…");
            }
            else
            {
                control.Pause();
                if (!control.IsPaused) return;
                _pause.Content = "▶";
                _bar.IsIndeterminate = false;
                _status("已暂停下载，点击 ▶ 继续。");
            }
        }

        public void Report(DownloadControl control, double? percent, string text, string prefix = "")
        {
            if (control.IsPaused || control.IsCancelled) return;
            string message = prefix + text;
            _status(message);
            _bar.IsIndeterminate = !percent.HasValue;
            if (percent.HasValue) _bar.Value = percent.Value;
            if (control.Phase == "committing" || percent >= 75.0)
            {
                _pause.Visibility = Visibility.Collapsed;
            }
            else if (message.Contains("正在下载") || message.Contains("下载："))
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (now - _lastDownloadLog < 1.5) return;
                _lastDownloadLog = now;
            }
            _write(message);
        }
    }
}
