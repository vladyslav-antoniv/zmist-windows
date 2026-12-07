using Microsoft.Data.Sqlite;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Tests.Storage;

public class SchemaTests
{
    private static byte[] VectorBlob(float value)
    {
        var values = Enumerable.Repeat(value, Budgets.EmbeddingDimensions).ToArray();
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>The database keeps dates to the millisecond.</summary>
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private sealed record Seeded(Space Space, Conversation Conversation, Material File, Page Page, Chunk Chunk);

    /// <summary>Inserts a space, a conversation and a file with one page and one chunk.</summary>
    private static Seeded Seed(SqliteConnection db, SqliteTransaction tx)
    {
        var space = RecordRows.Insert(db, tx, new Space { Name = "Навчання", Icon = SpaceIcon.Book, Description = "Курсові", AboutMe = "Студент", CreatedAt = Start });
        var conversation = RecordRows.Insert(db, tx, new Conversation { SpaceId = space.Id!.Value, Topic = "Захист", StartedAt = Start });
        var file = RecordRows.Insert(db, tx, Material.Create(new MaterialOwner.OfSpace(space.Id.Value), "Методичка.pdf", MaterialFormat.Pdf, "abc", 10, "files/abc.pdf") with { AddedAt = Start });
        var page = RecordRows.Insert(db, tx, new Page { FileId = file.Id!.Value, Number = 13, Text = "Структурна схема метеостанції" });
        var chunk = RecordRows.Insert(db, tx, new Chunk { PageId = page.Id!.Value, Ordinal = 0, Header = "[Методичка · Апаратна частина · p. 13]", Text = page.Text });
        AppDatabase.Execute(db, tx, "INSERT INTO chunk_vectors(chunk_id, embedding) VALUES ($id, $vector)", ("$id", chunk.Id), ("$vector", VectorBlob(0.5f)));
        return new Seeded(space, conversation, file, page, chunk);
    }

    private static T One<T>(SqliteConnection db, SqliteTransaction tx, string table, long id, Func<SqliteDataReader, T> read, string key = "id") =>
        Assert.Single(AppDatabase.Query(db, tx, $"SELECT * FROM {table} WHERE {key} = $id", read, ("$id", id)));

    private static long Count(SqliteConnection db, SqliteTransaction tx, string sql) => AppDatabase.Scalar<long>(db, tx, sql);

    [Fact]
    public async Task EmptyDatabaseMigratesAndEveryTableRoundTripsARow()
    {
        using var database = AppDatabase.InMemory();
        await database.WriteAsync((db, tx) =>
        {
            var seeded = Seed(db, tx);
            Assert.Equal(seeded.Space, One(db, tx, "spaces", seeded.Space.Id!.Value, RecordRows.ReadSpace));
            Assert.Equal(seeded.Conversation, One(db, tx, "conversations", seeded.Conversation.Id!.Value, RecordRows.ReadConversation));
            Assert.Equal(seeded.File, One(db, tx, "files", seeded.File.Id!.Value, RecordRows.ReadMaterial));
            Assert.Equal(seeded.Page, One(db, tx, "pages", seeded.Page.Id!.Value, RecordRows.ReadPage));
            Assert.Equal(seeded.Chunk, One(db, tx, "chunks", seeded.Chunk.Id!.Value, RecordRows.ReadChunk));

            var message = RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = seeded.Conversation.Id!.Value, Kind = MessageKind.DetailedAnswer, Text = "Відповідь",
                StartedAt = Start, EndedAt = Start, Model = ClaudeModel.Opus, Sources = [new PageTag(seeded.File.Id!.Value, 13)],
            });
            Assert.Equal(message, One(db, tx, "messages", message.Id!.Value, RecordRows.ReadMessage));

            var map = new FileMap
            {
                FileId = seeded.File.Id!.Value, FileLine = "Пояснювальна записка, 38 сторінок",
                SectionLines = "p. 10–15 · Апаратна частина", PageLines = "p. 13 · структурна схема", WrittenAt = Start,
            };
            RecordRows.Insert(db, tx, map);
            Assert.Equal(map, One(db, tx, "maps", seeded.File.Id!.Value, RecordRows.ReadMap, key: "file_id"));

            var attachment = RecordRows.Insert(db, tx, new Attachment
            {
                ConversationId = seeded.Conversation.Id!.Value, Kind = AttachmentKind.Screenshot, Path = "shots/1.png",
                PixelWidth = 2_560, PixelHeight = 1_600, TakenAt = Start, UsedByMessageId = message.Id,
            });
            Assert.Equal(attachment, One(db, tx, "attachments", attachment.Id!.Value, RecordRows.ReadAttachment));

            var usage = RecordRows.Insert(db, tx, UsageEntry.Create(UsageStep.DetailedAnswer, ClaudeModel.Opus.ApiId(), Start, 6_200,
                new Money(44_000_000), new TokenUsage(InputTokens: 9_000, OutputTokens: 400),
                conversationId: seeded.Conversation.Id, messageId: message.Id));
            Assert.Equal(usage, One(db, tx, "usage_log", usage.Id!.Value, RecordRows.ReadUsage));

            Assert.Equal(1, Count(db, tx, "SELECT count(*) FROM chunk_vectors"));
        });
    }

    [Fact]
    public async Task DeletingAFileRemovesItsPagesMapChunksWordIndexAndVectors()
    {
        using var database = AppDatabase.InMemory();
        await database.WriteAsync((db, tx) =>
        {
            var seeded = Seed(db, tx);
            RecordRows.Insert(db, tx, new FileMap { FileId = seeded.File.Id!.Value, FileLine = "f", SectionLines = "s", PageLines = "p" });

            AppDatabase.Execute(db, tx, "DELETE FROM files WHERE id = $id", ("$id", seeded.File.Id));

            Assert.Equal(0, Count(db, tx, "SELECT count(*) FROM pages"));
            Assert.Equal(0, Count(db, tx, "SELECT count(*) FROM maps"));
            Assert.Equal(0, Count(db, tx, "SELECT count(*) FROM chunks"));
            Assert.Equal(0, Count(db, tx, "SELECT count(*) FROM chunk_vectors"));
            Assert.Equal(0, Count(db, tx, "SELECT count(*) FROM chunks_fts WHERE chunks_fts MATCH 'метеостан'"));
        });
    }

    [Fact]
    public async Task TrigramWordIndexFindsAUkrainianStemInsideAnotherCaseForm()
    {
        using var database = AppDatabase.InMemory();
        await database.WriteAsync((db, tx) =>
        {
            Seed(db, tx);
            // The page says «метеостанції»; the question says «метеостанція».
            Assert.Equal(1, Count(db, tx, "SELECT count(*) FROM chunks_fts WHERE chunks_fts MATCH 'метеостанці'"));
        });
    }

    [Fact]
    public async Task AFileCannotBelongToASpaceAndAConversationAtOnce()
    {
        using var database = AppDatabase.InMemory();
        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync((db, tx) =>
        {
            var seeded = Seed(db, tx);
            AppDatabase.Execute(db, tx, """
                INSERT INTO files (space_id, conversation_id, name, format, sha256, byte_count, stored_path, status, added_at)
                VALUES ($space, $conversation, 'x', 'pdf', 'h', 1, 'p', 'processing', CURRENT_TIMESTAMP)
                """, ("$space", seeded.Space.Id), ("$conversation", seeded.Conversation.Id));
        }));
    }

    [Fact]
    public async Task TheSameFileTwiceInOneSpaceIsRejected()
    {
        using var database = AppDatabase.InMemory();
        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync((db, tx) =>
        {
            var seeded = Seed(db, tx);
            RecordRows.Insert(db, tx, seeded.File with { Id = null });
        }));
    }

    [Fact]
    public async Task AnUtteranceWithoutASpeakerIsRejected()
    {
        using var database = AppDatabase.InMemory();
        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync((db, tx) =>
        {
            var seeded = Seed(db, tx);
            RecordRows.Insert(db, tx, new StoredMessage
            {
                ConversationId = seeded.Conversation.Id!.Value, Kind = MessageKind.Utterance, Text = "x",
                StartedAt = DateTimeOffset.UtcNow, EndedAt = DateTimeOffset.UtcNow,
            });
        }));
    }

    [Fact]
    public async Task AFailedWriteLeavesNothingBehind()
    {
        using var database = AppDatabase.InMemory();
        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync((db, tx) =>
        {
            Seed(db, tx);
            AppDatabase.Execute(db, tx, "INSERT INTO spaces (name) VALUES ('no icon')");
        }));
        Assert.Equal(0, await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM spaces")));
    }

    [Fact]
    public async Task OnDiskDatabaseKeepsRowsAcrossReopening()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var path = Path.Combine(folder, "zmist.sqlite");
            using (var database = AppDatabase.OnDisk(path))
            {
                await database.WriteAsync((db, tx) => Seed(db, tx));
            }
            using var reopened = AppDatabase.OnDisk(path);
            Assert.Equal(1, await reopened.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM spaces")));
            Assert.Equal(1, await reopened.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM chunk_vectors")));
            Assert.Equal(4, await reopened.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM grdb_migrations")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}
