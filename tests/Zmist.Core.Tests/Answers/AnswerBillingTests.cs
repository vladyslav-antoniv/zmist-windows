using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Answers;

/// <summary>Materials that answer from memory and remember how they were asked.</summary>
public sealed class RecordedMaterials(TokenUsage? selectionUsage, Exception? failAfterSelection = null) : IMaterialAnswerSource
{
    private readonly Lock _lock = new();
    private readonly List<bool> _wider = [];

    public IReadOnlyList<bool> Wider
    {
        get
        {
            lock (_lock)
            {
                return [.. _wider];
            }
        }
    }

    public Task<AnswerContext> ContextAsync(Space space, long conversationId, CancellationToken cancellationToken = default) => Task.FromResult(new AnswerContext(space));

    public Task<IReadOnlyList<ContentBlock>> QuickPagesAsync(string question, Space space, long conversationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContentBlock>>([]);

    public Task<DetailedPages> DetailedPagesAsync(string question, ConversationWindow window, DateTimeOffset callStart, Space space, long conversationId,
        IReadOnlyList<PageTag>? reusedTags, bool wider, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _wider.Add(wider);
        }
        if (failAfterSelection is not null && selectionUsage is { } usage)
        {
            throw new SelectionBilledException(usage, failAfterSelection);
        }
        return Task.FromResult(new DetailedPages([new ContentBlock.Text("⟦f1:1⟧ сторінка")], [], [new PageTag(1, 1)], selectionUsage, 0));
    }

    public Task<IReadOnlyList<ContentBlock>> OpenPagesAsync(IReadOnlyList<PageTag> tags, Space space, long conversationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContentBlock>>([]);

    public Task<IReadOnlyList<ContentBlock>> SearchPagesAsync(string query, Space space, long conversationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContentBlock>>([]);
}

/// <summary>The database store, except that no answer can be saved.</summary>
public sealed class AnswerRefusingStore(DatabaseConversationStore store) : IConversationStore
{
    public Task<Conversation> StartConversationAsync(long spaceId, string topic, DateTimeOffset start, bool recordOnly, CancellationToken cancellationToken = default) =>
        store.StartConversationAsync(spaceId, topic, start, recordOnly, cancellationToken);

    public Task EndConversationAsync(long id, DateTimeOffset end, CancellationToken cancellationToken = default) => store.EndConversationAsync(id, end, cancellationToken);

    public Task<IReadOnlyList<StoredMessage>> MessagesAsync(long conversationId, CancellationToken cancellationToken = default) => store.MessagesAsync(conversationId, cancellationToken);

    public Task<long> InsertMessageAsync(StoredMessage message, CancellationToken cancellationToken = default) =>
        message.Kind is MessageKind.QuickAnswer or MessageKind.DetailedAnswer ? throw new IOException("disk full") : store.InsertMessageAsync(message, cancellationToken);

    public Task<Conversation> ConversationAsync(long id, CancellationToken cancellationToken = default) => store.ConversationAsync(id, cancellationToken);

    public Task<long> InsertAttachmentAsync(Attachment attachment, CancellationToken cancellationToken = default) => store.InsertAttachmentAsync(attachment, cancellationToken);

    public Task MarkAttachmentAsync(long id, long usedByMessageId, CancellationToken cancellationToken = default) => store.MarkAttachmentAsync(id, usedByMessageId, cancellationToken);
}

/// <summary>Every billed request reaches <c>usage_log</c>, and the answer flow does what a live call needs around it.</summary>
public class AnswerBillingTests
{
    private static readonly TokenUsage Usage = new(InputTokens: 900, OutputTokens: 30);
    private static readonly TokenUsage Selection = new(InputTokens: 20_000, OutputTokens: 12);
    private static readonly (Speaker, string)[] Question = [(Speaker.Them, "Яка напруга живлення схеми?")];

    private static async Task<List<UsageStep>> UsageStepsAsync(AppDatabase database) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM usage_log ORDER BY id", RecordRows.ReadUsage).Select(entry => entry.Step).ToList());

    [Fact]
    public async Task APageSelectionPaidBeforeALaterStepFailedIsLogged()
    {
        var materials = new RecordedMaterials(Selection, new IOException("the page image is gone"));
        var s = await AnswerHarness.SetupAsync([], Question, materials: materials);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault() is { State: not AnswerState.Streaming });
        Assert.Equal(new AnswerFailure.Storage("the page image is gone"), s.Coordinator.Cards[0].Failure);
        Assert.Empty(s.Provider.Requests);
        Assert.Equal([UsageStep.PageSelection], await UsageStepsAsync(s.Database));
    }

    [Fact]
    public async Task AnAnswerThatCannotBeSavedIsStillLogged()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Дванадцять вольт.", Usage)], Question,
            conversations: database => new AnswerRefusingStore(new DatabaseConversationStore(database)));
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault() is { State: not AnswerState.Streaming });
        Assert.Equal(new AnswerFailure.Storage("disk full"), s.Coordinator.Cards[0].Failure);
        Assert.Equal([UsageStep.QuickAnswer], await UsageStepsAsync(s.Database));
    }

    [Fact]
    public async Task TryAgainOnACutShortDetailedAnswerAsksTheSamePagesNotWider()
    {
        var materials = new RecordedMaterials(null);
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Ended("Живлення від", "max_tokens", Usage), new FakeAnswerProvider.Script.Answer("Живлення від мережі.", Usage)],
            Question, materials: materials);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var cut = s.Coordinator.Cards[0];
        Assert.True(cut.IsCutShort);
        await s.Coordinator.TryAgainAsync(cut);
        await WaitUntil(() => s.Coordinator.Cards is [_, { State: AnswerState.Finished }]);
        Assert.Equal([false, false], materials.Wider);
    }

    [Fact]
    public async Task AskingTheSameDetailedQuestionAgainIsWider()
    {
        var materials = new RecordedMaterials(null);
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Перше.", Usage), new FakeAnswerProvider.Script.Answer("Ширше.", Usage)], Question, materials: materials);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards is [_, { State: AnswerState.Finished }]);
        Assert.Equal([false, true], materials.Wider);
    }

    [Fact]
    public async Task TwoQuickPressesInARowSendOneRequest()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Так.", Usage), new FakeAnswerProvider.Script.Answer("Ще раз.", Usage)], Question);
        // Two presses in a row: both are queued before either reaches its first wait, as on the Mac's main actor.
        var first = s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        var second = s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await first;
        await second;
        await WaitUntil(() => s.Coordinator.Cards.LastOrDefault()?.State == AnswerState.Finished);
        await s.Coordinator.WaitForAnswersAsync();
        Assert.Single(s.Provider.Requests);
        Assert.Single(s.Coordinator.Cards);
    }

    [Fact]
    public async Task AnAnswerReadsTheRollingSummaryWrittenDuringTheCall()
    {
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Answer("Так.", Usage)], Question);
        await s.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE conversations SET rolling_summary = $summary, summary_covers_until = $covers",
            ("$summary", "Раніше говорили про корпус."), ("$covers", DbValues.Date(AnswerHarness.Start.AddSeconds(5)))));
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Quick));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var request = s.Provider.Requests[0];
        var texts = request.Messages.SelectMany(message => message.Content).OfType<ContentBlock.Text>().Select(text => text.Value);
        Assert.Contains(Prompts.SummaryHeader("Раніше говорили про корпус."), texts);
        Assert.DoesNotContain(request.System.OfType<ContentBlock.Text>(), text => text.Value.Contains("Раніше говорили про корпус.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AToolRoundSendsTheResultsAndBillsBothRounds()
    {
        var materials = new RecordedMaterials(null);
        var s = await AnswerHarness.SetupAsync([new FakeAnswerProvider.Script.Tool("open_pages", """{"pages":"f1:2"}""", Usage), new FakeAnswerProvider.Script.Answer("Готово.", Usage)],
            Question, materials: materials);
        await s.Coordinator.HandleAsync(AnswerHarness.Hotkey(AnswerKind.Detailed));
        await WaitUntil(() => s.Coordinator.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        var second = s.Provider.Requests[1];
        Assert.Equal(MessageRole.Assistant, second.Messages[^2].Role);
        Assert.Equal(new ContentBlock.Text(AnswerTools.NoMoreTools), second.Messages[^1].Content[^1]);
        Assert.Equal([UsageStep.DetailedAnswer, UsageStep.DetailedAnswer], await UsageStepsAsync(s.Database));
    }
}
