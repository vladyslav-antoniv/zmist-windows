using Zmist.Core.Claude;

namespace Zmist.Core.Costs;

/// <summary>
/// Every price Zmist knows, as read on 2026-12-01 (1.0 spec §7.1 «Prices»).
/// No price appears anywhere else in the code.
/// </summary>
public static class Pricing
{
    /// <summary>Per-token rates in nanodollars. $0.10 per million tokens = 100.</summary>
    public readonly record struct TokenRates(long Input, long CacheWrite5m, long CacheWrite1h, long CacheRead, long Output);

    /// <summary>A Haiku prompt above this many tokens (cache reads included) is priced at the long-prompt rate, 5× the base.</summary>
    public const int HaikuLongPromptThreshold = 100_000;

    public static readonly TokenRates HaikuBase = new(Input: 100, CacheWrite5m: 125, CacheWrite1h: 200, CacheRead: 10, Output: 500);
    public static readonly TokenRates HaikuLong = new(Input: 500, CacheWrite5m: 625, CacheWrite1h: 1_000, CacheRead: 50, Output: 2_500);
    public static readonly TokenRates Sonnet = new(Input: 2_000, CacheWrite5m: 2_500, CacheWrite1h: 4_000, CacheRead: 100, Output: 10_000);
    public static readonly TokenRates Opus = new(Input: 4_000, CacheWrite5m: 5_000, CacheWrite1h: 8_000, CacheRead: 200, Output: 20_000);

    /// <summary>Soniox <c>stt-rt-v6</c>, per hour of audio per stream.</summary>
    public static readonly Money SonioxPerStreamHour = new(120_000_000);

    public static TokenRates RatesFor(ClaudeModel model, int promptTokens) => model switch
    {
        ClaudeModel.Haiku => promptTokens > HaikuLongPromptThreshold ? HaikuLong : HaikuBase,
        ClaudeModel.Sonnet => Sonnet,
        ClaudeModel.Opus => Opus,
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    /// <summary>Input and output price per million tokens at the base rate, for display.</summary>
    public static (Money Input, Money Output) PerMillionTokens(ClaudeModel model)
    {
        var rates = RatesFor(model, promptTokens: 0);
        const long million = 1_000_000;
        return (new Money(rates.Input * million), new Money(rates.Output * million));
    }

    public static Money PriceOf(TokenUsage usage, ClaudeModel model)
    {
        var rates = RatesFor(model, usage.PromptTokens);
        var nanodollars = usage.InputTokens * rates.Input
            + usage.CacheWrite5mTokens * rates.CacheWrite5m
            + usage.CacheWrite1hTokens * rates.CacheWrite1h
            + usage.CacheReadTokens * rates.CacheRead
            + usage.OutputTokens * rates.Output;
        return new Money(nanodollars);
    }

    /// <summary>Transcription cost of one stream, rounded to the nearest nanodollar.</summary>
    public static Money TranscriptionPrice(long streamMilliseconds)
    {
        const long millisecondsPerHour = 3_600_000;
        var numerator = SonioxPerStreamHour.Nanodollars * streamMilliseconds;
        return new Money((numerator + millisecondsPerHour / 2) / millisecondsPerHour);
    }
}
