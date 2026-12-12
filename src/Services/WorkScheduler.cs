using System;
using System.Threading;
using System.Threading.Tasks;

namespace CpaManager
{
    internal sealed class WorkScheduler
    {
        public static readonly WorkScheduler Operations = new WorkScheduler(8);
        public static readonly WorkScheduler Scans = new WorkScheduler(2);

        private readonly TaskFactory _factory;

        internal WorkScheduler(int parallelism)
        {
            var pair = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, parallelism, 1);
            _factory = new TaskFactory(CancellationToken.None,
                TaskCreationOptions.HideScheduler | TaskCreationOptions.DenyChildAttach,
                TaskContinuationOptions.None, pair.ConcurrentScheduler);
        }

        public Task<TResult> Run<TResult>(Func<TResult> work)
        {
            return _factory.StartNew(work);
        }

        public void Run(Action work, Action<OperationFailure> failed, Action finished = null)
        {
            _factory.StartNew(delegate
            {
                try { work(); }
                catch (Exception error) { failed(OperationFailure.FromException(error)); }
                finally { if (finished != null) finished(); }
            });
        }
    }
}
