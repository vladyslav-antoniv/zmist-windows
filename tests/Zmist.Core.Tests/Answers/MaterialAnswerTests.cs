using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.SearchIndex;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Tests.Support;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Answers;

public class MaterialAnswerTests
{
    private static readonly TokenUsage Usage = new(InputTokens: 500, OutputTokens: 10);
    private static readonly ConversationWindow EmptyWindow = new("", []);

    private sealed record Setup(PipelineSetup Pipeline, Space Space, long ConversationId, List<long> Ids)
    {
        public MaterialAnswers Answers(IAnswerProvider provider) => new(Pipeline.Database, Pipeline.Folders, new HashingEmbedder(), provider, new FakeImageCodec());
    }

    private static async Task<Setup> SetupAsync(params MaterialSource[] sources)
    {
        var pipeline = PipelineHarness.Make();
        var space = await new DatabaseSpaceStore(pipeline.Database).InsertSpaceAsync(new Space { Name = "Навчання", Icon = SpaceIcon.Book });
        var ids = new List<long>();
        foreach (var source in sources)
        {
            ids.Add(PipelineHarness.Added(await pipeline.Pipeline.AddAsync(source, new MaterialOwner.OfSpace(space.Id!.Value))));
        }
        var conversation = await new DatabaseConversationStore(pipeline.Database).StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
        return new Setup(pipeline, space, conversation.Id!.Value, ids);
    }

    private static string Textbook() => string.Join("\n\n", Enumerable.Range(1, 80).Select(index => $"# Розділ {index}\n" + FixtureFactory.Prose(index, 4)));

    [Fact]
    public async Task TheQuickModelReadsTextAndDescriptionsButNeverAnImage()
    {
        var pdf = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1)), new("", FixtureFactory.Drawing.Photo)], FixtureFactory.Folder());
        var s = await SetupAsync(new MaterialSource.FromFile(pdf));
        var context = await s.Answers(new FakeAnswerProvider([])).ContextAsync(s.Space, s.ConversationId);
        Assert.DoesNotContain(HaikuPromptLayout.SystemBlocks(context), block => block is ContentBlock.Image);
        var text = string.Concat(context.ReadsInFull.OfType<ContentBlock.Text>().Select(block => block.Value));
        Assert.Contains($"⟦f{s.Ids[0]}:1⟧", text, StringComparison.Ordinal);
        Assert.Contains("Picture: Скан сторінки 2", text, StringComparison.Ordinal);
        Assert.All(context.ReadsInFull, block => Assert.IsType<TokenWeight.Counted>(((ContentBlock.Text)block).Weight));
        Assert.NotEmpty(context.PageMaps);
    }

    [Fact]
    public async Task WhenEverythingFitsThePageBudgetThereIsNoSelection()
    {
        var provider = new FakeAnswerProvider([]);
        var s = await SetupAsync(new MaterialSource.PastedText("a", FixtureFactory.Prose(1, 4)));
        var pages = await s.Answers(provider).DetailedPagesAsync("Живлення?", EmptyWindow, DateTimeOffset.UtcNow, s.Space, s.ConversationId, null, wider: false);
        Assert.Empty(provider.Requests);
        Assert.Null(pages.SelectionUsage);
        Assert.All(pages.Tags, tag => Assert.Equal(s.Ids[0], tag.FileId));
    }

    [Fact]
    public async Task SelectionPlusSafetyNetNeighborPageAndCeiling()
    {
        var s = await SetupAsync(new MaterialSource.PastedText("Підручник", Textbook()));
        var id = s.Ids[0];
        var scripted = new FakeAnswerProvider([new FakeAnswerProvider.Script.Answer($"f{id}:5,f{id}:40", Usage)]);
        var pages = await s.Answers(scripted).DetailedPagesAsync("Сторінка 70 акумулятор", EmptyWindow, DateTimeOffset.UtcNow, s.Space, s.ConversationId, null, wider: false);
        Assert.Equal(Usage, pages.SelectionUsage);
        Assert.Equal([new PageTag(id, 5), new PageTag(id, 40)], pages.Tags.Take(2));
        Assert.True(pages.Tags.Count > 2, "the safety net adds search pages");
        Assert.True(pages.Blocks.Sum(RequestGuard.TokensOf) <= Budgets.DetailedPagesTokenCeiling);
        Assert.Equal(RequestPurpose.PageSelection, scripted.Requests[0].Purpose);
        Assert.Equal(Budgets.PageSelectionMaxTokens, scripted.Requests[0].MaxTokens);
    }

    private static PageAssembler.Candidate Candidate(int number, string text) => new(new Page { FileId = 1, Number = number, Text = text, WeightTokens = 100 }, "n");

    [Fact]
    public void APageThatStopsMidSentenceBringsTheNextOne()
    {
        var pages = new Dictionary<PageTag, PageAssembler.Candidate>
        {
            [new PageTag(1, 3)] = Candidate(3, "Таблиця 2. Споживання | 12 мА"),
            [new PageTag(1, 4)] = Candidate(4, "| 3 мА |."),
            [new PageTag(1, 9)] = Candidate(9, "Повне речення."),
        };
        var assembled = PageAssembler.Assemble([new PageTag(1, 3), new PageTag(1, 9)], pages, wider: false);
        Assert.Equal([3, 4, 9], assembled.Tags.Select(tag => tag.PageNumber));
    }

    [Fact]
    public void WiderTakesUpToTwentyPages()
    {
        var pages = Enumerable.Range(1, 30).ToDictionary(number => new PageTag(1, number), number => Candidate(number, "Речення."));
        var order = Enumerable.Range(1, 30).Select(number => new PageTag(1, number)).ToList();
        Assert.Equal(Budgets.WiderMaxPages, PageAssembler.Assemble(order, pages, wider: true).Tags.Count);
        Assert.True(PageAssembler.Assemble(order, pages, wider: false).Tags.Count < Budgets.WiderMaxPages);
    }

    [Fact]
    public async Task AVisualPageTravelsWithItsImage()
    {
        var pdf = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1, 2), FixtureFactory.Drawing.Diagram)], FixtureFactory.Folder());
        var s = await SetupAsync(new MaterialSource.FromFile(pdf));
        var pages = await s.Answers(new FakeAnswerProvider([])).DetailedPagesAsync("diagram", EmptyWindow, DateTimeOffset.UtcNow, s.Space, s.ConversationId, null, wider: false);
        Assert.Single(pages.Images);
    }

    [Fact]
    public async Task AMissingPageImageCostsThePageItsPictureNotTheAnswer()
    {
        var pdf = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1, 2), FixtureFactory.Drawing.Diagram)], FixtureFactory.Folder());
        var s = await SetupAsync(new MaterialSource.FromFile(pdf));
        var visual = await s.Pipeline.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM pages WHERE is_visual = 1", RecordRows.ReadPage)[0]);
        File.Delete(s.Pipeline.Folders.FullPath(visual.ImagePath!));
        var pages = await s.Answers(new FakeAnswerProvider([])).DetailedPagesAsync("diagram", EmptyWindow, DateTimeOffset.UtcNow, s.Space, s.ConversationId, null, wider: false);
        Assert.Empty(pages.Images);
        Assert.Contains(visual.Tag, pages.Tags);
        Assert.Equal(pages.Tags.Count, pages.Blocks.Count);
    }
}

public class DetailedAnswerFlowTests
{
    private static readonly TokenUsage Usage = new(InputTokens: 5_000, OutputTokens: 300);

    private static async Task<(AnswerCoordinator Coordinator, AppDatabase Database, long FileId, FakeAnswerProvider Provider)> CoordinatorAsync(
        FakeAnswerProvider provider, string text, DetailedModel model = DetailedModel.Opus)
    {
        var s = PipelineHarness.Make();
        var space = await new DatabaseSpaceStore(s.Database).InsertSpaceAsync(new Space { Name = "s", Icon = SpaceIcon.Book, DetailedModel = model });
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Записка", text), new MaterialOwner.OfSpace(space.Id!.Value)));
        var store = new DatabaseConversationStore(s.Database);
        var conversation = await store.StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
        var materials = new MaterialAnswers(s.Database, s.Folders, new HashingEmbedder(), provider, new FakeImageCodec());
        var coordinator = new AnswerCoordinator(conversation, new AnswerDependencies(provider, store, new DatabaseUsageRecorder(s.Database),
            new DatabaseCostLedger(s.Database), new InMemorySettingsStore(), token => materials.ContextAsync(space, conversation.Id!.Value, token))
        {
            Materials = materials,
        });
        return (coordinator, s.Database, fileId, provider);
    }

    private static KeyPress Typed(string text) => new(AnswerKind.Detailed, new KeyPressOrigin.Typed(text), DateTimeOffset.UtcNow);

    [Fact]
    public async Task StoppingDuringPageSelectionIsAStopAndTheSelectionIsLogged()
    {
        var gate = new ManualTimeSource();
        var provider = new FakeAnswerProvider([]);
        var (coordinator, database, fileId, _) = await CoordinatorAsync(provider, string.Join("\n\n", Enumerable.Range(1, 80).Select(index => $"# Розділ {index}\n" + FixtureFactory.Prose(index, 4))), DetailedModel.Sonnet);
        var gated = new FakeAnswerProvider([new FakeAnswerProvider.Script.Gated(gate, $"f{fileId}:5", new TokenUsage(InputTokens: 20_000, OutputTokens: 5))]);
        var materials = new MaterialAnswers(database, new MaterialFolders(FixtureFactory.Folder()), new HashingEmbedder(), gated, new FakeImageCodec());
        var conversation = await new DatabaseConversationStore(database).ConversationAsync(1);
        var space = (await new DatabaseSpaceStore(database).SpaceAsync(conversation.SpaceId))!;
        var stopping = new AnswerCoordinator(conversation, new AnswerDependencies(gated, new DatabaseConversationStore(database), new DatabaseUsageRecorder(database),
            new DatabaseCostLedger(database), new InMemorySettingsStore(), token => materials.ContextAsync(space, conversation.Id!.Value, token))
        {
            Materials = materials,
        });
        Assert.NotNull(coordinator);
        await stopping.HandleAsync(Typed("Сторінка 70 акумулятор"));
        await WaitUntil(() => gate.SleeperCount == 1);
        Assert.True(gate.SleeperCount == 1, "page selection is on its way");
        await stopping.StopAllAsync();
        gate.Advance(TimeSpan.FromSeconds(1));
        var steps = new List<UsageStep>();
        for (var attempt = 0; attempt < 1_000 && steps.Count == 0; attempt++)
        {
            steps = await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM usage_log", RecordRows.ReadUsage).Select(entry => entry.Step).ToList());
            await Task.Delay(2);
        }
        Assert.Equal([UsageStep.PageSelection], steps);
        await WaitUntil(() => stopping.Cards.FirstOrDefault()?.State == AnswerState.Stopped);
        Assert.Equal(AnswerState.Stopped, stopping.Cards[0].State);
        Assert.Single(gated.Requests);
    }

    [Fact]
    public async Task AtMostOneToolRound()
    {
        var provider = new FakeAnswerProvider(
        [
            new FakeAnswerProvider.Script.Tool("search", """{"query":"живлення"}""", Usage),
            new FakeAnswerProvider.Script.Tool("search", """{"query":"ще"}""", Usage),
            new FakeAnswerProvider.Script.Answer("never", Usage),
        ]);
        var (coordinator, database, _, _) = await CoordinatorAsync(provider, FixtureFactory.Prose(1, 4));
        await coordinator.HandleAsync(Typed("Живлення?"));
        await WaitUntil(() => coordinator.Cards.FirstOrDefault() is { State: not AnswerState.Streaming });
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains(provider.Requests[^1].Messages[^1].Content, block => block is ContentBlock.ToolResult);
        Assert.Equal(2, await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM usage_log WHERE step = 'detailed_answer'")));
    }

    [Fact]
    public async Task CitationsBecomeSourceChips()
    {
        var provider = new FakeAnswerProvider([]);
        var (_, database, fileId, _) = await CoordinatorAsync(provider, FixtureFactory.Prose(1, 4));
        var cited = new FakeAnswerProvider([new FakeAnswerProvider.Script.Cited("Кілька місяців.", $"zmist://f{fileId}/1", Usage)]);
        var conversation = await new DatabaseConversationStore(database).ConversationAsync(1);
        var space = (await new DatabaseSpaceStore(database).SpaceAsync(conversation.SpaceId))!;
        var materials = new MaterialAnswers(database, new MaterialFolders(FixtureFactory.Folder()), new HashingEmbedder(), cited, new FakeImageCodec());
        var coordinator = new AnswerCoordinator(conversation, new AnswerDependencies(cited, new DatabaseConversationStore(database), new DatabaseUsageRecorder(database),
            new DatabaseCostLedger(database), new InMemorySettingsStore(), token => materials.ContextAsync(space, conversation.Id!.Value, token))
        {
            Materials = materials,
        });
        await coordinator.HandleAsync(Typed("Скільки працює?"));
        await WaitUntil(() => coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        Assert.Equal([new PageTag(fileId, 1)], coordinator.Cards[0].Sources);
    }

    [Fact]
    public async Task TheDetailedRequestCarriesOriginalPagesAndNoCache()
    {
        var provider = new FakeAnswerProvider([new FakeAnswerProvider.Script.Answer("Висновок.", Usage)]);
        var (coordinator, _, _, _) = await CoordinatorAsync(provider, FixtureFactory.Prose(1, 4));
        await coordinator.HandleAsync(Typed("Живлення?"));
        await WaitUntil(() => coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var request = provider.Requests[0];
        Assert.Contains(request.AllBlocks, block => block is ContentBlock.SearchResult);
        Assert.All(request.AllBlocks, block => Assert.Null(block.CacheMark));
        Assert.Equal(["open_pages", "search"], request.Tools.Select(tool => tool.Name));
    }
}
