namespace Zmist.Core.Claude;

/// <summary>The <c>usage</c> block of one Claude response.</summary>
public readonly record struct TokenUsage(
    int InputTokens = 0,
    int CacheWrite5mTokens = 0,
    int CacheWrite1hTokens = 0,
    int CacheReadTokens = 0,
    int OutputTokens = 0)
{
    public int CacheWriteTokens => CacheWrite5mTokens + CacheWrite1hTokens;

    /// <summary>Everything the model read: the number Anthropic compares against the long-prompt threshold.</summary>
    public int PromptTokens => InputTokens + CacheWriteTokens + CacheReadTokens;
}
