using System.Globalization;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Tests.Support;

/// <summary>One finished conversation with every kind of row an export carries — the Mac's ExportFixture.</summary>
public static class ExportFixture
{
    public static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-01T09:30:00Z", CultureInfo.InvariantCulture);

    public static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    public static async Task<(AppDatabase Database, long ConversationId)> MakeAsync()
    {
        var database = AppDatabase.InMemory();
        var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "Навчання", Icon = SpaceIcon.Book, OtherSideName = "Викладач" });
        var id = await database.WriteAsync((db, tx) =>
        {
            var conversation = RecordRows.Insert(db, tx, new Conversation
            {
                SpaceId = space.Id!.Value, Topic = "Захист курсового", StartedAt = Start, EndedAt = At(47 * 60),
                AfterCallSummary = "• 6 питань, на всі є відповіді.",
            });
            var conversationId = conversation.Id!.Value;
            var file = RecordRows.Insert(db, tx, Material.Create(new MaterialOwner.OfConversation(conversationId), "Вимоги 2026.pdf", MaterialFormat.Pdf, "h", 1, "files/h.pdf")
                with { Mode = ReadingMode.ReadsInFull, Status = MaterialStatus.Ready });
            for (var number = 1; number <= 6; number++)
            {
                RecordRows.Insert(db, tx, new Page { FileId = file.Id!.Value, Number = number, Text = $"Сторінка {number}" });
            }
            var question = RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = conversationId, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = "А скільки він пропрацює?",
                StartedAt = At(62), EndedAt = At(64),
            });
            RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = conversationId, Kind = MessageKind.Utterance, Speaker = Speaker.Me, Text = "Хвилинку.", StartedAt = At(65), EndedAt = At(66),
            });
            RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = conversationId, Kind = MessageKind.TypedQuestion, Text = "Яка напруга?", StartedAt = At(67), EndedAt = At(67),
            });
            var answer = RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = conversationId, Kind = MessageKind.QuickAnswer, Text = "Близько чотирьох місяців.", StartedAt = At(69), EndedAt = At(70),
                Model = ClaudeModel.Haiku, Sources = [new PageTag(file.Id!.Value, 3)], QuestionMessageId = question.Id,
            });
            RecordRows.Insert(db, tx, new Attachment
            {
                ConversationId = conversationId, Kind = AttachmentKind.Screenshot, Path = "shots/a.jpg", PixelWidth = 10, PixelHeight = 10,
                TakenAt = At(68), UsedByMessageId = answer.Id,
            });
            RecordRows.Insert(db, tx, UsageEntry.Create(UsageStep.QuickAnswer, ClaudeModel.Haiku.ApiId(), At(69), 800, Money.FromDollars(0.000_505),
                new TokenUsage(InputTokens: 900, CacheReadTokens: 40_000, OutputTokens: 30), conversationId: conversationId, messageId: answer.Id));
            return conversationId;
        });
        return (database, id);
    }
}
