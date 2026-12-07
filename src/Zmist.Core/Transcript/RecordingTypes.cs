using Zmist.Core.Storage.Records;
using Zmist.Core.Transcription;

namespace Zmist.Core.Transcript;

/// <summary>What the chat hears from a running recording.</summary>
public abstract record RecordingUpdate
{
    private RecordingUpdate()
    {
    }

    public sealed record Live(LiveUtterance? Line, Speaker Channel) : RecordingUpdate;

    /// <summary>A final utterance; <c>ReplacesLast</c> when a neighbor was merged into it.</summary>
    public sealed record Stored(StoredMessage Message, bool ReplacesLast) : RecordingUpdate;

    public sealed record Problem(RecordingProblem Kind) : RecordingUpdate;

    public sealed record ProblemSolved(RecordingProblem Kind) : RecordingUpdate;
}

/// <summary>One banner per problem; the recording goes on (1.0 spec §6.1 screen 11).</summary>
public abstract record RecordingProblem
{
    private RecordingProblem()
    {
    }

    public sealed record TranscriptionReconnecting(Speaker Channel) : RecordingProblem;

    public sealed record Transcription(SpeechError Error) : RecordingProblem;

    public sealed record AudioLost(Speaker Channel) : RecordingProblem;

    public sealed record Storage(string Detail) : RecordingProblem;

    public sealed record AudioCapture(Speaker Channel, string Detail) : RecordingProblem;

    /// <summary>The cache warm-up or the rolling summary failed; answers still work.</summary>
    public sealed record BackgroundRequest(string Detail) : RecordingProblem;

    public sealed record Screenshot(string Detail) : RecordingProblem;

    /// <summary>A material picked before the call could not join it.</summary>
    public sealed record MaterialNotAdded(string Name, string Reason) : RecordingProblem;

    /// <summary>Recording has heard nothing from the other side yet (§6.3).</summary>
    public sealed record OtherSideSilent : RecordingProblem;

    /// <summary>The other side's words come back through the microphone: no headphones (§6.3).</summary>
    public sealed record Echo : RecordingProblem;

    /// <summary>Once, at the first recording: share a window, not the screen (§1.2, §6.3).</summary>
    public sealed record ShareAWindow : RecordingProblem;

    /// <summary>The microphone could not start again after a device change.</summary>
    public sealed record MicrophoneStopped : RecordingProblem;

    /// <summary>The call audio could not start again after a device change (Windows 1.0 spec §2.1).</summary>
    public sealed record CallAudioStopped : RecordingProblem;
}
