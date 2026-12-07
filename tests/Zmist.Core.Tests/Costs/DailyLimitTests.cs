using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Costs;

public class DailyLimitTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Today = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void EightyPercentWarnsAndAHundredAsks()
    {
        var settings = new AppSettings { DailyLimit = Money.FromDollars(5) };
        Assert.Equal(DailyLimitState.Normal, DailyLimit.State(Money.FromDollars(3.99), settings, Today, Zone));
        Assert.Equal(DailyLimitState.Warning, DailyLimit.State(Money.FromDollars(4), settings, Today, Zone));
        Assert.Equal(DailyLimitState.ReachedAsking, DailyLimit.State(Money.FromDollars(5), settings, Today, Zone));
    }

    [Fact]
    public void DoublingLastsUntilMidnight()
    {
        var settings = new AppSettings { DailyLimit = Money.FromDollars(5), DailyLimitDoubledOn = Today };
        Assert.Equal(DailyLimitState.Normal, DailyLimit.State(Money.FromDollars(6), settings, Today, Zone));
        Assert.Equal(DailyLimitState.ReachedAsking, DailyLimit.State(Money.FromDollars(6), settings, Today.AddDays(1), Zone));
    }

    [Fact]
    public void DeclinedMeansSilentTodayOnly()
    {
        var settings = new AppSettings { DailyLimit = Money.FromDollars(5), DailyLimitDeclinedOn = Today };
        var state = DailyLimit.State(Money.FromDollars(5), settings, Today, Zone);
        Assert.Equal(DailyLimitState.ReachedDeclined, state);
        Assert.False(DailyLimit.AllowsAnswers(state));
    }

    [Fact]
    public void SettingsSavedBeforeTheseFieldsStillLoad()
    {
        const string old = """{"hotkeyHands":"both","dailyLimit":{"nanodollars":5000000000},"jsonExportFormat":"simple","keepsHistory":true,"finishedOnboarding":true}""";
        var settings = JsonFileSettingsStore.Decode(old);
        Assert.Null(settings.DailyLimitDoubledOn);
        Assert.True(settings.FinishedOnboarding);
    }

    [Fact]
    public void AMalformedSavedSettingIsAnErrorNotTheDefault()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonFileSettingsStore.Decode("""{"hotkeyHands":"feet"}"""));
    }

    [Fact]
    public void SettingsSurviveASaveAndALoad()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new JsonFileSettingsStore(path);
            var saved = new AppSettings { HotkeyHands = HotkeyHands.Left, DailyLimit = Money.FromDollars(7), DailyLimitDoubledOn = Today, ShareWindowReminderShown = true };
            store.SaveSettings(saved);
            Assert.Equal(saved, store.LoadSettings());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheDayRunsFromLocalMidnightToLocalMidnight()
    {
        var kyiv = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
        var (start, end) = DailyLimit.Today(DateTimeOffset.Parse("2026-12-01T23:30:00Z", System.Globalization.CultureInfo.InvariantCulture), kyiv);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T22:00:00Z", System.Globalization.CultureInfo.InvariantCulture), start);
        Assert.Equal(DateTimeOffset.Parse("2026-12-02T22:00:00Z", System.Globalization.CultureInfo.InvariantCulture), end);
    }
}

public class CostLedgerTests
{
    [Fact]
    public async Task PreparingTheConversationsOwnFileIsInItsCosts()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var conversation = await new DatabaseConversationStore(s.Database).StartConversationAsync(spaceId, "", DateTimeOffset.UtcNow, recordOnly: false);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Вимоги", FixtureFactory.Prose(1)), new MaterialOwner.OfConversation(conversation.Id!.Value)));
        var spaceFile = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Інше", FixtureFactory.Prose(2)), new MaterialOwner.OfSpace(spaceId)));
        var recorder = new DatabaseUsageRecorder(s.Database);
        await recorder.RecordUsageAsync(UsageEntry.Create(UsageStep.FileMap, "m", DateTimeOffset.UtcNow, 1, Money.FromDollars(0.02), fileId: fileId));
        await recorder.RecordUsageAsync(UsageEntry.Create(UsageStep.FileMap, "m", DateTimeOffset.UtcNow, 1, Money.FromDollars(0.5), fileId: spaceFile));
        var breakdown = await new DatabaseCostLedger(s.Database).BreakdownAsync(conversation.Id!.Value);
        Assert.Equal(Money.FromDollars(0.02), breakdown.Row(CostGroup.FilePreparation).Total);
    }

    [Fact]
    public async Task UsageIsGroupedIntoTheFourRowsAndSummedPerDay()
    {
        using var database = AppDatabase.InMemory();
        var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "s", Icon = SpaceIcon.Book });
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var conversation = await new DatabaseConversationStore(database).StartConversationAsync(space.Id!.Value, "", start, recordOnly: false);
        var recorder = new DatabaseUsageRecorder(database);
        (UsageStep Step, Money Price)[] rows =
        [
            (UsageStep.Transcription, Money.FromDollars(0.14)), (UsageStep.QuickAnswer, Money.FromDollars(0.001)),
            (UsageStep.CacheWarm, Money.FromDollars(0.01)), (UsageStep.PageSelection, Money.FromDollars(0.001)),
            (UsageStep.DetailedAnswer, Money.FromDollars(0.08)), (UsageStep.PageDescription, Money.FromDollars(0.0002)),
        ];
        foreach (var (step, price) in rows)
        {
            await recorder.RecordUsageAsync(UsageEntry.Create(step, "m", start, 1, price, conversationId: conversation.Id));
        }
        var ledger = new DatabaseCostLedger(database);
        var breakdown = await ledger.BreakdownAsync(conversation.Id!.Value);
        Assert.Equal(Money.FromDollars(0.011), breakdown.Row(CostGroup.QuickAnswers).Total);
        Assert.Equal(1, breakdown.Row(CostGroup.QuickAnswers).Count);
        Assert.Equal(Money.FromDollars(0.081), breakdown.Row(CostGroup.DetailedAnswers).Total);
        Assert.Equal(1, breakdown.Row(CostGroup.DetailedAnswers).Count);
        Assert.Equal(Money.FromDollars(0.0002), breakdown.Row(CostGroup.FilePreparation).Total);
        Assert.Equal(Money.FromDollars(0.2322), breakdown.Total);
        Assert.Equal(Money.FromDollars(0.2322), await ledger.SpentAsync(start, start.AddSeconds(1)));
        Assert.Equal(Money.Zero, await ledger.SpentAsync(start.AddSeconds(1), start.AddSeconds(2)));
    }
}
