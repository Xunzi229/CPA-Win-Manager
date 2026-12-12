using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CpaManager
{
    internal sealed class TaskEventQueue<TEvent> : IDisposable
    {
        private const int BatchSize = 32;
        private const int BudgetMilliseconds = 8;
        private readonly Queue<TEvent> _pending = new Queue<TEvent>();
        private readonly Action<Action> _post;
        private readonly Action<TEvent> _receive;
        private bool _scheduled;
        private bool _disposed;

        public TaskEventQueue(Action<Action> post, Action<TEvent> receive)
        {
            _post = post;
            _receive = receive;
        }

        public void Enqueue(TEvent message)
        {
            lock (_pending)
            {
                if (_disposed) return;
                _pending.Enqueue(message);
                if (_scheduled || _post == null) return;
                _scheduled = true;
            }
            _post(Drain);
        }

        public void Drain()
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            try
            {
                for (int count = 0; count < BatchSize; count++)
                {
                    TEvent message;
                    lock (_pending)
                    {
                        if (_pending.Count == 0) break;
                        message = _pending.Dequeue();
                    }
                    _receive(message);
                    if (elapsed.ElapsedMilliseconds >= BudgetMilliseconds) break;
                }
            }
            finally
            {
                bool repost;
                lock (_pending)
                {
                    repost = _scheduled = _post != null && _pending.Count > 0;
                }
                if (repost) _post(Drain);
            }
        }

        public void Dispose()
        {
            lock (_pending)
            {
                _disposed = true;
                _pending.Clear();
            }
        }
    }
}
