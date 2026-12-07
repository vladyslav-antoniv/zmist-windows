using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.ScreenCapture;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcript;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.ScreenCapture;

public class PendingImageTests
{
    [Fact]
    public async Task TheQuickModelGetsA1280PixelCopyAndTheDetailedOneTheOriginal()
    {
        var pending = await PendingImageMaker.MakeAsync(new FakeImageCodec(), FixtureFactory.Image(2_880, 1_800));
        Assert.Equal(2_880, pending.Original.PixelWidth);
        Assert.Equal(Budgets.ImageLongSidePixels, Math.Max(pending.Reduced.PixelWidth, pending.Reduced.PixelHeight));
        Assert.Equal(800, pending.Reduced.PixelHeight);
    }
}

/// <summary>Monitors in Windows virtual-screen pixels: a 2,560×1,600 laptop at 150 % is the primary, at the origin.</summary>
public class ScreenGeometryTests
{
    private static readonly PixelRect Laptop = new(0, 0, 2_560, 1_600);

    [Fact]
    public void AMonitorLeftOfThePrimaryHasNegativeCoordinatesAndIsFound()
    {
        var left = new PixelRect(-1_920, 200, 1_920, 1_080);
        Assert.Equal(1, ScreenGeometry.MonitorUnder(-10, 500, [Laptop, left]));
        Assert.Equal(0, ScreenGeometry.MonitorUnder(0, 500, [Laptop, left]));
    }

    [Fact]
    public void AMonitorAboveThePrimaryIsFound()
    {
        var above = new PixelRect(0, -1_440, 2_560, 1_440);
        Assert.Equal(1, ScreenGeometry.MonitorUnder(100, -1, [Laptop, above]));
    }

    [Fact]
    public void APointOnNoMonitorIsNone() => Assert.Null(ScreenGeometry.MonitorUnder(5_000, 5_000, [Laptop]));

    [Fact]
    public void ARegionAt150PercentBecomesPhysicalPixels()
    {
        Assert.Equal(new PixelRect(150, 75, 300, 150), ScreenGeometry.RegionInPixels(new DipRect(100, 50, 200, 100), 1.5, 2_560, 1_600));
    }

    [Fact]
    public void ARegionDraggedUpAndLeftIsTheSameRegion()
    {
        Assert.Equal(new PixelRect(150, 75, 300, 150), ScreenGeometry.RegionInPixels(new DipRect(300, 150, -200, -100), 1.5, 2_560, 1_600));
    }

    [Fact]
    public void AFractionalEdgeGrowsToAWholePixel()
    {
        Assert.Equal(new PixelRect(1, 1, 2, 2), ScreenGeometry.RegionInPixels(new DipRect(1, 1, 1, 1), 1.25, 100, 100));
    }

    [Fact]
    public void ARegionPastTheEdgeIsCutToTheMonitor()
    {
        var region = ScreenGeometry.RegionInPixels(new DipRect(1_650, 1_000, 200, 200), 1.5, 2_560, 1_600);
        Assert.Equal(2_560, region?.Right);
        Assert.Equal(1_600, region?.Bottom);
    }

    [Fact]
    public void AClickWithoutADragIsNoRegion() => Assert.Null(ScreenGeometry.RegionInPixels(new DipRect(100, 100, 0, 0), 1.5, 2_560, 1_600));
}

public class ScreenshotAnswerTests
{
    private static readonly TokenUsage Usage = new(InputTokens: 1);

    private sealed record Setup(ConversationModel Model, FakeAnswerProvider Provider, MaterialFolders Folders, AppDatabase Database);

    private static async Task<Setup> ModelAsync(params FakeAnswerProvider.Script[] scripts)
    {
        var database = AppDatabase.InMemory();
        var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "s", Icon = SpaceIcon.Book });
        var store = new DatabaseConversationStore(database);
        var conversation = await store.StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
        var provider = new FakeAnswerProvider(scripts);
        var model = new ConversationModel(conversation, store, "Them")
        {
            Answers = new AnswerCoordinator(conversation, new AnswerDependencies(provider, store, new DatabaseUsageRecorder(database),
                new DatabaseCostLedger(database), new InMemorySettingsStore(), _ => Task.FromResult(new AnswerContext(space)))),
        };
        return new Setup(model, provider, new MaterialFolders(FixtureFactory.Folder()), database);
    }

    private static async Task AttachAsync(Setup s, int width = 800, int height = 600) =>
        await s.Model.AttachImageAsync(await PendingImageMaker.MakeAsync(new FakeImageCodec(), FixtureFactory.Image(width, height)), AttachmentKind.Screenshot, s.Folders);

    private static int[] ImageCounts(FakeAnswerProvider provider) => [.. provider.Requests.Select(request => request.AllBlocks.Count(block => block is ContentBlock.Image))];

    private static bool MentionsEarlierScreenshot(ClaudeRequest request) =>
        request.AllBlocks.OfType<ContentBlock.Text>().Any(text => text.Value == Prompts.EarlierScreenshot);

    [Fact]
    public async Task AScreenshotGoesIntoOneAnswerAndLaterOnesGetAMention()
    {
        var s = await ModelAsync(new FakeAnswerProvider.Script.Answer("Схема.", Usage), new FakeAnswerProvider.Script.Answer("Ще.", Usage));
        await AttachAsync(s, 2_000, 1_000);
        Assert.NotNull(s.Model.PendingImage);
        await s.Model.AskTypedAsync(AnswerKind.Quick, "Що на слайді?", DateTimeOffset.UtcNow);
        await WaitUntil(() => s.Model.Answers?.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        Assert.Null(s.Model.PendingImage);
        await s.Model.AskTypedAsync(AnswerKind.Quick, "А далі?", DateTimeOffset.UtcNow);
        await WaitUntil(() => s.Model.Answers?.Cards is { Count: 2 } cards && cards[1].State == AnswerState.Finished);
        Assert.Equal([1, 0], ImageCounts(s.Provider));
        Assert.True(MentionsEarlierScreenshot(s.Provider.Requests[1]));
        Assert.Equal(Budgets.ImageLongSidePixels, s.Provider.Requests[0].AllBlocks.OfType<ContentBlock.Image>().First().PixelWidth);
        var attachment = await s.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT used_by_message_id, path FROM attachments",
            row => (Used: row.IsDBNull(0) ? (long?)null : row.GetInt64(0), Path: row.GetString(1)))[0]);
        var firstAnswer = await s.Database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT id FROM messages WHERE kind = 'quick_answer' ORDER BY id LIMIT 1"));
        Assert.Equal(firstAnswer, attachment.Used);
        Assert.True(File.Exists(s.Folders.FullPath(attachment.Path)));
    }

    [Fact]
    public async Task AKeyWithNothingToAnswerLeavesTheScreenshotWaiting()
    {
        var s = await ModelAsync();
        await AttachAsync(s);
        await s.Model.AskFromHotkeyAsync(AnswerKind.Quick, DateTimeOffset.UtcNow);
        Assert.Equal(new AnswerFailure.NoQuestion(), s.Model.Answers?.Cards.FirstOrDefault()?.Failure);
        Assert.NotNull(s.Model.PendingImage);
        Assert.Empty(s.Provider.Requests);
    }

    [Fact]
    public async Task AFailedAnswerDoesNotCountAsTheScreenshotShown()
    {
        var s = await ModelAsync(new FakeAnswerProvider.Script.Failure(new ClaudeError.Overloaded()), new FakeAnswerProvider.Script.Answer("Так.", Usage));
        await AttachAsync(s);
        await s.Model.AskTypedAsync(AnswerKind.Quick, "Що на слайді?", DateTimeOffset.UtcNow);
        await WaitUntil(() => s.Model.Answers?.Cards.FirstOrDefault()?.State == AnswerState.Failed);
        await s.Model.AskTypedAsync(AnswerKind.Quick, "А далі?", DateTimeOffset.UtcNow);
        await WaitUntil(() => s.Model.Answers?.Cards is { Count: 2 } cards && cards[1].State == AnswerState.Finished);
        Assert.False(MentionsEarlierScreenshot(s.Provider.Requests[1]));
    }

    [Fact]
    public async Task TryAgainSendsTheSameScreenshot()
    {
        var s = await ModelAsync(new FakeAnswerProvider.Script.Failure(new ClaudeError.Overloaded()), new FakeAnswerProvider.Script.Answer("Так.", Usage));
        await AttachAsync(s);
        await s.Model.AskTypedAsync(AnswerKind.Quick, "Що на слайді?", DateTimeOffset.UtcNow);
        await WaitUntil(() => s.Model.Answers?.Cards.FirstOrDefault()?.State == AnswerState.Failed);
        var answers = s.Model.Answers ?? throw new InvalidOperationException("no answers");
        await answers.TryAgainAsync(answers.Cards[0]);
        await WaitUntil(() => answers.Cards is { Count: 2 } cards && cards[1].State == AnswerState.Finished);
        Assert.Equal([1, 1], ImageCounts(s.Provider));
    }
}
