using System.Threading.Channels;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Diagnostics;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.AudioCapture;

/// <summary>Capture from one device, opened in its own format. WASAPI on Windows.</summary>
public interface ICaptureDevice : IAsyncDisposable
{
    CaptureFormat Format { get; }

    /// <summary>Buffers of interleaved frames as they arrive. Throws <see cref="AudioCaptureException"/> when the device fails.</summary>
    IAsyncEnumerable<byte[]> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The default device of one channel: the default microphone, or the default playback device for loopback.</summary>
public interface IDefaultDevice
{
    Speaker Channel { get; }

    /// <exception cref="AudioCaptureException">There is no such device, or Windows refused it.</exception>
    Task<ICaptureDevice> OpenAsync(CancellationToken cancellationToken);

    /// <summary>Windows chose another default device for this channel, or removed it.</summary>
    event EventHandler? Changed;
}

/// <summary>
/// One channel that follows its default device (Windows 1.0 spec §2.1 «A device change mid-call»):
/// when Windows moves the default, or the device fails, capture restarts on the new default. A
/// restart that fails is tried once more after <see cref="Budgets.MicrophoneRestartRetryDelay"/>;
/// then the channel ends, and the recording shows its banner.
/// </summary>
public sealed class DeviceFollowingSource : IAudioSource
{
    private readonly IDefaultDevice _device;
    private readonly ITimeSource _clock;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _moves = new(0);
    private CancellationTokenSource? _running;
    private Task? _pump;

    public DeviceFollowingSource(IDefaultDevice device, ITimeSource clock)
    {
        _device = device;
        _clock = clock;
        _device.Changed += (_, _) => _moves.Release();
    }

    public Speaker Channel => _device.Channel;

    public async Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default)
    {
        ForgetEarlierMoves();
        var first = await _device.OpenAsync(cancellationToken);
        var chunks = System.Threading.Channels.Channel.CreateUnbounded<AudioChunk>();
        var running = new CancellationTokenSource();
        var start = _clock.Now();
        lock (_lock)
        {
            _running = running;
            _pump = Task.Run(() => FollowAsync(first, chunks.Writer, start, running.Token), CancellationToken.None);
        }
        return chunks.Reader.ReadAllAsync(CancellationToken.None);
    }

    /// <summary>A move before «Start» is not a move of this capture.</summary>
    private void ForgetEarlierMoves()
    {
        var pending = _moves.CurrentCount;
        for (var index = 0; index < pending; index++)
        {
            _moves.Wait(0);
        }
    }

    public async Task StopAsync()
    {
        Task? pump;
        lock (_lock)
        {
            _running?.Cancel();
            pump = _pump;
        }
        if (pump is not null)
        {
            await pump;
        }
    }

    private async Task FollowAsync(ICaptureDevice first, ChannelWriter<AudioChunk> chunks, TimeSpan start, CancellationToken stop)
    {
        ICaptureDevice? device = first;
        try
        {
            while (device is not null && !stop.IsCancellationRequested)
            {
                await CaptureUntilMovedAsync(device, chunks, start, stop);
                await device.DisposeAsync();
                device = null;
                if (!stop.IsCancellationRequested)
                {
                    device = await ReopenAsync(stop);
                }
            }
        }
        finally
        {
            if (device is not null)
            {
                await device.DisposeAsync();
            }
            chunks.TryComplete();
        }
    }

    /// <summary>Reads until a stop, a move of the default device, or a failure of this one.</summary>
    private async Task CaptureUntilMovedAsync(ICaptureDevice device, ChannelWriter<AudioChunk> chunks, TimeSpan start, CancellationToken stop)
    {
        using var moved = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var watch = WatchForMoveAsync(moved);
        var converter = new PcmConverter(device.Format);
        try
        {
            await foreach (var buffer in device.ReadAsync(moved.Token))
            {
                var samples = converter.Convert(buffer);
                if (samples.Length == 0)
                {
                    continue;
                }
                var chunk = new AudioChunk(Channel, samples, TimeSpan.Zero);
                var capturedAt = _clock.Now() - start - chunk.Duration;
                chunks.TryWrite(chunk with { CapturedAt = capturedAt > TimeSpan.Zero ? capturedAt : TimeSpan.Zero });
            }
        }
        catch (OperationCanceledException) when (moved.IsCancellationRequested)
        {
        }
        catch (AudioCaptureException error)
        {
            DebugLog.Write($"audio {Channel}: the device failed ({error.Failure}); opening the default again");
        }
        finally
        {
            await moved.CancelAsync();
            await watch;
        }
    }

    private async Task WatchForMoveAsync(CancellationTokenSource moved)
    {
        try
        {
            await _moves.WaitAsync(moved.Token);
            DebugLog.Write($"audio {Channel}: the default device moved");
            await moved.CancelAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// The new default device. A failed try is repeated once after the retry delay; a move during
    /// that wait starts the count again, as the Mac does. Null when it gave up or the source stopped.
    /// </summary>
    private async Task<ICaptureDevice?> ReopenAsync(CancellationToken stop)
    {
        var isRetry = false;
        while (true)
        {
            try
            {
                return await _device.OpenAsync(stop);
            }
            catch (AudioCaptureException error) when (!isRetry)
            {
                DebugLog.Write($"audio {Channel}: restart failed ({error.Failure}); one more try");
            }
            catch (AudioCaptureException error)
            {
                DebugLog.Write($"audio {Channel}: restart failed again ({error.Failure}); the channel stops");
                return null;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return null;
            }
            switch (await WaitBeforeRetryAsync(stop))
            {
                case RetryWait.Stopped:
                    return null;
                case RetryWait.Moved:
                    isRetry = false;
                    break;
                case RetryWait.Slept:
                    isRetry = true;
                    break;
            }
        }
    }

    private enum RetryWait
    {
        Stopped,
        Slept,
        Moved,
    }

    private async Task<RetryWait> WaitBeforeRetryAsync(CancellationToken stop)
    {
        using var early = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var moved = _moves.WaitAsync(early.Token);
        var slept = _clock.SleepAsync(Budgets.MicrophoneRestartRetryDelay, early.Token);
        await Task.WhenAny(moved, slept);
        await early.CancelAsync();
        // Both end now, as done or cancelled; which one is read below, not from an exception.
        await moved.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await slept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (stop.IsCancellationRequested)
        {
            return RetryWait.Stopped;
        }
        return moved.IsCompletedSuccessfully ? RetryWait.Moved : RetryWait.Slept;
    }
}
