using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Spaces;

public sealed class ConversationNotFoundException(long id) : Exception($"Conversation {id} is not in the database.")
{
    public long ConversationId { get; } = id;
}

public interface IConversationStore
{
    Task<Conversation> StartConversationAsync(long spaceId, string topic, DateTimeOffset start, bool recordOnly, CancellationToken cancellationToken = default);

    Task EndConversationAsync(long id, DateTimeOffset end, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredMessage>> MessagesAsync(long conversationId, CancellationToken cancellationToken = default);

    /// <summary>Inserts a typed question or an answer; returns its id.</summary>
    Task<long> InsertMessageAsync(StoredMessage message, CancellationToken cancellationToken = default);

    /// <summary>Throws <see cref="ConversationNotFoundException"/> when the row is gone.</summary>
    Task<Conversation> ConversationAsync(long id, CancellationToken cancellationToken = default);

    Task<long> InsertAttachmentAsync(Attachment attachment, CancellationToken cancellationToken = default);

    /// <summary>The one answer a screenshot went into (1.0 spec §4.7).</summary>
    Task MarkAttachmentAsync(long id, long usedByMessageId, CancellationToken cancellationToken = default);
}

public sealed class DatabaseConversationStore(AppDatabase database) : IConversationStore
{
    public Task<Conversation> StartConversationAsync(long spaceId, string topic, DateTimeOffset start, bool recordOnly, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => RecordRows.Insert(db, tx,
            new Conversation { SpaceId = spaceId, Topic = topic, StartedAt = start, RecordOnly = recordOnly }), cancellationToken);

    public Task EndConversationAsync(long id, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE conversations SET ended_at = $end WHERE id = $id",
            ("$end", DbValues.Date(end)), ("$id", id)), cancellationToken);

    public async Task<long> InsertMessageAsync(StoredMessage message, CancellationToken cancellationToken = default)
    {
        var inserted = await database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, message), cancellationToken);
        return inserted.Id ?? throw new InvalidOperationException("The inserted message has no id.");
    }

    public async Task<long> InsertAttachmentAsync(Attachment attachment, CancellationToken cancellationToken = default)
    {
        var inserted = await database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, attachment), cancellationToken);
        return inserted.Id ?? throw new InvalidOperationException("The inserted attachment has no id.");
    }

    public Task MarkAttachmentAsync(long id, long usedByMessageId, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE attachments SET used_by_message_id = $message WHERE id = $id",
            ("$message", usedByMessageId), ("$id", id)), cancellationToken);

    public async Task<Conversation> ConversationAsync(long id, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM conversations WHERE id = $id", RecordRows.ReadConversation, ("$id", id))
            .FirstOrDefault(), cancellationToken) ?? throw new ConversationNotFoundException(id);

    public async Task<IReadOnlyList<StoredMessage>> MessagesAsync(long conversationId, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null,
            "SELECT * FROM messages WHERE conversation_id = $id ORDER BY started_at, id", RecordRows.ReadMessage, ("$id", conversationId)),
            cancellationToken);
}
