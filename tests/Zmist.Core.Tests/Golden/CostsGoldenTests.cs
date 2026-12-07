using System.Text.Json.Nodes;
using Zmist.Core.Claude;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Golden;

/// <summary>Every price and every budget is the Mac's number.</summary>
public class CostsGoldenTests
{
    private static JsonObject Rates(Pricing.TokenRates rates) => new()
    {
        ["input"] = rates.Input, ["cacheWrite5m"] = rates.CacheWrite5m, ["cacheWrite1h"] = rates.CacheWrite1h,
        ["cacheRead"] = rates.CacheRead, ["output"] = rates.Output,
    };

    [Fact]
    public void RatesAndThresholdsAreTheMacs()
    {
        var mac = GoldenFiles.Json("pricing.json");
        Assert.Equal(Pricing.HaikuLongPromptThreshold, mac["haikuLongPromptThreshold"]!.GetValue<long>());
        Assert.True(JsonNode.DeepEquals(mac["haikuBase"], Rates(Pricing.HaikuBase)));
        Assert.True(JsonNode.DeepEquals(mac["haikuLong"], Rates(Pricing.HaikuLong)));
        Assert.True(JsonNode.DeepEquals(mac["sonnet"], Rates(Pricing.Sonnet)));
        Assert.True(JsonNode.DeepEquals(mac["opus"], Rates(Pricing.Opus)));
        Assert.Equal(mac["sonioxPerStreamHourNanodollars"]!.GetValue<long>(), Pricing.SonioxPerStreamHour.Nanodollars);
    }

    [Fact]
    public void EveryPricedUsageCostsWhatTheMacComputed()
    {
        foreach (var row in GoldenFiles.Json("pricing.json")["prices"]!.AsArray())
        {
            var model = ClaudeModels.FromApiId(row!["model"]!.GetValue<string>()) ?? throw new InvalidOperationException("unknown model");
            var usage = new TokenUsage(
                row["inputTokens"]!.GetValue<int>(), row["cacheWrite5mTokens"]!.GetValue<int>(), row["cacheWrite1hTokens"]!.GetValue<int>(),
                row["cacheReadTokens"]!.GetValue<int>(), row["outputTokens"]!.GetValue<int>());
            Assert.Equal(row["priceNanodollars"]!.GetValue<long>(), Pricing.PriceOf(usage, model).Nanodollars);
        }
    }

    [Fact]
    public void TranscriptionRoundsLikeTheMac()
    {
        foreach (var row in GoldenFiles.Json("pricing.json")["transcription"]!.AsArray())
        {
            Assert.Equal(row!["priceNanodollars"]!.GetValue<long>(), Pricing.TranscriptionPrice(row["streamMilliseconds"]!.GetValue<long>()).Nanodollars);
        }
    }

    [Fact]
    public void MoneyIsShownWithTheMacsDigits()
    {
        foreach (var row in GoldenFiles.Json("pricing.json")["formatted"]!.AsArray())
        {
            Assert.Equal(row!["formatted"]!.GetValue<string>(), new Money(row["nanodollars"]!.GetValue<long>()).Formatted);
        }
    }

    private static Dictionary<string, JsonNode> WindowsBudgets()
    {
        static JsonNode Ms(TimeSpan duration) => JsonValue.Create(duration.WholeMilliseconds());
        static JsonNode N(long value) => JsonValue.Create(value);
        static JsonNode D(double value) => JsonValue.Create(value);
        return new Dictionary<string, JsonNode>
        {
            ["readsInFullTokens"] = N(Budgets.ReadsInFullTokens),
            ["haikuMaxInputTokens"] = N(Budgets.HaikuMaxInputTokens),
            ["haikuCacheTTLMs"] = Ms(Budgets.HaikuCacheTtl),
            ["quickAnswerMaxTokens"] = N(Budgets.QuickAnswerMaxTokens),
            ["pageSelectionMaxTokens"] = N(Budgets.PageSelectionMaxTokens),
            ["detailedAnswerMaxTokensHaiku"] = N(Budgets.DetailedAnswerMaxTokens(ClaudeModel.Haiku)),
            ["detailedAnswerMaxTokensSonnet"] = N(Budgets.DetailedAnswerMaxTokens(ClaudeModel.Sonnet)),
            ["detailedAnswerMaxTokensOpus"] = N(Budgets.DetailedAnswerMaxTokens(ClaudeModel.Opus)),
            ["questionMinimumWords"] = N(Budgets.QuestionMinimumWords),
            ["retrievalLines"] = N(Budgets.RetrievalLines),
            ["questionLookBackMs"] = Ms(Budgets.QuestionLookBack),
            ["quickConversationWindowMs"] = Ms(Budgets.QuickConversationWindow),
            ["detailedConversationWindowMs"] = Ms(Budgets.DetailedConversationWindow),
            ["rollingSummaryIntervalMs"] = Ms(Budgets.RollingSummaryInterval),
            ["summaryCheckIntervalMs"] = Ms(Budgets.SummaryCheckInterval),
            ["quickSearchPages"] = N(Budgets.QuickSearchPages),
            ["selectionSearchSnippets"] = N(Budgets.SelectionSearchSnippets),
            ["snippetCharacters"] = N(Budgets.SnippetCharacters),
            ["selectionMaxPages"] = N(Budgets.SelectionMaxPages),
            ["safetyNetSearchPages"] = N(Budgets.SafetyNetSearchPages),
            ["detailedPagesTokenCeiling"] = N(Budgets.DetailedPagesTokenCeiling),
            ["widerMaxPages"] = N(Budgets.WiderMaxPages),
            ["neighborPagesAllowance"] = N(Budgets.NeighborPagesAllowance),
            ["detailedToolRounds"] = N(Budgets.DetailedToolRounds),
            ["rollingSummaryMaxTokens"] = N(Budgets.RollingSummaryMaxTokens),
            ["afterCallSummaryMaxTokens"] = N(Budgets.AfterCallSummaryMaxTokens),
            ["afterCallTranscriptMaxCharacters"] = N(Budgets.AfterCallTranscriptMaxCharacters),
            ["haikuMinimumCacheableTokens"] = N(Budgets.HaikuMinimumCacheableTokens),
            ["automaticRetries"] = N(Budgets.AutomaticRetries),
            ["automaticRetryDelayMs"] = Ms(Budgets.AutomaticRetryDelay),
            ["spaceMaxFiles"] = N(Budgets.SpaceMaxFiles),
            ["fileMaxBytes"] = N(Budgets.FileMaxBytes),
            ["spaceTextMaxCharacters"] = N(Budgets.SpaceTextMaxCharacters),
            ["otherSideNameMaxCharacters"] = N(Budgets.OtherSideNameMaxCharacters),
            ["textPartTokens"] = N(Budgets.TextPartTokens),
            ["chunkTokens"] = N(Budgets.ChunkTokens),
            ["mapPartMaxTokens"] = N(Budgets.MapPartMaxTokens),
            ["descriptionParallelRequests"] = N(Budgets.DescriptionParallelRequests),
            ["descriptionMaxTokens"] = N(Budgets.DescriptionMaxTokens),
            ["mapMaxTokensFor0Pages"] = N(Budgets.MapMaxTokens(0)),
            ["mapMaxTokensFor38Pages"] = N(Budgets.MapMaxTokens(38)),
            ["descriptionEstimateInputTokens"] = N(Budgets.DescriptionEstimateInputTokens),
            ["descriptionEstimateOutputTokens"] = N(Budgets.DescriptionEstimateOutputTokens),
            ["pagesPerCountRequest"] = N(Budgets.PagesPerCountRequest),
            ["embeddingBatch"] = N(Budgets.EmbeddingBatch),
            ["preparationConfirmAboveNanodollars"] = N(Budgets.PreparationConfirmAbove.Nanodollars),
            ["visualPageMinTextCharacters"] = N(Budgets.VisualPageMinTextCharacters),
            ["visualPageShapeBoxShare"] = D(Budgets.VisualPageShapeBoxShare),
            ["visualPageRuleMaxThicknessPoints"] = D(Budgets.VisualPageRuleMaxThicknessPoints),
            ["visualPageBorderCoverage"] = D(Budgets.VisualPageBorderCoverage),
            ["visualPageMarginShare"] = D(Budgets.VisualPageMarginShare),
            ["visualPageSmallShapeShare"] = D(Budgets.VisualPageSmallShapeShare),
            ["visualPageSpeckPixels"] = N(Budgets.VisualPageSpeckPixels),
            ["imageLongSidePixels"] = N(Budgets.ImageLongSidePixels),
            ["splitCharactersPerToken"] = N(Budgets.SplitCharactersPerToken),
            ["jpegQuality"] = D(Budgets.JpegQuality),
            ["inkProbeLongSidePixels"] = N(Budgets.InkProbeLongSidePixels),
            ["tableRowsPerPage"] = N(Budgets.TableRowsPerPage),
            ["tableMaxRows"] = N(Budgets.TableMaxRows),
            ["conservativeCharactersPerToken"] = N(Budgets.ConservativeCharactersPerToken),
            ["imagePixelsPerToken"] = N(Budgets.ImagePixelsPerToken),
            ["audioSampleRate"] = N(Budgets.AudioSampleRate),
            ["microphoneVoiceProcessing"] = JsonValue.Create(Budgets.MicrophoneVoiceProcessing),
            ["loudspeakerEchoTailMs"] = Ms(Budgets.LoudspeakerEchoTail),
            ["microphoneRestartRetryDelayMs"] = Ms(Budgets.MicrophoneRestartRetryDelay),
            ["audioArrivalDeadlineMs"] = Ms(Budgets.AudioArrivalDeadline),
            ["debugMeterIntervalMs"] = Ms(Budgets.DebugMeterInterval),
            ["debugLogMaxBytes"] = N(Budgets.DebugLogMaxBytes),
            ["debugLogKeptBytes"] = N(Budgets.DebugLogKeptBytes),
            ["converterEmptyOutputsReported"] = N(Budgets.ConverterEmptyOutputsReported),
            ["sonioxPingIntervalMs"] = Ms(Budgets.SonioxPingInterval),
            ["sonioxReconnectWindowMs"] = Ms(Budgets.SonioxReconnectWindow),
            ["sonioxFinishTimeoutMs"] = Ms(Budgets.SonioxFinishTimeout),
            ["sonioxResendBufferMs"] = Ms(Budgets.SonioxResendBuffer),
            ["sonioxContextMaxCharacters"] = N(Budgets.SonioxContextMaxCharacters),
            ["audioMessageDurationMs"] = Ms(Budgets.AudioMessageDuration),
            ["sonioxStreamRolloverMs"] = Ms(Budgets.SonioxStreamRollover),
            ["sonioxStreamForcedRolloverMs"] = Ms(Budgets.SonioxStreamForcedRollover),
            ["utteranceMergeGapMs"] = Ms(Budgets.UtteranceMergeGap),
            ["otherSideSilenceHintMs"] = Ms(Budgets.OtherSideSilenceHint),
            ["otherSideSilenceCheckIntervalMs"] = Ms(Budgets.OtherSideSilenceCheckInterval),
            ["echoWindowMs"] = Ms(Budgets.EchoWindow),
            ["echoWordOverlap"] = D(Budgets.EchoWordOverlap),
            ["echoMinimumWords"] = N(Budgets.EchoMinimumWords),
            ["gateFrameDurationMs"] = Ms(Budgets.GateFrameDuration),
            ["gateVoiceThresholdDBFS"] = D(Budgets.GateVoiceThresholdDbfs),
            ["gateMinimumVoiceMs"] = Ms(Budgets.GateMinimumVoice),
            ["gatePreRollMs"] = Ms(Budgets.GatePreRoll),
            ["gateHangoverMs"] = Ms(Budgets.GateHangover),
            ["embeddingDimensions"] = N(Budgets.EmbeddingDimensions),
            ["embeddingMaxTokens"] = N(Budgets.EmbeddingMaxTokens),
            ["searchCandidatesPerResult"] = N(Budgets.SearchCandidatesPerResult),
            ["vectorOverfetch"] = N(Budgets.VectorOverfetch),
            ["minimumSearchWordLength"] = N(Budgets.MinimumSearchWordLength),
            ["stemmingMinimumWordLength"] = N(Budgets.StemmingMinimumWordLength),
            ["rankFusionK"] = N(Budgets.RankFusionK),
            ["estimateConversationTokens"] = N(Budgets.EstimateConversationTokens),
            ["evaluationRequiredHitRate"] = D(Budgets.EvaluationRequiredHitRate),
            ["defaultDailyLimitNanodollars"] = N(Budgets.DefaultDailyLimit.Nanodollars),
            ["dailyLimitWarningShare"] = D(Budgets.DailyLimitWarningShare),
        };
    }

    [Fact]
    public void EveryBudgetIsTheMacsNumberAndNoneIsMissing()
    {
        var mac = GoldenFiles.Json("budgets.json").AsObject();
        var windows = WindowsBudgets();
        Assert.Equal(mac.Select(entry => entry.Key).Order(StringComparer.Ordinal), windows.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, value) in mac)
        {
            Assert.True(JsonNode.DeepEquals(value, windows[name]), $"{name}: Mac {value?.ToJsonString()}, Windows {windows[name].ToJsonString()}");
        }
    }
}
