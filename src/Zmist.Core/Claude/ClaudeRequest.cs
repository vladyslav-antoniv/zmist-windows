using Zmist.Core.Storage.Records;

namespace Zmist.Core.Claude;

/// <summary>
/// Where a cache breakpoint ends. Only Haiku may carry one (CLAUDE.md «Core guardrails»),
/// always with the 1-hour TTL (1.0 spec §4.5).
/// </summary>
public sealed record CacheBreakpoint
{
    public static CacheBreakpoint OneHour { get; } = new();
}

/// <summary>How sure we are of a block's size in tokens.</summary>
public abstract record TokenWeight
{
    private TokenWeight()
    {
    }

    /// <summary>From <c>count_tokens</c> (file pages, descriptions).</summary>
    public sealed record Counted(int Tokens) : TokenWeight;

    /// <summary>From the text, at <c>Budgets.ConservativeCharactersPerToken</c>.</summary>
    public sealed record Estimated : TokenWeight
    {
        public static Estimated Instance { get; } = new();
    }

    public static TokenWeight Of(int? counted) => counted is { } tokens ? new Counted(tokens) : Estimated.Instance;
}

/// <summary>One block of a request. Mirrors the Messages API content blocks Zmist uses.</summary>
public abstract record ContentBlock
{
    private ContentBlock()
    {
    }

    public sealed record Text(string Value, TokenWeight Weight, CacheBreakpoint? Cache = null) : ContentBlock
    {
        public Text(string value) : this(value, TokenWeight.Estimated.Instance)
        {
        }
    }

    /// <summary>A JPEG, base64 in the request; nothing is uploaded for storage (§4.5).</summary>
    public sealed record Image(byte[] Jpeg, int PixelWidth, int PixelHeight) : ContentBlock
    {
        public bool Equals(Image? other) => other is not null && PixelWidth == other.PixelWidth && PixelHeight == other.PixelHeight && Jpeg.AsSpan().SequenceEqual(other.Jpeg);

        public override int GetHashCode() => HashCode.Combine(PixelWidth, PixelHeight, Jpeg.Length);
    }

    /// <summary>An original page the model may cite (<c>zmist://f1/15</c>).</summary>
    public sealed record SearchResult(string Source, string Title, string Body, TokenWeight Weight) : ContentBlock;

    public sealed record ToolUse(string Id, string Name, string InputJson) : ContentBlock;

    public sealed record ToolResult(string ToolUseId, IReadOnlyList<ContentBlock> Content, bool IsError) : ContentBlock
    {
        public bool Equals(ToolResult? other) => other is not null && ToolUseId == other.ToolUseId && IsError == other.IsError && Content.SequenceEqual(other.Content);

        public override int GetHashCode() => HashCode.Combine(ToolUseId, IsError, Content.Count);
    }

    /// <summary>A thinking block from the model, sent back unchanged in a tool round.</summary>
    public sealed record Thinking(string Value, string Signature) : ContentBlock;

    public CacheBreakpoint? CacheMark => this is Text text ? text.Cache : null;
}

public enum MessageRole
{
    User,
    Assistant,
}

public sealed record ClaudeMessage(MessageRole Role, IReadOnlyList<ContentBlock> Content)
{
    public bool Equals(ClaudeMessage? other) => other is not null && Role == other.Role && Content.SequenceEqual(other.Content);

    public override int GetHashCode() => HashCode.Combine(Role, Content.Count);
}

/// <param name="InputSchemaJson">The JSON schema, already serialized.</param>
public sealed record ToolDefinition(string Name, string Description, string InputSchemaJson);

/// <summary>What the request is for; names the <c>usage_log</c> step and decides the limits.</summary>
public enum RequestPurpose
{
    CacheWarm,
    QuickAnswer,
    PageSelection,
    DetailedAnswer,
    RollingSummary,
    AfterCallSummary,
    PageDescription,
    FileMap,
}

public static class RequestPurposes
{
    public static UsageStep UsageStep(this RequestPurpose purpose) => purpose switch
    {
        RequestPurpose.CacheWarm => Storage.Records.UsageStep.CacheWarm,
        RequestPurpose.QuickAnswer => Storage.Records.UsageStep.QuickAnswer,
        RequestPurpose.PageSelection => Storage.Records.UsageStep.PageSelection,
        RequestPurpose.DetailedAnswer => Storage.Records.UsageStep.DetailedAnswer,
        RequestPurpose.RollingSummary => Storage.Records.UsageStep.RollingSummary,
        RequestPurpose.AfterCallSummary => Storage.Records.UsageStep.AfterCallSummary,
        RequestPurpose.PageDescription => Storage.Records.UsageStep.PageDescription,
        RequestPurpose.FileMap => Storage.Records.UsageStep.FileMap,
        _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
    };
}

/// <summary>A Messages API request as Zmist builds it. Work tools (MCP servers) are not ported yet (docs/decisions/2026-12-07-deferred.md).</summary>
public sealed record ClaudeRequest(
    RequestPurpose Purpose, ClaudeModel Model, int MaxTokens, IReadOnlyList<ContentBlock> System, IReadOnlyList<ClaudeMessage> Messages)
{
    public IReadOnlyList<ToolDefinition> Tools { get; init; } = [];

    public IEnumerable<ContentBlock> AllBlocks => System.Concat(Messages.SelectMany(message => message.Content));

    public bool Equals(ClaudeRequest? other) =>
        other is not null && Purpose == other.Purpose && Model == other.Model && MaxTokens == other.MaxTokens
        && System.SequenceEqual(other.System) && Messages.SequenceEqual(other.Messages) && Tools.SequenceEqual(other.Tools);

    public override int GetHashCode() => HashCode.Combine(Purpose, Model, MaxTokens, System.Count, Messages.Count);
}

/// <summary>A request the guardrails stopped before it left the computer, or that Claude itself declined.</summary>
public abstract record ClaudeRequestRefusal
{
    private ClaudeRequestRefusal()
    {
    }

    /// <summary><c>cache_control</c> on Opus or Sonnet: a cache write there costs 2× input.</summary>
    public sealed record CacheOnDetailedModel : ClaudeRequestRefusal;

    /// <summary>Above <c>Budgets.HaikuMaxInputTokens</c> the Haiku price is 5×.</summary>
    public sealed record HaikuTooLarge(int EstimatedTokens) : ClaudeRequestRefusal;

    public sealed record TooManyBreakpoints(int Count) : ClaudeRequestRefusal;

    /// <summary>Claude itself declined: <c>stop_reason</c> <c>refusal</c>, after the request was sent and billed.</summary>
    public sealed record DeclinedByClaude : ClaudeRequestRefusal;
}

public sealed class ClaudeRequestRefusedException(ClaudeRequestRefusal refusal) : Exception(refusal.ToString())
{
    public ClaudeRequestRefusal Refusal { get; } = refusal;
}
