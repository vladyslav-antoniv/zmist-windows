using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcript;

/// <summary>
/// When the rolling summary is refreshed and what it folds in (1.0 spec §4.6). The summary
/// covers everything older than the quick answer's verbatim window.
/// </summary>
public static class RollingSummarySchedule
{
    public static bool IsDue(DateTimeOffset now, DateTimeOffset? lastRefresh, DateTimeOffset recordingStart) =>
        now - (lastRefresh ?? recordingStart) >= Budgets.RollingSummaryInterval;

    /// <summary>Utterances that left the verbatim window since the last refresh.</summary>
    public static IReadOnlyList<StoredMessage> UtterancesToFold(IEnumerable<StoredMessage> utterances, DateTimeOffset? coveredUntil, DateTimeOffset now)
    {
        var windowStart = now - Budgets.QuickConversationWindow;
        return [.. utterances.Where(utterance =>
            utterance.Kind == MessageKind.Utterance && utterance.EndedAt <= windowStart
            && (coveredUntil is not { } covered || utterance.EndedAt > covered))];
    }
}

/// <summary>Refreshes the summary of one conversation when it is due.</summary>
public sealed class RollingSummarizer(ISummaryWriter writer, AppDatabase database, long conversationId, DateTimeOffset recordingStart)
{
    private readonly SerialExecutor _actor = new();
    private DateTimeOffset? _lastRefresh;
    private bool _isRunning;

    /// <summary>Called on a timer. Does nothing when not due, or while a refresh runs.</summary>
    public Task RefreshIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) => _actor.RunAsync(async () =>
    {
        if (_isRunning || !RollingSummarySchedule.IsDue(now, _lastRefresh, recordingStart))
        {
            return;
        }
        _isRunning = true;
        try
        {
            var (conversation, utterances) = await database.ReadAsync(db =>
            (
                AppDatabase.Query(db, null, "SELECT * FROM conversations WHERE id = $id", RecordRows.ReadConversation, ("$id", conversationId)).FirstOrDefault(),
                AppDatabase.Query(db, null, "SELECT * FROM messages WHERE conversation_id = $id ORDER BY started_at", RecordRows.ReadMessage, ("$id", conversationId))
            ), cancellationToken);
            if (conversation is null)
            {
                return;
            }
            _lastRefresh = now;
            var fold = RollingSummarySchedule.UtterancesToFold(utterances, conversation.SummaryCoversUntil, now);
            if (fold.Count == 0)
            {
                return;
            }
            var coveredUntil = fold[^1].EndedAt;
            var summary = await writer.WriteSummaryAsync(conversation.RollingSummary, fold, cancellationToken);
            await database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx,
                "UPDATE conversations SET rolling_summary = $summary, summary_covers_until = $covers WHERE id = $id",
                ("$summary", summary), ("$covers", DbValues.Date(coveredUntil)), ("$id", conversationId)), cancellationToken);
        }
        finally
        {
            _isRunning = false;
        }
    });
}
