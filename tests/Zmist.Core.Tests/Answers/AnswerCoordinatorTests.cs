using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcript;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Answers;

public sealed record AnswerSetup(AppDatabase Database, Conversation Conversation, AnswerCoordinator Coordinator, FakeAnswerProvider Provider, InMemorySettingsStore Settings);

public static class AnswerHarness
{
    public static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public static async Task<AnswerSetup> SetupAsync(
        IEnumerable<FakeAnswerProvider.Script> scripts, (Speaker Speaker, string Text)[]? utterances = null, AppSettings? settings = null,
        IMaterialAnswerSource? materials = null, Func<AppDatabase, IConversationStore>? conversations = null, TimeSpan? nowAfterStart = null)
    {
        var database = AppDatabase.InMemory();
        var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "Навчання", Icon = SpaceIcon.Book, Description = "Курсові", DetailedModel = DetailedModel.Sonnet });
        var conversation = await database.WriteAsync((db, tx) =>
        {
            var row = RecordRows.Insert(db, tx, new Conversation { SpaceId = space.Id!.Value, Topic = "Захист", StartedAt = Start });
            var index = 0;
            foreach (var (speaker, text) in utterances ?? [])
            {
                RecordRows.Insert(db, tx, new StoredMessage
                {
                    ConversationId = row.Id!.Value, Kind = MessageKind.Utterance, Speaker = speaker, Text = text,
                    StartedAt = Start.AddSeconds(index * 10), EndedAt = Start.AddSeconds(index * 10 + 5),
                });
                index++;
            }
            return row;
        });
        var provider = new FakeAnswerProvider(scripts);
        var settingsStore = new InMemorySettingsStore(settings);
        var now = Start + (nowAfterStart ?? TimeSpan.FromSeconds(120));
        var coordinator = new AnswerCoordinator(conversation, new AnswerDependencies(
            provider, conversations?.Invoke(database) ?? new DatabaseConversationStore(database),
            new DatabaseUsageRecorder(database), new DatabaseCostLedger(database), settingsStore, _ => Task.FromResult(new AnswerContext(space)))
        {
            Materials = materials,
            Now = () => now,
            Zone = TimeZoneInfo.Utc,
        });
        return new AnswerSetup(database, conversation, coordinator, provider, settingsStore);
    }

    public static async Task<(long Answers, long Usage)> RowsAsync(AppDatabase database) => await database.ReadAsync(db => (
        AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM messages WHERE kind = 'quick_answer'"),
        AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM usage_log")));

    public static KeyPress Hotkey(AnswerKind kind, DateTimeOffset? at = null, DetailedModel? model = null) =>
        new(kind, KeyPressOrigin.Hotkey.Instance, at ?? Start.AddSeconds(119), model);
}

public class AnswerCoordinatorTests
{
    private static readonly TokenUsage QuickUsage = new(InputTokens: 900, CacheReadTokens: 0, OutputTokens: 30);

    [Fact]
    public async Task AQuickAnswerIsStreamedStoredAndBilled()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Кілька місяців. ⟦f1:15⟧", QuickUsage)], [(Speaker.Them, "А скільки він пропрацює?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var card = s.Coordinator.Cards[0];
        Assert.Equal("Кілька місяців.", card.Text);
        Assert.Equal([new PageTag(1, 15)], card.Sources);
        Assert.Equal(Pricing.PriceOf(QuickUsage, ClaudeModel.Haiku), card.Cost);
        var request = s.Provider.Requests[0];
        Assert.Equal(ClaudeModel.Haiku, request.Model);
        Assert.Equal(Budgets.QuickAnswerMaxTokens, request.MaxTokens);
        var answers = await s.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM messages WHERE kind = 'quick_answer'", RecordRows.ReadMessage));
        var usage = await s.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM usage_log", RecordRows.ReadUsage));
        Assert.Equal(["Кілька місяців."], answers.Select(answer => answer.Text));
        Assert.Equal([UsageStep.QuickAnswer], usage.Select(entry => entry.Step));
        Assert.Equal(answers[0].Id, usage[0].MessageId);
    }

    [Fact]
    public async Task WithoutAnyLineNothingIsSent()
    {
        var s = await AnswerHarness.SetupAsync([]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        Assert.IsType<AnswerFailure.NoQuestion>(s.Coordinator.Cards[0].Failure);
        Assert.IsType<AnswerPrice.None>(s.Coordinator.Cards[0].Price);
        Assert.Empty(s.Provider.Requests);
    }

    [Fact]
    public async Task WithOnlyMyLinesMyLastLineIsTheQuestion()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Так.", QuickUsage)], [(Speaker.Me, "Я розповім про живлення.")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        Assert.Equal("Я розповім про живлення.", s.Coordinator.Cards[0].Question);
        Assert.Single(s.Provider.Requests);
    }

    [Fact]
    public async Task AnAnswerCutAtMaxTokensIsKeptMarkedAndBilled()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Ended("Живлення від мережі", "max_tokens", QuickUsage)], [(Speaker.Them, "Яке живлення?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var card = s.Coordinator.Cards[0];
        Assert.True(card.IsCutShort);
        Assert.Equal("Живлення від мережі", card.Text);
        Assert.Equal((1, 1), await AnswerHarness.RowsAsync(s.Database));
    }

    [Fact]
    public async Task ARefusalByClaudeIsAFailureNotAnAnswerAndIsBilled()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Ended("", "refusal", QuickUsage)], [(Speaker.Them, "Яке живлення?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault() is { State: not AnswerState.Streaming });
        Assert.Equal(new AnswerFailure.Refused(new ClaudeRequestRefusal.DeclinedByClaude()), s.Coordinator.Cards[0].Failure);
        Assert.Equal(new AnswerPrice.Known(Pricing.PriceOf(QuickUsage, ClaudeModel.Haiku)), s.Coordinator.Cards[0].Price);
        Assert.Equal((0, 1), await AnswerHarness.RowsAsync(s.Database));
    }

    [Theory]
    [InlineData("⟦f1:2⟧", "end_turn")]
    [InlineData("Зараз подивлюсь", "pause_turn")]
    [InlineData("Відкрию сторінки", "tool_use")]
    public async Task AnEndWithoutAnswerTextIsAFailureAndIsBilled(string text, string stopReason)
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Ended(text, stopReason, QuickUsage)], [(Speaker.Them, "Яке живлення?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault() is { State: not AnswerState.Streaming });
        Assert.Equal(new AnswerFailure.NoAnswer(stopReason), s.Coordinator.Cards[0].Failure);
        Assert.Equal((0, 1), await AnswerHarness.RowsAsync(s.Database));
    }

    [Fact]
    public async Task LiveLinesJoinTheRequestInTimeOrderOnceAndAreNotStored()
    {
        var start = AnswerHarness.Start;
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Так.", QuickUsage)], [(Speaker.Them, "Добрий день."), (Speaker.Me, "Угу.")]);
        LiveUtterance[] live = [new(Speaker.Them, "А яке там живлення?", start.AddSeconds(5)), new(Speaker.Me, "Угу.", start.AddSeconds(10))];
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick, start.AddSeconds(20)), live: live);
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var transcript = string.Concat(s.Provider.Requests[0].Messages.SelectMany(message => message.Content)
            .OfType<ContentBlock.Text>().Select(text => text.Value).Where(text => text.Contains("Them:", StringComparison.Ordinal)));
        var lines = transcript.Split('\n').Where(line => line.StartsWith('[')).Select(line => line[(line.IndexOf(']', StringComparison.Ordinal) + 2)..]);
        Assert.Equal(["Them: Добрий день.", "Them: А яке там живлення?", "Me: Угу."], lines);
        Assert.Equal("А яке там живлення?", s.Coordinator.Cards[0].Question);
        Assert.Equal(2, await s.Database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM messages WHERE kind = 'utterance'")));
    }

    [Fact]
    public async Task ATypedQuestionIsStoredAndAsked()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Так.", QuickUsage)]);
        await s.Coordinator.HandleAsync(new KeyPress(AnswerKind.Quick, new KeyPressOrigin.Typed("Яка напруга живлення?"), AnswerHarness.Start.AddSeconds(100)));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var typed = await s.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT text FROM messages WHERE kind = 'typed_question'", row => row.GetString(0)));
        Assert.Equal(["Яка напруга живлення?"], typed);
        Assert.Equal("Яка напруга живлення?", s.Coordinator.Cards[0].Question);
    }

    [Fact]
    public async Task ASecondQuickPressCancelsTheFirst()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Hang("Перша"), new FakeAnswerProvider.Script.Answer("Друга", QuickUsage)], [(Speaker.Them, "Питання?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.Text == "Перша");
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards is [_, { State: AnswerState.Finished }]);
        Assert.Equal([AnswerState.Stopped, AnswerState.Finished], s.Coordinator.Cards.Select(card => card.State));
        Assert.IsType<AnswerPrice.Unknown>(s.Coordinator.Cards[0].Price);
        Assert.Equal(new AnswerPrice.Known(Pricing.PriceOf(QuickUsage, ClaudeModel.Haiku)), s.Coordinator.Cards[1].Price);
        Assert.Equal(1, await s.Database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM usage_log")));
    }

    [Fact]
    public async Task AFailedAnswerIsACardWithTheReason()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Failure(new ClaudeError.BalanceEmpty())], [(Speaker.Them, "Питання?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.Failure is AnswerFailure.Claude);
        Assert.Equal(new AnswerFailure.Claude(new ClaudeError.BalanceEmpty()), s.Coordinator.Cards[0].Failure);
        Assert.Equal(ClaudeModel.Sonnet, s.Coordinator.Cards[0].Model);
        Assert.IsType<AnswerPrice.Unknown>(s.Coordinator.Cards[0].Price);
    }

    [Fact]
    public async Task AnswerWithSonnetAsksTheSameQuestionAgainOnSonnet()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Failure(new ClaudeError.Overloaded()), new FakeAnswerProvider.Script.Answer("Близько чотирьох місяців.", QuickUsage)],
            [(Speaker.Them, "А скільки він пропрацює?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed, model: DetailedModel.Opus));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.Failure is AnswerFailure.Claude);
        var failed = s.Coordinator.Cards[0];
        await s.Coordinator.HandleAsync(failed.AgainPress(AnswerHarness.Start.AddSeconds(119), DetailedModel.Sonnet));
        await WaitUntil(() => s.Coordinator.Cards[^1].State == AnswerState.Finished);
        Assert.Equal([ClaudeModel.Opus, ClaudeModel.Sonnet], s.Provider.Requests.Select(request => request.Model));
        Assert.Equal("А скільки він пропрацює?", s.Coordinator.Cards[^1].Question);
        var rows = await s.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM messages", RecordRows.ReadMessage));
        var question = rows.First(row => row.Kind == MessageKind.Utterance);
        Assert.DoesNotContain(rows, row => row.Kind == MessageKind.TypedQuestion);
        Assert.Equal(question.Id, rows.First(row => row.Kind == MessageKind.DetailedAnswer).QuestionMessageId);
    }

    [Fact]
    public async Task ADetailedPressWhileTheQuickAnswerStreamsLeavesTheQuickOneRunning()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Hang("Коротко"), new FakeAnswerProvider.Script.Answer("Докладно.", QuickUsage)], [(Speaker.Them, "Питання?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.Text == "Коротко");
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards is [_, { State: AnswerState.Finished }]);
        Assert.Equal([AnswerKind.Quick, AnswerKind.Detailed], s.Coordinator.Cards.Select(card => card.Kind));
        Assert.Equal(AnswerState.Streaming, s.Coordinator.Cards[0].State);
        await s.Coordinator.StopAllAsync();
    }

    [Fact]
    public async Task TheDetailedAnswerUsesTheSpaceModelAndNoCache()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Висновок.", new TokenUsage(InputTokens: 5_000, OutputTokens: 300))], [(Speaker.Them, "Чому STM32?")]);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var request = s.Provider.Requests[0];
        Assert.Equal(ClaudeModel.Sonnet, request.Model);
        Assert.All(request.AllBlocks, block => Assert.Null(block.CacheMark));
    }

    [Fact]
    public async Task OverTheDailyLimitNothingIsSent()
    {
        var s = await AnswerHarness.SetupAsync([], [(Speaker.Them, "Питання?")], new AppSettings { DailyLimit = Money.FromDollars(1) });
        await new DatabaseUsageRecorder(s.Database).RecordUsageAsync(UsageEntry.Create(UsageStep.Transcription, "stt-rt-v6", AnswerHarness.Start.AddSeconds(60), 1, Money.FromDollars(1)));
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        Assert.IsType<AnswerFailure.DailyLimitReached>(s.Coordinator.Cards[0].Failure);
        Assert.Empty(s.Provider.Requests);
    }

    [Fact]
    public async Task AnUnreadableCostLogKeepsAnswersOffAndSaysWhy()
    {
        var s = await AnswerHarness.SetupAsync([], [(Speaker.Them, "Питання?")]);
        await s.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "DROP TABLE usage_log"));
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        Assert.IsType<AnswerFailure.DailyLimitReached>(s.Coordinator.Cards[0].Failure);
        Assert.NotNull(s.Coordinator.CostError);
        Assert.Empty(s.Provider.Requests);
    }
}

public class PromptLayoutTests
{
    private static readonly Space TestSpace = new() { Id = 1, Name = "s", Icon = SpaceIcon.Book, Description = "Курсові", AboutMe = "Студент" };

    private static AnswerContext Context() => new(TestSpace,
        [new ContentBlock.Text("p. 13 · block diagram", new TokenWeight.Counted(20))],
        [new ContentBlock.Text("⟦f1:13⟧ text", new TokenWeight.Counted(30_000))],
        [new ContentBlock.Text("⟦f9:1⟧ slides", new TokenWeight.Counted(2_000))], []);

    /// <summary>The model and system blocks as sent: the part of the request the cache keys on.</summary>
    private static string Prefix(ClaudeRequest request)
    {
        var body = System.Text.Encoding.UTF8.GetString(ClaudeRequestEncoder.Body(request, stream: true));
        var system = body.IndexOf("\"system\":", StringComparison.Ordinal);
        var thinking = body.IndexOf(",\"thinking\":", StringComparison.Ordinal);
        return request.Model.ApiId() + body[system..thinking];
    }

    [Fact]
    public void QuickAndSelectionShareAByteIdenticalPrefix()
    {
        var window = new ConversationWindow("Раніше", []);
        var quick = HaikuPromptLayout.Request(RequestPurpose.QuickAnswer, Context(), window, AnswerHarness.Start, Prompts.QuickTask("?"));
        var selection = HaikuPromptLayout.Request(RequestPurpose.PageSelection, Context(), window, AnswerHarness.Start, Prompts.SelectionTask("?"));
        var warm = HaikuPromptLayout.WarmRequest(Context());
        Assert.Equal(Prefix(quick), Prefix(selection));
        Assert.Equal(Prefix(quick), Prefix(warm));
        Assert.Equal(2, quick.System.Count(block => block.CacheMark is not null));
    }

    [Fact]
    public void TheTaskGoesLastAfterTheBreakpoints()
    {
        var request = HaikuPromptLayout.Request(RequestPurpose.QuickAnswer, Context(), new ConversationWindow("", []), AnswerHarness.Start, "TASK");
        Assert.Equal(new ContentBlock.Text("TASK"), request.Messages[^1].Content[^1]);
        Assert.All(request.Messages.SelectMany(message => message.Content), block => Assert.Null(block.CacheMark));
    }

    [Theory]
    [InlineData(DetailedModel.Opus)]
    [InlineData(DetailedModel.Sonnet)]
    public void TheDetailedRequestHasItsModelsCeiling(DetailedModel model)
    {
        var request = DetailedPromptLayout.Request(model, new AnswerContext(TestSpace), new ConversationWindow("", []), AnswerHarness.Start, "?");
        Assert.Equal(Budgets.DetailedAnswerMaxTokens(model.ToClaudeModel()), request.MaxTokens);
    }

    [Fact]
    public void OpusGetsMoreRoomThanSonnetBecauseItsThinkingCounts()
    {
        Assert.True(Budgets.DetailedAnswerMaxTokens(ClaudeModel.Opus) > Budgets.DetailedAnswerMaxTokens(ClaudeModel.Sonnet));
    }
}
