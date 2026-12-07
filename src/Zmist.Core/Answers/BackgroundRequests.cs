using System.Text;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcript;

namespace Zmist.Core.Answers;

/// <summary>Reads a whole answer: its text and what it cost.</summary>
public static class BackgroundRequest
{
    public static async Task<(string Text, TokenUsage Usage)> CollectAsync(ClaudeRequest request, IAnswerProvider provider, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        TokenUsage? usage = null;
        await foreach (var answerEvent in provider.StreamAnswerAsync(request, cancellationToken))
        {
            switch (answerEvent)
            {
                case AnswerEvent.Text piece:
                    text.Append(piece.Piece);
                    break;
                case AnswerEvent.Finished finished:
                    usage = finished.Usage;
                    break;
            }
        }
        return (text.ToString(), usage ?? throw new ClaudeException(new ClaudeError.UsageMissing()));
    }
}

/// <summary>The rolling summary, written by Haiku (1.0 spec §4.6). Background work the spec allows; skipped in «Record only».</summary>
public sealed class HaikuSummaryWriter(IAnswerProvider provider, IUsageRecorder usage, long conversationId) : ISummaryWriter
{
    public async Task<string> WriteSummaryAsync(string previous, IReadOnlyList<StoredMessage> utterances, CancellationToken cancellationToken = default)
    {
        if (utterances.Count == 0)
        {
            return previous;
        }
        var transcript = new ConversationWindow("", utterances).Transcript(utterances[0].StartedAt);
        var request = new ClaudeRequest(RequestPurpose.RollingSummary, ClaudeModel.Haiku, Budgets.RollingSummaryMaxTokens,
            [new ContentBlock.Text(Prompts.SummaryInstruction)],
            [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text(Prompts.SummaryTask(previous, transcript))])]);
        var started = DateTimeOffset.UtcNow;
        var result = await BackgroundRequest.CollectAsync(request, provider, cancellationToken);
        await usage.RecordUsageAsync(UsageModels.Entry(UsageStep.RollingSummary, ClaudeModel.Haiku, result.Usage, started,
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds, conversationId: conversationId), CancellationToken.None);
        return result.Text.Trim();
    }
}

/// <summary>Writes the shared Haiku prefix to the cache when recording starts (1.0 spec §4.1), so the first quick answer reads instead of writing.</summary>
public sealed class CacheWarmer(IAnswerProvider provider, IUsageRecorder usage)
{
    /// <summary>Returns false when the prefix is too small to cache: nothing is sent.</summary>
    public async Task<bool> WarmAsync(AnswerContext context, long conversationId, CancellationToken cancellationToken = default)
    {
        var request = HaikuPromptLayout.WarmRequest(context);
        if (RequestGuard.EstimatedInputTokens(request) < Budgets.HaikuMinimumCacheableTokens)
        {
            return false;
        }
        var started = DateTimeOffset.UtcNow;
        var result = await BackgroundRequest.CollectAsync(request, provider, cancellationToken);
        await usage.RecordUsageAsync(UsageModels.Entry(UsageStep.CacheWarm, ClaudeModel.Haiku, result.Usage, started,
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds, conversationId: conversationId), CancellationToken.None);
        return true;
    }
}
