using System.Collections.Concurrent;

namespace LlmNetwork;

/// <summary>
/// One thread that runs every piece of engine work in order, and resumes awaits on itself. It plays the part the
/// UI thread plays in the Windows app, so the engine never runs on two threads at once.
/// </summary>
internal sealed class EngineThread : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;
    private readonly Action<Exception> _onError;

    public EngineThread(Action<Exception> onError)
    {
        _onError = onError;
        _thread = new Thread(Run) { IsBackground = true, Name = "engine" };
        _thread.Start();
    }

    public bool IsCurrent => Thread.CurrentThread == _thread;

    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _queue.Add((d, state)); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { } // Stopped: late work is dropped.
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (IsCurrent)
        {
            d(state);
            return;
        }
        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(_ =>
        {
            try { d(state); }
            catch (Exception ex) { failure = ex; }
            finally { done.Set(); }
        }, null);
        done.Wait();
        if (failure is not null)
            throw failure;
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Runs <paramref name="work"/> on the engine thread and completes with its result.</summary>
    public Task<T> InvokeAsync<T>(Func<Task<T>> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { result.SetResult(await work()); }
            catch (Exception ex) { result.SetException(ex); }
        }, null);
        return result.Task;
    }

    public Task InvokeAsync(Func<Task> work) => InvokeAsync(async () =>
    {
        await work();
        return true;
    });

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            try { callback(state); }
            catch (Exception ex) { _onError(ex); }
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (!IsCurrent)
            _thread.Join();
        _queue.Dispose();
    }
}
