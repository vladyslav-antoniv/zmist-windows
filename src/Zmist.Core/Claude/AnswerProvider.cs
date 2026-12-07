using Zmist.Core.Storage.Records;

namespace Zmist.Core.Claude;

/// <summary>A place in an original page the model cited (<c>search_result_location</c>).</summary>
public sealed record Citation(string Source, string Title, string CitedText);

/// <summary>What streams out of one request.</summary>
public abstract record AnswerEvent
{
    private AnswerEvent()
    {
    }

    public sealed record Text(string Piece) : AnswerEvent;

    public sealed record Cited(Citation Citation) : AnswerEvent;

    /// <summary>The request is over. <c>Content</c> is the assistant turn as the model wrote it, for a tool round.</summary>
    public sealed record Finished(string StopReason, TokenUsage Usage, IReadOnlyList<ContentBlock> Content) : AnswerEvent
    {
        public bool Equals(Finished? other) => other is not null && StopReason == other.StopReason && Usage == other.Usage && Content.SequenceEqual(other.Content);

        public override int GetHashCode() => HashCode.Combine(StopReason, Usage, Content.Count);
    }
}

public abstract record ClaudeError
{
    private ClaudeError()
    {
    }

    public sealed record MissingKey : ClaudeError;

    public sealed record InvalidKey : ClaudeError;

    public sealed record BalanceEmpty : ClaudeError;

    public sealed record SpendCapReached : ClaudeError;

    public sealed record RateLimited : ClaudeError;

    public sealed record Overloaded : ClaudeError;

    public sealed record ServerError(int Status) : ClaudeError;

    public sealed record PermissionDenied(string Message) : ClaudeError;

    public sealed record BadRequest(string Message) : ClaudeError;

    public sealed record Unreachable(string Detail) : ClaudeError;

    /// <summary>The response broke the protocol; the text says where.</summary>
    public sealed record MalformedResponse(string Detail) : ClaudeError;

    /// <summary>The stream ended without a <c>usage</c> block: the cost is unknown.</summary>
    public sealed record UsageMissing : ClaudeError;

    /// <summary>Opus or Sonnet reported a cache write — forbidden by the guardrails.</summary>
    public sealed record CacheWriteOnDetailedModel(int Tokens) : ClaudeError;

    /// <summary>Worth the one automatic retry (1.0 spec §6.3 «Model overloaded»).</summary>
    public bool IsRetryable => this is RateLimited or Overloaded or ServerError or Unreachable;
}

public sealed class ClaudeException(ClaudeError error) : Exception(error.ToString())
{
    public ClaudeError Error { get; } = error;
}

/// <summary>Sends requests to Claude. The app uses <see cref="ClaudeClient"/>; tests a fake.</summary>
public interface IAnswerProvider
{
    IAsyncEnumerable<AnswerEvent> StreamAnswerAsync(ClaudeRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Counts tokens with <c>count_tokens</c> (free). Weights come only from here (1.0 spec §7.3).</summary>
public interface ITokenCounter
{
    Task<int> CountTokensAsync(ClaudeRequest request, CancellationToken cancellationToken = default);
}

public static class ClaudeEndpoints
{
    public static readonly Uri Messages = new("https://api.anthropic.com/v1/messages");
    public static readonly Uri CountTokens = new("https://api.anthropic.com/v1/messages/count_tokens");
    public static readonly Uri Models = new("https://api.anthropic.com/v1/models");
    public const string ApiVersion = "2026-10-21";
}

/// <summary>For a request built from the usage step it pays for.</summary>
public static class UsageModels
{
    public static string StoredModel(this ClaudeModel model) => model.ApiId();

    public static UsageEntry Entry(UsageStep step, ClaudeModel model, TokenUsage usage, DateTimeOffset startedAt, long durationMilliseconds,
        long? conversationId = null, long? fileId = null, long? messageId = null) =>
        UsageEntry.Create(step, model.ApiId(), startedAt, durationMilliseconds, Costs.Pricing.PriceOf(usage, model), usage,
            conversationId: conversationId, fileId: fileId, messageId: messageId);
}
