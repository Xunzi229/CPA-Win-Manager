using System;
using System.Globalization;
using System.IO;

namespace CpaManager
{
    public sealed class VersionCache
    {
        private readonly object _lock = new object();
        private string _lastSig;
        private string _lastVal;

        public string Read(string target, string executable, Func<string, string> reader)
        {
            string exePath = Path.Combine(target, executable);
            if (!File.Exists(exePath)) return null;
            FileInfo fi = new FileInfo(exePath);
            string resolved = FileSafety.GetFinalPath(exePath).ToLowerInvariant();
            string sig = resolved + "|" + fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + fi.Length.ToString(CultureInfo.InvariantCulture);
            lock (_lock)
            {
                if (_lastSig != sig)
                {
                    string val = reader(target);
                    if (val != null)
                    {
                        _lastSig = sig;
                        _lastVal = val;
                    }
                    return val;
                }
                return _lastVal;
            }
        }
    }
}
