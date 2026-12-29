using System;
using System.Threading;
using System.Threading.Tasks;

namespace Tharga.MongoDB.Internals;

internal static class WaitHandleExtensions
{
    /// <summary>
    /// Waits for <paramref name="handle"/> to be signalled, for at most <paramref name="timeout"/>, without holding a
    /// thread while it waits. True when it was signalled; false on timeout or cancellation (the caller checks its
    /// token). On an auto-reset handle a signal wakes one waiter, as a blocking wait would.
    /// </summary>
    public static Task<bool> WaitOneAsync(this WaitHandle handle, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromResult(false);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // ReSharper disable once PossibleNullReferenceException -- the state is the completion passed on the same call
        var registration = ThreadPool.RegisterWaitForSingleObject(handle, static (state, timedOut) => ((TaskCompletionSource<bool>)state).TrySetResult(!timedOut), completion, timeout, executeOnlyOnce: true);
        var cancellation = cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state).TrySetResult(false), completion);

        _ = completion.Task.ContinueWith(_ =>
        {
            registration.Unregister(null);
            cancellation.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        return completion.Task;
    }
}
