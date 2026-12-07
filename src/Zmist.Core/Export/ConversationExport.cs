using System.Globalization;
using Zmist.Core.Json;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Export;

/// <summary>The words exports and copies use for who said a line, in the app's language.</summary>
public sealed record MessageLabels(string Me, string Them, string TypedQuestion, string QuickAnswer, string DetailedAnswer)
{
    public static MessageLabels English { get; } = new("Me", "Them", "Typed question", "Quick answer", "Detailed answer");

    public string For(StoredMessage message, string otherSideLabel) => message.Kind switch
    {
        MessageKind.Utterance => message.Speaker == Speaker.Me ? Me : otherSideLabel,
        MessageKind.TypedQuestion => TypedQuestion,
        MessageKind.QuickAnswer => QuickAnswer,
        _ => DetailedAnswer,
    };

    /// <summary><c>me</c>, <c>them</c>, <c>question</c> or <c>zmist</c> (docs/contracts/json-export.md in the Mac repository).</summary>
    public static string Who(StoredMessage message) => message.Kind switch
    {
        MessageKind.Utterance => message.Speaker == Speaker.Me ? "me" : "them",
        MessageKind.TypedQuestion => "question",
        _ => "zmist",
    };
}

/// <summary>JSON export in the two formats of the Mac's docs/contracts/json-export.md, byte for byte as the Mac writes them.</summary>
public sealed class ConversationExport(AppDatabase database, MessageLabels labels)
{
    public const int Version = 1;

    private sealed record Record(
        Conversation Conversation, Space Space, List<StoredMessage> Messages, List<(Material File, int Pages)> Files,
        List<Attachment> Attachments, List<UsageEntry> Usage, Dictionary<long, string> FileNames);

    public async Task<byte[]> JsonAsync(long conversationId, JsonExportFormat format, CancellationToken cancellationToken = default)
    {
        var record = await ReadAsync(conversationId, cancellationToken);
        var value = format == JsonExportFormat.Simple ? Simple(record) : Full(record);
        return SwiftJsonWriter.WriteUtf8(value, SwiftJsonFormatting.SortedKeys | SwiftJsonFormatting.PrettyPrinted | SwiftJsonFormatting.WithoutEscapingSlashes);
    }

    private Task<Record> ReadAsync(long conversationId, CancellationToken cancellationToken) => database.ReadAsync(db =>
    {
        var conversation = AppDatabase.Query(db, null, "SELECT * FROM conversations WHERE id = $id", RecordRows.ReadConversation, ("$id", conversationId))
            .FirstOrDefault() ?? throw new ConversationNotFoundException(conversationId);
        var space = AppDatabase.Query(db, null, "SELECT * FROM spaces WHERE id = $id", RecordRows.ReadSpace, ("$id", conversation.SpaceId))
            .FirstOrDefault() ?? throw new ConversationNotFoundException(conversationId);
        var files = AppDatabase.Query(db, null, "SELECT * FROM files WHERE conversation_id = $id ORDER BY id", RecordRows.ReadMaterial, ("$id", conversationId));
        var pages = AppDatabase.Query(db, null,
            "SELECT file_id, count(*) AS pages FROM pages WHERE file_id IN (SELECT id FROM files WHERE conversation_id = $id) GROUP BY file_id",
            row => (row.Int64("file_id"), row.Int32("pages")), ("$id", conversationId)).ToDictionary(entry => entry.Item1, entry => entry.Item2);
        var names = AppDatabase.Query(db, null, "SELECT id, name FROM files WHERE conversation_id = $id OR space_id = $space",
            row => (row.Int64("id"), row.Text("name")), ("$id", conversationId), ("$space", conversation.SpaceId)).ToDictionary(entry => entry.Item1, entry => entry.Item2);
        return new Record(
            conversation, space,
            AppDatabase.Query(db, null, "SELECT * FROM messages WHERE conversation_id = $id ORDER BY started_at, id", RecordRows.ReadMessage, ("$id", conversationId)),
            [.. files.Select(file => (file, pages.GetValueOrDefault(file.Id ?? -1)))],
            AppDatabase.Query(db, null, "SELECT * FROM attachments WHERE conversation_id = $id ORDER BY id", RecordRows.ReadAttachment, ("$id", conversationId)),
            AppDatabase.Query(db, null, "SELECT * FROM usage_log WHERE conversation_id = $id ORDER BY started_at, id", RecordRows.ReadUsage, ("$id", conversationId)),
            names);
    }, cancellationToken);

    private JsonValue Simple(Record record) => JsonValue.ObjectOf([.. Header(record, "zmist.conversation.simple"),
        ("messages", JsonValue.ArrayOf(record.Messages.Select(message => JsonValue.ObjectOf(
            ("at", Date(message.StartedAt)),
            ("who", JsonValue.Of(MessageLabels.Who(message))),
            ("label", JsonValue.Of(labels.For(message, record.Space.OtherSideLabel(labels.Them)))),
            ("text", JsonValue.Of(message.Text))))))]);

    private JsonValue Full(Record record)
    {
        var cost = record.Usage.Sum(entry => entry.PriceNanodollars);
        return JsonValue.ObjectOf([.. Header(record, "zmist.conversation.full"),
            ("conversationId", JsonValue.OfNullable(record.Conversation.Id)),
            ("recordOnly", JsonValue.Of(record.Conversation.RecordOnly)),
            ("summary", JsonValue.OfNullable(record.Conversation.AfterCallSummary)),
            ("costNanodollars", JsonValue.Of(cost)),
            ("messages", JsonValue.ArrayOf(record.Messages.Select(message => JsonValue.ObjectOf(
                ("id", JsonValue.OfNullable(message.Id)),
                ("at", Date(message.StartedAt)),
                ("endedAt", Date(message.EndedAt)),
                ("who", JsonValue.Of(MessageLabels.Who(message))),
                ("kind", JsonValue.Of(message.Kind.Stored())),
                ("label", JsonValue.Of(labels.For(message, record.Space.OtherSideLabel(labels.Them)))),
                ("text", JsonValue.Of(message.Text)),
                ("model", JsonValue.OfNullable(message.Model is { } model ? Claude.ClaudeModels.ApiId(model) : null)),
                ("sources", message.Sources is { } tags
                    ? JsonValue.ArrayOf(tags.Select(tag => JsonValue.ObjectOf(
                        ("file", JsonValue.OfNullable(record.FileNames.GetValueOrDefault(tag.FileId))),
                        ("page", JsonValue.Of(tag.PageNumber)))))
                    : JsonValue.Null.Instance),
                ("questionId", JsonValue.OfNullable(message.QuestionMessageId)))))),
            ("files", JsonValue.ArrayOf(record.Files.Select(entry => JsonValue.ObjectOf(
                ("name", JsonValue.Of(entry.File.Name)),
                ("format", JsonValue.Of(entry.File.Format.Stored())),
                ("pages", JsonValue.Of(entry.Pages)),
                ("mode", JsonValue.Of(entry.File.Mode.Stored())))))),
            ("attachments", JsonValue.ArrayOf(record.Attachments.Select(attachment => JsonValue.ObjectOf(
                ("kind", JsonValue.Of(Attachment.StoredKind(attachment.Kind))),
                ("at", Date(attachment.TakenAt)),
                ("usedByMessageId", JsonValue.OfNullable(attachment.UsedByMessageId)))))),
            ("usage", JsonValue.ArrayOf(record.Usage.Select(entry => JsonValue.ObjectOf(
                ("step", JsonValue.Of(entry.Step.Stored())),
                ("model", JsonValue.Of(entry.Model)),
                ("at", Date(entry.StartedAt)),
                ("inputTokens", JsonValue.Of(entry.InputTokens)),
                ("cacheReadTokens", JsonValue.Of(entry.CacheReadTokens)),
                ("cacheWriteTokens", JsonValue.Of(entry.CacheWriteFiveMinuteTokens + entry.CacheWriteOneHourTokens)),
                ("outputTokens", JsonValue.Of(entry.OutputTokens)),
                ("audioMilliseconds", JsonValue.Of(entry.AudioMilliseconds)),
                ("priceNanodollars", JsonValue.Of(entry.PriceNanodollars)))))),
        ]);
    }

    private static (string, JsonValue)[] Header(Record record, string format) =>
    [
        ("format", JsonValue.Of(format)),
        ("version", JsonValue.Of(Version)),
        ("space", JsonValue.Of(record.Space.Name)),
        ("topic", JsonValue.Of(record.Conversation.Topic)),
        ("startedAt", Date(record.Conversation.StartedAt)),
        ("endedAt", record.Conversation.EndedAt is { } ended ? Date(ended) : JsonValue.Null.Instance),
    ];

    /// <summary>ISO 8601, UTC, whole seconds: <c>2026-12-01T09:30:00Z</c>.</summary>
    private static JsonValue Date(DateTimeOffset value) =>
        JsonValue.Of(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
}

/// <summary>Screen 13: "Copy conversation" and "Copy with Zmist's answers".</summary>
public static class ConversationText
{
    /// <summary>One line per message: <c>[09:31] Викладач: text</c>, in time order.</summary>
    public static string Plain(IEnumerable<StoredMessage> messages, string otherSideLabel, bool includeAnswers, MessageLabels labels, TimeZoneInfo zone) =>
        string.Join("\n", messages
            .Where(message => includeAnswers || message.Kind == MessageKind.Utterance)
            .OrderBy(message => message.StartedAt).ThenBy(message => message.Id ?? 0)
            .Select(message => $"[{TimeZoneInfo.ConvertTime(message.StartedAt, zone).ToString("HH:mm", CultureInfo.InvariantCulture)}] {labels.For(message, otherSideLabel)}: {message.Text}"));
}
