namespace Zmist.Core.Concurrency;

/// <summary>
/// Runs work one piece at a time, like a Swift actor: an object's state is touched by one
/// caller at a time, yet an <c>await</c> inside lets the next piece of work in (reentrant).
/// Work started here continues here after each <c>await</c>, because the exclusive scheduler is
/// the current one; code inside must therefore never use <c>ConfigureAwait(false)</c>.
/// </summary>
public sealed class SerialExecutor
{
    private readonly TaskScheduler _scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    public Task RunAsync(Func<Task> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler).Unwrap();

    public Task<T> RunAsync<T>(Func<Task<T>> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler).Unwrap();

    public Task<T> Run<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler);

    public Task Run(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler);
}
