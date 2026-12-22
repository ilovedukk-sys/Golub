using System.Collections.Concurrent;

namespace Golub.Tests;

/// <summary>Поток интерфейса: всё, что в нём запущено, выполняется по очереди.</summary>
sealed class UiThread : SynchronizationContext, IDisposable
{
    readonly BlockingCollection<Action> _queue = [];
    readonly Thread _thread;

    public UiThread()
    {
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var action in _queue.GetConsumingEnumerable())
                action();
        });
        _thread.Start();
    }

    public ConcurrentQueue<Exception> Errors { get; } = [];

    public override void Post(SendOrPostCallback callback, object state)
    {
        if (!_queue.IsAddingCompleted) // события могут приходить и после того, как приложение закрылось
            _queue.TryAdd(() => Invoke(callback, state));
    }

    void Invoke(SendOrPostCallback callback, object state)
    {
        try
        {
            callback(state);
        }
        catch (Exception e)
        {
            Errors.Enqueue(e);
        }
    }

    public T Run<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>();
        _queue.Add(() =>
        {
            try
            {
                result.SetResult(action());
            }
            catch (Exception e)
            {
                result.SetException(e);
            }
        });
        return result.Task.GetAwaiter().GetResult();
    }

    public void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join();
    }
}
