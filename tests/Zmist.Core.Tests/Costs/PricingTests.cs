using Zmist.Core.Claude;
using Zmist.Core.Costs;

namespace Zmist.Core.Tests.Costs;

public class PricingTests
{
    [Fact]
    public void HaikuAtExactlyTheThresholdIsPricedAtTheBaseRate()
    {
        var usage = new TokenUsage(InputTokens: 1_000, CacheReadTokens: Pricing.HaikuLongPromptThreshold - 1_000);
        Assert.Equal(Pricing.HaikuBase, Pricing.RatesFor(ClaudeModel.Haiku, usage.PromptTokens));
    }

    [Fact]
    public void HaikuOneTokenAboveTheThresholdIsPricedFiveTimesHigher()
    {
        var usage = new TokenUsage(InputTokens: 1_001, CacheReadTokens: Pricing.HaikuLongPromptThreshold - 1_000);
        // 1,001 × $0.50/M + 99,000 × $0.05/M
        Assert.Equal(new Money(1_001 * 500 + 99_000 * 50), Pricing.PriceOf(usage, ClaudeModel.Haiku));
    }

    [Fact]
    public void CacheReadsCountTowardTheHaikuThreshold()
    {
        var usage = new TokenUsage(InputTokens: 10, CacheReadTokens: 100_000);
        Assert.Equal(Pricing.HaikuLong, Pricing.RatesFor(ClaudeModel.Haiku, usage.PromptTokens));
    }

    [Fact]
    public void OpusDetailedAnswerPricesEveryUsageField()
    {
        var usage = new TokenUsage(InputTokens: 12_000, CacheWrite5mTokens: 1, CacheWrite1hTokens: 2, CacheReadTokens: 3, OutputTokens: 500);
        const long expected = 12_000L * 4_000 + 1 * 5_000 + 2 * 8_000 + 3 * 200 + 500 * 20_000;
        Assert.Equal(expected, Pricing.PriceOf(usage, ClaudeModel.Opus).Nanodollars);
    }

    [Fact]
    public void SonnetIsHalfTheOpusPriceForTheSameUsage()
    {
        var usage = new TokenUsage(InputTokens: 10_000, OutputTokens: 600);
        Assert.Equal(Pricing.PriceOf(usage, ClaudeModel.Opus).Nanodollars, Pricing.PriceOf(usage, ClaudeModel.Sonnet).Nanodollars * 2);
    }

    [Fact]
    public void OneHourOfOneSonioxStreamCostsTwelveCents()
    {
        Assert.Equal(Money.FromDollars(0.12), Pricing.TranscriptionPrice(3_600_000));
    }

    [Fact]
    public void OneSecondOfSonioxRoundsToTheNearestNanodollar()
    {
        // $0.12 / 3600 = 33,333.33… nanodollars
        Assert.Equal(33_333, Pricing.TranscriptionPrice(1_000).Nanodollars);
    }
}
