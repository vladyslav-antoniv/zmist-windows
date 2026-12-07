using Zmist.Core.Claude;

namespace Zmist.Core.Storage.Records;

/// <summary>The five icons of screen 4 «Space settings».</summary>
public enum SpaceIcon
{
    Book,
    Briefcase,
    Chat,
    Star,
    Code,
}

/// <summary>A container of materials and settings (1.0 spec §1.3 «Spaces»).</summary>
public sealed record Space
{
    public long? Id { get; init; }
    public required string Name { get; init; }
    public required SpaceIcon Icon { get; init; }
    public string Description { get; init; } = "";
    public string AboutMe { get; init; } = "";
    public DetailedModel DetailedModel { get; init; } = DetailedModel.Sonnet;
    public bool Pregenerate { get; init; }
    public bool RecordOnlyByDefault { get; init; }
    public bool WorkTools { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>What the chat calls the other side («Викладач»); empty means the default.</summary>
    public string OtherSideName { get; init; } = "";

    /// <summary>The label above the other side's lines in the chat.</summary>
    public string OtherSideLabel(string defaultLabel)
    {
        var name = OtherSideName.Trim();
        return name.Length == 0 ? defaultLabel : name;
    }

    public static string StoredIcon(SpaceIcon icon) => icon.ToString().ToLowerInvariant();

    public static SpaceIcon ParseIcon(string stored) => stored switch
    {
        "book" => SpaceIcon.Book,
        "briefcase" => SpaceIcon.Briefcase,
        "chat" => SpaceIcon.Chat,
        "star" => SpaceIcon.Star,
        "code" => SpaceIcon.Code,
        _ => throw new FormatException($"Unknown space icon '{stored}'."),
    };
}
