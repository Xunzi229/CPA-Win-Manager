using System;
using System.Windows.Threading;

namespace CpaManager
{
    internal sealed class ProfileAutoSave
    {
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };

        public ProfileAutoSave(Func<bool> busy, Action save)
        {
            _timer.Tick += delegate
            {
                if (busy()) return;
                _timer.Stop();
                save();
            };
        }

        public void Schedule()
        {
            _timer.Stop();
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
        }
    }
}
