using System;
using System.IO;

namespace CpaManager
{
    public sealed class UpdateLock : IDisposable
    {
        private FileStream _stream;
        private bool _locked;

        public UpdateLock(string root)
        {
            Directory.CreateDirectory(root);
            string lockPath = Path.Combine(root, "update.lock");
            _stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            try
            {
                if (_stream.Length == 0)
                {
                    _stream.WriteByte((byte)'0');
                    _stream.Flush();
                }
                _stream.Lock(0, 1);
                _locked = true;
            }
            catch (IOException)
            {
                _stream.Dispose();
                _stream = null;
                throw new InvalidOperationException("另一个更新任务正在运行。");
            }
            catch (UnauthorizedAccessException)
            {
                _stream.Dispose();
                _stream = null;
                throw new InvalidOperationException("另一个更新任务正在运行。");
            }
        }

        public void Dispose()
        {
            if (_stream != null)
            {
                try
                {
                    if (_locked) _stream.Unlock(0, 1);
                }
                catch { }
                try { _stream.Dispose(); } catch { }
                _stream = null;
                _locked = false;
            }
        }
    }
}
