namespace Zmist.Core.Claude;

/// <summary>The Claude models Zmist calls.</summary>
public enum ClaudeModel
{
    Haiku,
    Sonnet,
    Opus,
}

/// <summary>The model a space uses for detailed answers (1.0 spec §1.3 «Spaces»).</summary>
public enum DetailedModel
{
    Opus,
    Sonnet,
}

public static class ClaudeModels
{
    public static IReadOnlyList<ClaudeModel> All { get; } = [ClaudeModel.Haiku, ClaudeModel.Sonnet, ClaudeModel.Opus];

    /// <summary>The API model id.</summary>
    public static string ApiId(this ClaudeModel model) => model switch
    {
        ClaudeModel.Haiku => "claude-haiku-5-5",
        ClaudeModel.Sonnet => "claude-sonnet-5-5",
        ClaudeModel.Opus => "claude-opus-5-5",
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    public static ClaudeModel? FromApiId(string id) => id switch
    {
        "claude-haiku-5-5" => ClaudeModel.Haiku,
        "claude-sonnet-5-5" => ClaudeModel.Sonnet,
        "claude-opus-5-5" => ClaudeModel.Opus,
        _ => null,
    };

    /// <summary>Only Haiku may carry <c>cache_control</c> (CLAUDE.md «Core guardrails»).</summary>
    public static bool AllowsCaching(this ClaudeModel model) => model == ClaudeModel.Haiku;

    public static ClaudeModel ToClaudeModel(this DetailedModel model) => model switch
    {
        DetailedModel.Opus => ClaudeModel.Opus,
        DetailedModel.Sonnet => ClaudeModel.Sonnet,
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    /// <summary>The value stored in <c>spaces.detailed_model</c>.</summary>
    public static string StoredValue(this DetailedModel model) => model == DetailedModel.Opus ? "opus" : "sonnet";

    public static DetailedModel ParseDetailedModel(string stored) => stored switch
    {
        "opus" => DetailedModel.Opus,
        "sonnet" => DetailedModel.Sonnet,
        _ => throw new FormatException($"Unknown detailed model '{stored}'."),
    };
}
