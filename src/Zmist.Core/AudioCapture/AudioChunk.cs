using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.AudioCapture;

/// <summary>A piece of one channel's audio: 16 kHz, mono, signed 16-bit PCM.</summary>
/// <remarks><c>CapturedAt</c> is when the first sample was captured, on the recording's clock.</remarks>
public sealed record AudioChunk(Speaker Channel, short[] Samples, TimeSpan CapturedAt)
{
    public TimeSpan Duration => Durations.Microseconds(Samples.LongLength * 1_000_000 / Budgets.AudioSampleRate);

    public bool Equals(AudioChunk? other) =>
        other is not null && Channel == other.Channel && CapturedAt == other.CapturedAt && Samples.AsSpan().SequenceEqual(other.Samples);

    public override int GetHashCode() => HashCode.Combine(Channel, CapturedAt, Samples.Length);
}

/// <summary>Why a source could not capture.</summary>
public sealed class AudioCaptureException(AudioCaptureFailure failure, string detail)
    : Exception($"{failure}: {detail}")
{
    public AudioCaptureFailure Failure { get; } = failure;
}

public enum AudioCaptureFailure
{
    /// <summary>Windows refused the microphone: the privacy switch is off.</summary>
    PermissionMissing,
    /// <summary>A Windows audio call failed.</summary>
    SystemCallFailed,
    FormatNotSupported,
    /// <summary>There is no device of that kind.</summary>
    NoDevice,
}

/// <summary>
/// One channel of sound: the microphone ("me") or the call audio ("them"). Implementations
/// deliver chunks already converted to 16 kHz mono.
/// </summary>
public interface IAudioSource
{
    Speaker Channel { get; }

    /// <summary>Starts capture. The sequence ends when <see cref="StopAsync"/> is called or the source gives up for good.</summary>
    Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync();
}
