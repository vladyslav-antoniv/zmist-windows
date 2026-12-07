using System.Diagnostics;

namespace Zmist.Core.Concurrency;

/// <summary>Time for code that waits: the real clock in the app, a manual one in tests.</summary>
public interface ITimeSource
{
    /// <summary>Time since an arbitrary fixed start.</summary>
    TimeSpan Now();

    Task SleepAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class ContinuousTimeSource : ITimeSource
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public TimeSpan Now() => _clock.Elapsed;

    public Task SleepAsync(TimeSpan duration, CancellationToken cancellationToken) => Task.Delay(duration, cancellationToken);
}

public static class Durations
{
    /// <summary>Whole milliseconds, rounded down, as the Mac's <c>Duration.milliseconds</c>.</summary>
    public static long WholeMilliseconds(this TimeSpan duration) => duration.Ticks / TimeSpan.TicksPerMillisecond;

    public static TimeSpan Microseconds(long microseconds) => TimeSpan.FromTicks(microseconds * 10);
}
