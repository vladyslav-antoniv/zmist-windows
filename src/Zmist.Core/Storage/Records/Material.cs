using Zmist.Core.Costs;

namespace Zmist.Core.Storage.Records;

public enum MaterialFormat
{
    Pdf,
    Docx,
    Pptx,
    Txt,
    Markdown,
    Csv,
    Xlsx,
    Image,
    PastedText,
}

/// <summary>File mode (1.0 spec §3.5 «File modes»).</summary>
public enum ReadingMode
{
    /// <summary>The default: nothing goes into the cache on a guess.</summary>
    Searched,
    ReadsInFull,
}

public enum MaterialStatus
{
    Processing,
    Ready,
    Failed,
}

/// <summary>Who owns a material: a space, or one conversation.</summary>
public abstract record MaterialOwner
{
    private MaterialOwner()
    {
    }

    public sealed record OfSpace(long SpaceId) : MaterialOwner;

    public sealed record OfConversation(long ConversationId) : MaterialOwner;
}

public static class MaterialValues
{
    public static string Stored(this MaterialFormat format) => format switch
    {
        MaterialFormat.PastedText => "pasted_text",
        _ => format.ToString().ToLowerInvariant(),
    };

    public static MaterialFormat ParseFormat(string stored) => stored switch
    {
        "pdf" => MaterialFormat.Pdf,
        "docx" => MaterialFormat.Docx,
        "pptx" => MaterialFormat.Pptx,
        "txt" => MaterialFormat.Txt,
        "markdown" => MaterialFormat.Markdown,
        "csv" => MaterialFormat.Csv,
        "xlsx" => MaterialFormat.Xlsx,
        "image" => MaterialFormat.Image,
        "pasted_text" => MaterialFormat.PastedText,
        _ => throw new FormatException($"Unknown material format '{stored}'."),
    };

    public static string Stored(this ReadingMode mode) => mode == ReadingMode.ReadsInFull ? "reads_in_full" : "searched";

    public static ReadingMode ParseMode(string stored) => stored switch
    {
        "reads_in_full" => ReadingMode.ReadsInFull,
        "searched" => ReadingMode.Searched,
        _ => throw new FormatException($"Unknown file mode '{stored}'."),
    };

    public static string Stored(this MaterialStatus status) => status.ToString().ToLowerInvariant();

    public static MaterialStatus ParseStatus(string stored) => stored switch
    {
        "processing" => MaterialStatus.Processing,
        "ready" => MaterialStatus.Ready,
        "failed" => MaterialStatus.Failed,
        _ => throw new FormatException($"Unknown material status '{stored}'."),
    };
}

/// <summary>A file or a pasted text (a row of <c>files</c>).</summary>
public sealed record Material
{
    public long? Id { get; init; }
    public long? SpaceId { get; init; }
    public long? ConversationId { get; init; }
    public required string Name { get; init; }
    public required MaterialFormat Format { get; init; }
    public required string Sha256 { get; init; }
    public required long ByteCount { get; init; }
    /// <summary>Relative to the Zmist data folder.</summary>
    public required string StoredPath { get; init; }
    /// <summary><c>null</c> until counted with <c>count_tokens</c>.</summary>
    public int? WeightTokens { get; init; }
    public ReadingMode Mode { get; init; } = ReadingMode.Searched;
    public bool ModeChosenByUser { get; init; }
    public MaterialStatus Status { get; init; } = MaterialStatus.Processing;
    /// <summary>The last pipeline step that finished (1.0 spec §3.3 «Pipeline»).</summary>
    public int CompletedStep { get; init; }
    public string? Failure { get; init; }
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>Rows of a CSV or XLSX source, header rows included; <c>null</c> otherwise.</summary>
    public int? TableRowCount { get; init; }

    public static Material Create(MaterialOwner owner, string name, MaterialFormat format, string sha256, long byteCount, string storedPath) =>
        new()
        {
            SpaceId = owner is MaterialOwner.OfSpace space ? space.SpaceId : null,
            ConversationId = owner is MaterialOwner.OfConversation conversation ? conversation.ConversationId : null,
            Name = name,
            Format = format,
            Sha256 = sha256,
            ByteCount = byteCount,
            StoredPath = storedPath,
        };

    /// <summary>The table had more rows than Zmist reads (1.0 spec §3.8).</summary>
    public bool IsTableCut => (TableRowCount ?? 0) > Budgets.TableMaxRows;

    public MaterialOwner? Owner =>
        SpaceId is long space ? new MaterialOwner.OfSpace(space)
        : ConversationId is long conversation ? new MaterialOwner.OfConversation(conversation)
        : null;
}
