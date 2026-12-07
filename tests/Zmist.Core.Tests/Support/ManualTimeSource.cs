using Zmist.Core.Concurrency;

namespace Zmist.Core.Tests.Support;

/// <summary>A clock that moves only when the test says so.</summary>
public sealed class ManualTimeSource : ITimeSource
{
    private sealed record Sleeper(TimeSpan Deadline, TaskCompletionSource Completion, CancellationTokenRegistration Registration);

    private readonly Lock _lock = new();
    private readonly List<Sleeper> _sleepers = [];
    private TimeSpan _current;

    public TimeSpan Now()
    {
        lock (_lock)
        {
            return _current;
        }
    }

    public int SleeperCount
    {
        get
        {
            lock (_lock)
            {
                return _sleepers.Count;
            }
        }
    }

    public Task SleepAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Sleeper? sleeper = null;
        var registration = cancellationToken.Register(() =>
        {
            bool removed;
            lock (_lock)
            {
                removed = sleeper is not null && _sleepers.Remove(sleeper);
            }
            if (removed)
            {
                completion.TrySetCanceled(cancellationToken);
            }
        });
        lock (_lock)
        {
            sleeper = new Sleeper(_current + duration, completion, registration);
            _sleepers.Add(sleeper);
        }
        if (cancellationToken.IsCancellationRequested)
        {
            lock (_lock)
            {
                _sleepers.Remove(sleeper);
            }
            completion.TrySetCanceled(cancellationToken);
        }
        return completion.Task;
    }

    public void Advance(TimeSpan duration)
    {
        List<Sleeper> due;
        lock (_lock)
        {
            _current += duration;
            due = [.. _sleepers.Where(sleeper => sleeper.Deadline <= _current)];
            _sleepers.RemoveAll(sleeper => sleeper.Deadline <= _current);
        }
        foreach (var sleeper in due)
        {
            sleeper.Registration.Dispose();
            sleeper.Completion.TrySetResult();
        }
    }
}

/// <summary>Collects events from any thread.</summary>
public sealed class EventLog<T>
{
    private readonly Lock _lock = new();
    private readonly List<T> _items = [];

    public void Append(T item)
    {
        lock (_lock)
        {
            _items.Add(item);
        }
    }

    public IReadOnlyList<T> All
    {
        get
        {
            lock (_lock)
            {
                return [.. _items];
            }
        }
    }
}

public static class Waiting
{
    /// <summary>Polls until the condition holds or about five seconds pass; the assertion after it reports a miss.</summary>
    public static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 5_000 && !condition(); attempt++)
        {
            await Task.Delay(1);
        }
    }
}
