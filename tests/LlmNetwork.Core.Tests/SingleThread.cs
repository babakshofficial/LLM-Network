using System.Collections.Concurrent;

namespace LlmNetwork.Core.Tests;

/// <summary>
/// Runs a test on one thread whose awaits resume on that same thread, the way the engine runs in both apps (the
/// Windows UI thread, the service's engine thread). Without it, assertions about a check still running would race.
/// </summary>
internal static class SingleThread
{
    public static Task Run(Func<Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            context.Post(async _ =>
            {
                try
                {
                    await body();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                finally
                {
                    context.Complete();
                }
            }, null);
            context.RunUntilComplete();
        }) { IsBackground = true, Name = "engine (test)" };
        thread.Start();
        return done.Task;
    }

    private sealed class QueueContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { _queue.Add((d, state)); }
            catch (InvalidOperationException) { } // The test finished; late continuations are dropped.
        }

        public override SynchronizationContext CreateCopy() => this;

        public void RunUntilComplete()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }

        public void Complete() => _queue.CompleteAdding();

        public void Dispose() => _queue.Dispose();
    }
}
