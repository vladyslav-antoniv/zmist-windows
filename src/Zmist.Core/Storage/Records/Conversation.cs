namespace Zmist.Core.Storage.Records;

/// <summary>One recorded or typed session inside a space.</summary>
public sealed record Conversation
{
    public long? Id { get; init; }
    public required long SpaceId { get; init; }
    public string Topic { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary><c>null</c> while recording, and after a crash until restored.</summary>
    public DateTimeOffset? EndedAt { get; init; }
    public string RollingSummary { get; init; } = "";
    /// <summary>The last utterance time the rolling summary covers.</summary>
    public DateTimeOffset? SummaryCoversUntil { get; init; }
    /// <summary>Recorded in «Record only» (screen 14 says so).</summary>
    public bool RecordOnly { get; init; }
    /// <summary>Written only on the summary key or the button on screen 13; <c>null</c> until then.</summary>
    public string? AfterCallSummary { get; init; }
}
