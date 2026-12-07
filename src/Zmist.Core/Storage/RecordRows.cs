using System.Text.Json;
using Microsoft.Data.Sqlite;
using Zmist.Core.Claude;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Storage;

/// <summary>Writes each record type into its table and reads it back.</summary>
public static class RecordRows
{
    public static Space Insert(SqliteConnection db, SqliteTransaction tx, Space space)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO spaces (name, icon, description, about_me, detailed_model, pregenerate, record_only_by_default, work_tools, created_at, other_side_name)
            VALUES ($name, $icon, $description, $aboutMe, $model, $pregenerate, $recordOnly, $workTools, $createdAt, $otherSide)
            """, SpaceParameters(space));
        return space with { Id = LastId(db, tx) };
    }

    public static void Update(SqliteConnection db, SqliteTransaction tx, Space space)
    {
        var id = space.Id ?? throw new ArgumentException("A space without an id cannot be updated.", nameof(space));
        AppDatabase.Execute(db, tx, """
            UPDATE spaces SET name = $name, icon = $icon, description = $description, about_me = $aboutMe, detailed_model = $model,
                pregenerate = $pregenerate, record_only_by_default = $recordOnly, work_tools = $workTools, created_at = $createdAt,
                other_side_name = $otherSide
            WHERE id = $id
            """, [.. SpaceParameters(space), ("$id", id)]);
    }

    private static (string, object?)[] SpaceParameters(Space space) =>
    [
        ("$name", space.Name), ("$icon", Space.StoredIcon(space.Icon)), ("$description", space.Description),
        ("$aboutMe", space.AboutMe), ("$model", space.DetailedModel.StoredValue()), ("$pregenerate", space.Pregenerate),
        ("$recordOnly", space.RecordOnlyByDefault), ("$workTools", space.WorkTools), ("$createdAt", DbValues.Date(space.CreatedAt)),
        ("$otherSide", space.OtherSideName),
    ];

    public static Space ReadSpace(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        Name = row.Text("name"),
        Icon = Space.ParseIcon(row.Text("icon")),
        Description = row.Text("description"),
        AboutMe = row.Text("about_me"),
        DetailedModel = ClaudeModels.ParseDetailedModel(row.Text("detailed_model")),
        Pregenerate = row.Bool("pregenerate"),
        RecordOnlyByDefault = row.Bool("record_only_by_default"),
        WorkTools = row.Bool("work_tools"),
        CreatedAt = row.DateValue("created_at"),
        OtherSideName = row.Text("other_side_name"),
    };

    public static Conversation Insert(SqliteConnection db, SqliteTransaction tx, Conversation conversation)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO conversations (space_id, topic, started_at, ended_at, rolling_summary, summary_covers_until, record_only, after_call_summary)
            VALUES ($space, $topic, $start, $end, $summary, $covers, $recordOnly, $afterCall)
            """,
            ("$space", conversation.SpaceId), ("$topic", conversation.Topic), ("$start", DbValues.Date(conversation.StartedAt)),
            ("$end", DbValues.NullableDate(conversation.EndedAt)), ("$summary", conversation.RollingSummary),
            ("$covers", DbValues.NullableDate(conversation.SummaryCoversUntil)), ("$recordOnly", conversation.RecordOnly),
            ("$afterCall", conversation.AfterCallSummary));
        return conversation with { Id = LastId(db, tx) };
    }

    public static Conversation ReadConversation(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        SpaceId = row.Int64("space_id"),
        Topic = row.Text("topic"),
        StartedAt = row.DateValue("started_at"),
        EndedAt = row.DateOrNull("ended_at"),
        RollingSummary = row.Text("rolling_summary"),
        SummaryCoversUntil = row.DateOrNull("summary_covers_until"),
        RecordOnly = row.Bool("record_only"),
        AfterCallSummary = row.TextOrNull("after_call_summary"),
    };

    public static StoredMessage Insert(SqliteConnection db, SqliteTransaction tx, StoredMessage message)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO messages (conversation_id, kind, speaker, text, started_at, ended_at, model, sources, question_message_id)
            VALUES ($conversation, $kind, $speaker, $text, $start, $end, $model, $sources, $question)
            """,
            ("$conversation", message.ConversationId), ("$kind", message.Kind.Stored()), ("$speaker", message.Speaker?.Stored()),
            ("$text", message.Text), ("$start", DbValues.Date(message.StartedAt)), ("$end", DbValues.Date(message.EndedAt)),
            ("$model", message.Model?.ApiId()), ("$sources", message.Sources is null ? null : SourcesJson(message.Sources)),
            ("$question", message.QuestionMessageId));
        return message with { Id = LastId(db, tx) };
    }

    public static StoredMessage ReadMessage(SqliteDataReader row)
    {
        var model = row.TextOrNull("model");
        var sources = row.TextOrNull("sources");
        var speaker = row.TextOrNull("speaker");
        return new StoredMessage
        {
            Id = row.Int64("id"),
            ConversationId = row.Int64("conversation_id"),
            Kind = MessageValues.ParseKind(row.Text("kind")),
            Speaker = speaker is null ? null : MessageValues.ParseSpeaker(speaker),
            Text = row.Text("text"),
            StartedAt = row.DateValue("started_at"),
            EndedAt = row.DateValue("ended_at"),
            Model = model is null ? null : ClaudeModels.FromApiId(model) ?? throw new FormatException($"Unknown model '{model}'."),
            Sources = sources is null ? null : ParseSources(sources),
            QuestionMessageId = row.Int64OrNull("question_message_id"),
        };
    }

    /// <summary>The Mac stores sources as GRDB's JSON of <c>[PageTag]</c>: <c>[{"fileId":1,"pageNumber":3}]</c>.</summary>
    public static string SourcesJson(IEnumerable<PageTag> tags) =>
        "[" + string.Join(",", tags.Select(tag => $"{{\"fileId\":{tag.FileId},\"pageNumber\":{tag.PageNumber}}}")) + "]";

    public static IReadOnlyList<PageTag> ParseSources(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(item =>
            new PageTag(item.GetProperty("fileId").GetInt64(), item.GetProperty("pageNumber").GetInt32()))];
    }

    public static Material Insert(SqliteConnection db, SqliteTransaction tx, Material file)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO files (space_id, conversation_id, name, format, sha256, byte_count, stored_path, weight_tokens, mode,
                mode_chosen_by_user, status, completed_step, failure, added_at, table_row_count)
            VALUES ($space, $conversation, $name, $format, $sha, $bytes, $path, $weight, $mode, $chosen, $status, $step, $failure, $added, $rows)
            """,
            ("$space", file.SpaceId), ("$conversation", file.ConversationId), ("$name", file.Name), ("$format", file.Format.Stored()),
            ("$sha", file.Sha256), ("$bytes", file.ByteCount), ("$path", file.StoredPath), ("$weight", file.WeightTokens),
            ("$mode", file.Mode.Stored()), ("$chosen", file.ModeChosenByUser), ("$status", file.Status.Stored()),
            ("$step", file.CompletedStep), ("$failure", file.Failure), ("$added", DbValues.Date(file.AddedAt)), ("$rows", file.TableRowCount));
        return file with { Id = LastId(db, tx) };
    }

    public static Material ReadMaterial(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        SpaceId = row.Int64OrNull("space_id"),
        ConversationId = row.Int64OrNull("conversation_id"),
        Name = row.Text("name"),
        Format = MaterialValues.ParseFormat(row.Text("format")),
        Sha256 = row.Text("sha256"),
        ByteCount = row.Int64("byte_count"),
        StoredPath = row.Text("stored_path"),
        WeightTokens = row.Int32OrNull("weight_tokens"),
        Mode = MaterialValues.ParseMode(row.Text("mode")),
        ModeChosenByUser = row.Bool("mode_chosen_by_user"),
        Status = MaterialValues.ParseStatus(row.Text("status")),
        CompletedStep = row.Int32("completed_step"),
        Failure = row.TextOrNull("failure"),
        AddedAt = row.DateValue("added_at"),
        TableRowCount = row.Int32OrNull("table_row_count"),
    };

    public static Page Insert(SqliteConnection db, SqliteTransaction tx, Page page)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO pages (file_id, number, section, text, is_visual, image_path, description, weight_tokens, enabled)
            VALUES ($file, $number, $section, $text, $visual, $image, $description, $weight, $enabled)
            """,
            ("$file", page.FileId), ("$number", page.Number), ("$section", page.Section), ("$text", page.Text),
            ("$visual", page.IsVisual), ("$image", page.ImagePath), ("$description", page.Description),
            ("$weight", page.WeightTokens), ("$enabled", page.Enabled));
        return page with { Id = LastId(db, tx) };
    }

    public static Page ReadPage(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        FileId = row.Int64("file_id"),
        Number = row.Int32("number"),
        Section = row.Text("section"),
        Text = row.Text("text"),
        IsVisual = row.Bool("is_visual"),
        ImagePath = row.TextOrNull("image_path"),
        Description = row.TextOrNull("description"),
        WeightTokens = row.Int32OrNull("weight_tokens"),
        Enabled = row.Bool("enabled"),
    };

    public static Chunk Insert(SqliteConnection db, SqliteTransaction tx, Chunk chunk)
    {
        AppDatabase.Execute(db, tx, "INSERT INTO chunks (page_id, ordinal, header, text) VALUES ($page, $ordinal, $header, $text)",
            ("$page", chunk.PageId), ("$ordinal", chunk.Ordinal), ("$header", chunk.Header), ("$text", chunk.Text));
        return chunk with { Id = LastId(db, tx) };
    }

    public static Chunk ReadChunk(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        PageId = row.Int64("page_id"),
        Ordinal = row.Int32("ordinal"),
        Header = row.Text("header"),
        Text = row.Text("text"),
    };

    public static void Insert(SqliteConnection db, SqliteTransaction tx, FileMap map) =>
        AppDatabase.Execute(db, tx, """
            INSERT INTO maps (file_id, file_line, section_lines, page_lines, written_at)
            VALUES ($file, $fileLine, $sections, $pages, $written)
            """,
            ("$file", map.FileId), ("$fileLine", map.FileLine), ("$sections", map.SectionLines), ("$pages", map.PageLines),
            ("$written", DbValues.Date(map.WrittenAt)));

    public static FileMap ReadMap(SqliteDataReader row) => new()
    {
        FileId = row.Int64("file_id"),
        FileLine = row.Text("file_line"),
        SectionLines = row.Text("section_lines"),
        PageLines = row.Text("page_lines"),
        WrittenAt = row.DateValue("written_at"),
    };

    public static Attachment Insert(SqliteConnection db, SqliteTransaction tx, Attachment attachment)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO attachments (conversation_id, kind, path, pixel_width, pixel_height, taken_at, used_by_message_id)
            VALUES ($conversation, $kind, $path, $width, $height, $taken, $usedBy)
            """,
            ("$conversation", attachment.ConversationId), ("$kind", Attachment.StoredKind(attachment.Kind)), ("$path", attachment.Path),
            ("$width", attachment.PixelWidth), ("$height", attachment.PixelHeight), ("$taken", DbValues.Date(attachment.TakenAt)),
            ("$usedBy", attachment.UsedByMessageId));
        return attachment with { Id = LastId(db, tx) };
    }

    public static Attachment ReadAttachment(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        ConversationId = row.Int64("conversation_id"),
        Kind = Attachment.ParseKind(row.Text("kind")),
        Path = row.Text("path"),
        PixelWidth = row.Int32("pixel_width"),
        PixelHeight = row.Int32("pixel_height"),
        TakenAt = row.DateValue("taken_at"),
        UsedByMessageId = row.Int64OrNull("used_by_message_id"),
    };

    public static UsageEntry Insert(SqliteConnection db, SqliteTransaction tx, UsageEntry entry)
    {
        AppDatabase.Execute(db, tx, """
            INSERT INTO usage_log (conversation_id, file_id, message_id, step, model, input_tokens, cache_write_five_minute_tokens,
                cache_write_one_hour_tokens, cache_read_tokens, output_tokens, audio_milliseconds, started_at, duration_milliseconds, price_nanodollars)
            VALUES ($conversation, $file, $message, $step, $model, $input, $write5, $write1h, $read, $output, $audio, $start, $duration, $price)
            """,
            ("$conversation", entry.ConversationId), ("$file", entry.FileId), ("$message", entry.MessageId), ("$step", entry.Step.Stored()),
            ("$model", entry.Model), ("$input", entry.InputTokens), ("$write5", entry.CacheWriteFiveMinuteTokens),
            ("$write1h", entry.CacheWriteOneHourTokens), ("$read", entry.CacheReadTokens), ("$output", entry.OutputTokens),
            ("$audio", entry.AudioMilliseconds), ("$start", DbValues.Date(entry.StartedAt)), ("$duration", entry.DurationMilliseconds),
            ("$price", entry.PriceNanodollars));
        return entry with { Id = LastId(db, tx) };
    }

    public static UsageEntry ReadUsage(SqliteDataReader row) => new()
    {
        Id = row.Int64("id"),
        ConversationId = row.Int64OrNull("conversation_id"),
        FileId = row.Int64OrNull("file_id"),
        MessageId = row.Int64OrNull("message_id"),
        Step = UsageSteps.Parse(row.Text("step")),
        Model = row.Text("model"),
        InputTokens = row.Int32("input_tokens"),
        CacheWriteFiveMinuteTokens = row.Int32("cache_write_five_minute_tokens"),
        CacheWriteOneHourTokens = row.Int32("cache_write_one_hour_tokens"),
        CacheReadTokens = row.Int32("cache_read_tokens"),
        OutputTokens = row.Int32("output_tokens"),
        AudioMilliseconds = row.Int64("audio_milliseconds"),
        StartedAt = row.DateValue("started_at"),
        DurationMilliseconds = row.Int64("duration_milliseconds"),
        PriceNanodollars = row.Int64("price_nanodollars"),
    };

    private static long LastId(SqliteConnection db, SqliteTransaction tx) =>
        AppDatabase.Scalar<long>(db, tx, "SELECT last_insert_rowid()");
}
