using Zmist.Core.Claude;
using Zmist.Core.Costs;

namespace Zmist.Core.Storage.Records;

/// <summary>What a paid request was for. Groups the cost breakdown (1.0 spec §7.3).</summary>
public enum UsageStep
{
    Transcription,
    CacheWarm,
    QuickAnswer,
    PageSelection,
    DetailedAnswer,
    RollingSummary,
    AfterCallSummary,
    PageDescription,
    FileMap,
}

public static class UsageSteps
{
    public static string Stored(this UsageStep step) => step switch
    {
        UsageStep.Transcription => "transcription",
        UsageStep.CacheWarm => "cache_warm",
        UsageStep.QuickAnswer => "quick_answer",
        UsageStep.PageSelection => "page_selection",
        UsageStep.DetailedAnswer => "detailed_answer",
        UsageStep.RollingSummary => "rolling_summary",
        UsageStep.AfterCallSummary => "after_call_summary",
        UsageStep.PageDescription => "page_description",
        UsageStep.FileMap => "file_map",
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };

    public static UsageStep Parse(string stored) => stored switch
    {
        "transcription" => UsageStep.Transcription,
        "cache_warm" => UsageStep.CacheWarm,
        "quick_answer" => UsageStep.QuickAnswer,
        "page_selection" => UsageStep.PageSelection,
        "detailed_answer" => UsageStep.DetailedAnswer,
        "rolling_summary" => UsageStep.RollingSummary,
        "after_call_summary" => UsageStep.AfterCallSummary,
        "page_description" => UsageStep.PageDescription,
        "file_map" => UsageStep.FileMap,
        _ => throw new FormatException($"Unknown usage step '{stored}'."),
    };
}

/// <summary>One row of <c>usage_log</c>: one request and what it cost.</summary>
public sealed record UsageEntry
{
    public long? Id { get; init; }
    public long? ConversationId { get; init; }
    public long? FileId { get; init; }
    public long? MessageId { get; init; }
    public required UsageStep Step { get; init; }
    /// <summary>A Claude model id, or the Soniox model id.</summary>
    public required string Model { get; init; }
    public int InputTokens { get; init; }
    public int CacheWriteFiveMinuteTokens { get; init; }
    public int CacheWriteOneHourTokens { get; init; }
    public int CacheReadTokens { get; init; }
    public int OutputTokens { get; init; }
    public long AudioMilliseconds { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required long DurationMilliseconds { get; init; }
    public required long PriceNanodollars { get; init; }

    public static UsageEntry Create(
        UsageStep step, string model, DateTimeOffset startedAt, long durationMilliseconds, Money price,
        TokenUsage usage = default, long audioMilliseconds = 0, long? conversationId = null, long? fileId = null, long? messageId = null) =>
        new()
        {
            ConversationId = conversationId,
            FileId = fileId,
            MessageId = messageId,
            Step = step,
            Model = model,
            InputTokens = usage.InputTokens,
            CacheWriteFiveMinuteTokens = usage.CacheWrite5mTokens,
            CacheWriteOneHourTokens = usage.CacheWrite1hTokens,
            CacheReadTokens = usage.CacheReadTokens,
            OutputTokens = usage.OutputTokens,
            AudioMilliseconds = audioMilliseconds,
            StartedAt = startedAt,
            DurationMilliseconds = durationMilliseconds,
            PriceNanodollars = price.Nanodollars,
        };

    public TokenUsage Usage => new(InputTokens, CacheWriteFiveMinuteTokens, CacheWriteOneHourTokens, CacheReadTokens, OutputTokens);

    public Money Price => new(PriceNanodollars);
}
