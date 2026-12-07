using Zmist.Core.Concurrency;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcript;

/// <summary>
/// Writes each utterance the moment it is final (CLAUDE.md «Core guardrails»: a crash loses at
/// most the open utterance). A failed write is reported and the recording goes on.
/// </summary>
public sealed class TranscriptRecorder(IUtteranceStore store, long conversationId, DateTimeOffset recordingStart, Action<Exception> reportFailure)
{
    private readonly SerialExecutor _actor = new();
    private long? _lastRowId;

    public Task RecordAsync(UtteranceAssembler.Output output) => _actor.RunAsync(async () =>
    {
        try
        {
            switch (output)
            {
                case UtteranceAssembler.Output.Insert insert:
                    _lastRowId = await store.InsertUtteranceAsync(Row(insert.Utterance));
                    break;
                case UtteranceAssembler.Output.ExtendLast extend:
                    if (_lastRowId is { } id)
                    {
                        await store.ExtendUtteranceAsync(id, extend.Utterance.Text, recordingStart + extend.Utterance.End);
                    }
                    else
                    {
                        _lastRowId = await store.InsertUtteranceAsync(Row(extend.Utterance));
                    }
                    break;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Any store failure becomes a banner; the recording itself must go on.
            reportFailure(error);
        }
    });

    private StoredMessage Row(FinalUtterance utterance) => new()
    {
        ConversationId = conversationId,
        Kind = MessageKind.Utterance,
        Speaker = utterance.Speaker,
        Text = utterance.Text,
        StartedAt = recordingStart + utterance.Start,
        EndedAt = recordingStart + utterance.End,
    };
}

public sealed class DatabaseUtteranceStore(AppDatabase database) : IUtteranceStore
{
    public async Task<long> InsertUtteranceAsync(StoredMessage message, CancellationToken cancellationToken = default)
    {
        var inserted = await database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, message), cancellationToken);
        return inserted.Id ?? throw new InvalidOperationException("The inserted utterance has no id.");
    }

    public Task ExtendUtteranceAsync(long id, string text, DateTimeOffset endedAt, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx,
            "UPDATE messages SET text = $text, ended_at = $end WHERE id = $id AND kind = 'utterance'",
            ("$text", text), ("$end", DbValues.Date(endedAt)), ("$id", id)), cancellationToken);
}
