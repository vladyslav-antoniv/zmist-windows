using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Text;

namespace Zmist.Core.Answers;

public sealed class AfterCallSummaryException(string reason) : Exception(reason)
{
    public static AfterCallSummaryException NothingWasSaid() => new("Nothing was said in this conversation.");

    public static AfterCallSummaryException DailyLimitReached() => new("The daily limit is reached.");
}

/// <summary>
/// Screen 13's summary, written by Haiku only when the user asks: the summary key or the button.
/// Never by itself (guardrail).
/// </summary>
public sealed class AfterCallSummarizer(AnswerEnvironment environment)
{
    /// <summary>Writes, stores and returns the summary.</summary>
    public async Task<string> WriteSummaryAsync(long conversationId, CancellationToken cancellationToken = default)
    {
        var conversation = await environment.Conversations.ConversationAsync(conversationId, cancellationToken);
        var messages = await environment.Conversations.MessagesAsync(conversationId, cancellationToken);
        var spoken = messages.Where(message => message.Kind is MessageKind.Utterance or MessageKind.TypedQuestion).ToList();
        if (spoken.Count == 0)
        {
            throw AfterCallSummaryException.NothingWasSaid();
        }
        var check = await DailyLimit.CheckAsync(environment.Ledger, environment.Settings, environment.Now(), environment.Zone, cancellationToken);
        if (!DailyLimit.AllowsAnswers(check.State))
        {
            throw AfterCallSummaryException.DailyLimitReached();
        }
        var tail = NewestPart(spoken, Budgets.AfterCallTranscriptMaxCharacters);
        var transcript = new ConversationWindow("", tail).Transcript(conversation.StartedAt);
        var earlier = tail.Count < spoken.Count ? conversation.RollingSummary : "";
        var request = new ClaudeRequest(RequestPurpose.AfterCallSummary, ClaudeModel.Haiku, Budgets.AfterCallSummaryMaxTokens,
            [new ContentBlock.Text(Prompts.AfterCallSummaryInstruction)],
            [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text(Prompts.AfterCallSummaryTask(earlier, transcript))])]);
        var started = environment.Now();
        var result = await BackgroundRequest.CollectAsync(request, environment.Provider, cancellationToken);
        await environment.Usage.RecordUsageAsync(UsageModels.Entry(UsageStep.AfterCallSummary, ClaudeModel.Haiku, result.Usage, started,
            (long)(environment.Now() - started).TotalMilliseconds, conversationId: conversationId), CancellationToken.None);
        var summary = result.Text.Trim();
        await environment.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx,
            "UPDATE conversations SET after_call_summary = $summary WHERE id = $id", ("$summary", summary), ("$id", conversationId)), CancellationToken.None);
        return summary;
    }

    /// <summary>The newest messages whose text fits, oldest first.</summary>
    public static IReadOnlyList<StoredMessage> NewestPart(IReadOnlyList<StoredMessage> messages, int maxCharacters)
    {
        var used = 0;
        var kept = new List<StoredMessage>();
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            used += Graphemes.Count(messages[index].Text);
            if (used > maxCharacters)
            {
                break;
            }
            kept.Add(messages[index]);
        }
        kept.Reverse();
        return kept;
    }
}
