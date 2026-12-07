namespace Zmist.Core.Storage.Records;

/// <summary>The unit of original content (1.0 spec §1.4 «Glossary»).</summary>
public sealed record Page
{
    public long? Id { get; init; }
    public required long FileId { get; init; }
    public required int Number { get; init; }
    /// <summary>The heading the page sits under, for files with sections.</summary>
    public string Section { get; init; } = "";
    public required string Text { get; init; }
    public bool IsVisual { get; init; }
    /// <summary>Relative to the Zmist data folder.</summary>
    public string? ImagePath { get; init; }
    public string? Description { get; init; }
    public int? WeightTokens { get; init; }
    public bool Enabled { get; init; } = true;

    public PageTag Tag => new(FileId, Number);
}

/// <summary>A ~400-token piece of one page in the search index (1.0 spec §3.7 «Search»).</summary>
public sealed record Chunk
{
    public long? Id { get; init; }
    public required long PageId { get; init; }
    public required int Ordinal { get; init; }
    /// <summary><c>[file · section · p. N]</c></summary>
    public required string Header { get; init; }
    public required string Text { get; init; }
}

/// <summary>The map Haiku wrote for one file (1.0 spec §3.6 «Map»).</summary>
public sealed record FileMap
{
    public required long FileId { get; init; }
    public required string FileLine { get; init; }
    /// <summary>One line per section, newline-separated.</summary>
    public required string SectionLines { get; init; }
    /// <summary>One line per page, newline-separated.</summary>
    public required string PageLines { get; init; }
    public DateTimeOffset WrittenAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum AttachmentKind
{
    Screenshot,
    PastedImage,
}

/// <summary>A screenshot or pasted image of a conversation.</summary>
public sealed record Attachment
{
    public long? Id { get; init; }
    public required long ConversationId { get; init; }
    public required AttachmentKind Kind { get; init; }
    /// <summary>Relative to the Zmist data folder.</summary>
    public required string Path { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
    public DateTimeOffset TakenAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>The one answer this image went into (1.0 spec §4.7 «Screenshots»).</summary>
    public long? UsedByMessageId { get; init; }

    public static string StoredKind(AttachmentKind kind) => kind == AttachmentKind.Screenshot ? "screenshot" : "pasted_image";

    public static AttachmentKind ParseKind(string stored) => stored switch
    {
        "screenshot" => AttachmentKind.Screenshot,
        "pasted_image" => AttachmentKind.PastedImage,
        _ => throw new FormatException($"Unknown attachment kind '{stored}'."),
    };
}
