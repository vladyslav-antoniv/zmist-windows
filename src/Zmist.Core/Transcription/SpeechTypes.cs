using Zmist.Core.AudioCapture;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcription;

/// <summary>One recognized word or sub-word.</summary>
/// <remarks><c>Start</c> and <c>End</c> are positions in the channel's audio as captured (gate gaps removed).</remarks>
public sealed record SpeechToken(string Text, TimeSpan Start, TimeSpan End, bool IsFinal);

/// <summary>Names and terms that help the recognizer spell rare words (1.0 spec §2.3).</summary>
public sealed record SpeechContext
{
    public IReadOnlyList<string> Terms { get; init; } = [];
    public string Topic { get; init; } = "";
    public string Description { get; init; } = "";
}

public abstract record SpeechError
{
    private SpeechError()
    {
    }

    public sealed record MissingKey : SpeechError;

    public sealed record InvalidKey : SpeechError;

    public sealed record BalanceEmpty : SpeechError;

    /// <summary>The service refused the request as malformed — a bug on our side.</summary>
    public sealed record Rejected(string Detail) : SpeechError;

    /// <summary>The connection is gone and could not be restored.</summary>
    public sealed record ConnectionLost : SpeechError;

    public sealed record ServiceUnavailable(string Detail) : SpeechError;
}

public sealed class SpeechException(SpeechError error) : Exception(error.ToString())
{
    public SpeechError Error { get; } = error;
}

public abstract record SpeechEvent
{
    private SpeechEvent()
    {
    }

    /// <summary>Words that will not change, then the current guess for what follows.</summary>
    public sealed record Tokens(IReadOnlyList<SpeechToken> Final, IReadOnlyList<SpeechToken> Provisional) : SpeechEvent
    {
        public bool Equals(Tokens? other) =>
            other is not null && Final.SequenceEqual(other.Final) && Provisional.SequenceEqual(other.Provisional);

        public override int GetHashCode() => HashCode.Combine(Final.Count, Provisional.Count);
    }

    /// <summary>The speaker finished a thought: everything final so far is one utterance.</summary>
    public sealed record UtteranceEnded : SpeechEvent
    {
        public static UtteranceEnded Instance { get; } = new();
    }

    /// <summary>The connection dropped; audio is kept and will be resent.</summary>
    public sealed record Reconnecting : SpeechEvent
    {
        public static Reconnecting Instance { get; } = new();
    }

    public sealed record Reconnected : SpeechEvent
    {
        public static Reconnected Instance { get; } = new();
    }

    public sealed record Failed(SpeechError Error) : SpeechEvent;

    /// <summary>Audio older than the resend buffer was dropped during a long outage.</summary>
    public sealed record AudioLost(TimeSpan Duration) : SpeechEvent;

    /// <summary>One service stream closed. Soniox bills the whole time a stream is open, not only the audio sent.</summary>
    public sealed record StreamClosed(TimeSpan BilledDuration) : SpeechEvent;
}

/// <summary>Turns one channel of audio into text. Soniox today; replaceable.</summary>
public interface ISpeechProvider
{
    Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default);
}

public interface ISpeechStream
{
    IAsyncEnumerable<SpeechEvent> Events { get; }

    Task SendAsync(AudioChunk chunk);

    /// <summary>Asks the service to finalize what it heard so far (the gate closed).</summary>
    Task FinalizePendingAsync();

    /// <summary>Ends the stream and waits for the last words.</summary>
    Task FinishAsync();
}
