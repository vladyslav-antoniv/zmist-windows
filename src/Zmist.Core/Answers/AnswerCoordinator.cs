using Zmist.Core.Claude;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcript;

namespace Zmist.Core.Answers;

public sealed record AnswerDependencies(
    IAnswerProvider Provider, IConversationStore Conversations, IUsageRecorder Usage, ICostLedger Ledger, ISettingsStore Settings,
    Func<CancellationToken, Task<AnswerContext>> Context)
{
    /// <summary>Files of the space and the conversation; null before the file core is wired.</summary>
    public IMaterialAnswerSource? Materials { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;
}

/// <summary>
/// Turns key presses into answer cards for one conversation (1.0 spec §4.1, §4.3). A second press
/// of the same kind cancels the unfinished answer; a quick and a detailed answer can run side by
/// side. A failed answer is a card with the reason — the recording is never touched. State changes
/// happen on one serial executor; <see cref="Changed"/> tells the window to read them again.
/// </summary>
public sealed class AnswerCoordinator(Conversation conversation, AnswerDependencies dependencies)
{
    private sealed record Running(Guid Card, CancellationTokenSource Stop, Task? Work);

    /// <summary>What one answer will send: the request, and for a detailed answer the selection it already paid for.</summary>
    private sealed record Plan(ClaudeRequest Request, Space Space, TokenUsage? SelectionUsage, long? AttachmentId, bool HasScreenshot);

    private readonly SerialExecutor _actor = new();
    private readonly Lock _state = new();
    private readonly List<AnswerCard> _cards = [];
    private readonly Dictionary<AnswerKind, Running> _running = [];
    private DailyLimitState _limitState = DailyLimitState.Normal;
    private CostBreakdown? _breakdown;
    private Money? _spentToday;
    private Money? _limitToday;
    private string? _costError;
    /// <summary>The last quick answer's question and page tags, reused by selection (§4.2).</summary>
    private (string Question, IReadOnlyList<PageTag> Tags)? _lastQuick;
    /// <summary>The last finished detailed question: asking it again is "Wider" (§4.3).</summary>
    private string? _lastDetailedQuestion;
    /// <summary>A screenshot went into an earlier answer; later ones get a mention.</summary>
    private bool _screenshotShared;

    /// <summary>Something on the cards or the meter changed. Raised on a background thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<AnswerCard> Cards
    {
        get
        {
            lock (_state)
            {
                return [.. _cards];
            }
        }
    }

    public DailyLimitState LimitState
    {
        get
        {
            lock (_state)
            {
                return _limitState;
            }
        }
    }

    /// <summary>This conversation's spending from <c>usage_log</c>; null until read.</summary>
    public CostBreakdown? Breakdown
    {
        get
        {
            lock (_state)
            {
                return _breakdown;
            }
        }
    }

    public (Money? Spent, Money? Limit) Today
    {
        get
        {
            lock (_state)
            {
                return (_spentToday, _limitToday);
            }
        }
    }

    public string? CostError
    {
        get
        {
            lock (_state)
            {
                return _costError;
            }
        }
    }

    public Task HandleAsync(KeyPress press, PendingImage? screenshot = null, IReadOnlyList<LiveUtterance>? live = null) =>
        HandleAsync(press, () => screenshot, live);

    /// <summary>
    /// The only way an answer request comes to exist. <paramref name="takeScreenshot"/> is called
    /// once, when the card exists and its request will go: an answer that never starts leaves the
    /// image waiting.
    /// </summary>
    public Task HandleAsync(KeyPress press, Func<PendingImage?> takeScreenshot, IReadOnlyList<LiveUtterance>? live = null) =>
        _actor.RunAsync(() => HandleCoreAsync(press, takeScreenshot, live ?? []));

    /// <summary>«Try again» or «Answer with Sonnet»: the card's question, with the image it carried.</summary>
    public Task TryAgainAsync(AnswerCard card, DetailedModel? detailedModel = null) =>
        HandleAsync(card.AgainPress(dependencies.Now(), detailedModel), card.Screenshot);

    /// <summary>Esc: stop every unfinished answer.</summary>
    public Task StopAllAsync() => _actor.Run(() =>
    {
        Cancel(AnswerKind.Quick);
        Cancel(AnswerKind.Detailed);
    });

    public Task RefreshLimitAsync() => _actor.RunAsync(RefreshLimitCoreAsync);

    /// <summary>"Yes, double it" on the daily-limit banner (screen 12).</summary>
    public Task DoubleDailyLimitAsync() => _actor.RunAsync(() => AnswerLimitBannerAsync(settings => settings with { DailyLimitDoubledOn = dependencies.Now() }));

    /// <summary>"No": silent until tomorrow; recording goes on.</summary>
    public Task DeclineDailyLimitAsync() => _actor.RunAsync(() => AnswerLimitBannerAsync(settings => settings with { DailyLimitDeclinedOn = dependencies.Now() }));

    /// <summary>Waits until every answer started so far has finished, stopped or failed. For tests and for closing a conversation.</summary>
    public async Task WaitForAnswersAsync()
    {
        var work = await _actor.Run(() => _running.Values.Select(running => running.Work).OfType<Task>().ToList());
        await Task.WhenAll(work);
    }

    private async Task HandleCoreAsync(KeyPress press, Func<PendingImage?> takeScreenshot, IReadOnlyList<LiveUtterance> live)
    {
        Cancel(press.Kind);
        // Claimed before the first wait: a second press meanwhile cancels this one instead of
        // starting a second paid answer beside it.
        var cardId = Guid.NewGuid();
        var stop = new CancellationTokenSource();
        _running[press.Kind] = new Running(cardId, stop, null);
        await RefreshLimitCoreAsync();
        var model = press.Kind == AnswerKind.Detailed && press.DetailedModel is { } chosen ? chosen.ToClaudeModel() : await AnswerModelAsync(press.Kind);
        if (!IsCurrent(cardId, press.Kind))
        {
            return;
        }
        if (!DailyLimit.AllowsAnswers(LimitState))
        {
            Release(cardId, press.Kind);
            Append(FailedCard(press, model, new AnswerFailure.DailyLimitReached()));
            return;
        }
        if (conversation.Id is not { } conversationId)
        {
            Release(cardId, press.Kind);
            return;
        }
        try
        {
            // Read again for every answer: the rolling summary is written during the call.
            var current = await dependencies.Conversations.ConversationAsync(conversationId);
            // Words still being said are not stored yet. Without them a key pressed right after a
            // question answers the line before it.
            var liveRows = live.Where(line => line.Text.Length > 0).Select(line => new StoredMessage
            {
                ConversationId = conversationId, Kind = MessageKind.Utterance, Speaker = line.Speaker, Text = line.Text,
                StartedAt = line.StartedAt, EndedAt = press.PressedAt,
            });
            var messages = ConversationWindow.Merging(liveRows, await dependencies.Conversations.MessagesAsync(conversationId));
            if (!IsCurrent(cardId, press.Kind))
            {
                return;
            }
            string question;
            // What the files are searched for: more than one short line.
            string retrieval;
            long? questionId;
            switch (press.Origin)
            {
                case KeyPressOrigin.Typed typed:
                    var row = new StoredMessage
                    {
                        ConversationId = conversationId, Kind = MessageKind.TypedQuestion, Text = typed.Text,
                        StartedAt = press.PressedAt, EndedAt = press.PressedAt,
                    };
                    questionId = await dependencies.Conversations.InsertMessageAsync(row);
                    messages.Add(row with { Id = questionId });
                    question = typed.Text;
                    retrieval = typed.Text;
                    break;
                case KeyPressOrigin.Again again:
                    question = again.Question;
                    retrieval = again.Question;
                    questionId = again.QuestionId;
                    break;
                default:
                    if (ConversationWindow.LastQuestion(messages) is not { } last)
                    {
                        Release(cardId, press.Kind);
                        Append(FailedCard(press, model, new AnswerFailure.NoQuestion()));
                        return;
                    }
                    question = last.Text;
                    retrieval = ConversationWindow.RecentLines(messages);
                    questionId = last.Id;
                    break;
            }
            var context = await dependencies.Context(CancellationToken.None);
            if (!IsCurrent(cardId, press.Kind))
            {
                return;
            }
            var screenshot = takeScreenshot();
            var wider = press.Kind == AnswerKind.Detailed && _lastDetailedQuestion == question;
            Append(new AnswerCard
            {
                Id = cardId, CreatedAt = press.PressedAt, Kind = press.Kind, Model = model, Question = question,
                QuestionId = questionId, Screenshot = screenshot,
            });
            var mention = screenshot is null && _screenshotShared;
            var work = _actor.RunAsync(async () =>
            {
                Plan plan;
                try
                {
                    plan = await MakePlanAsync(press.Kind, current, question, retrieval, messages, context, screenshot, mention, wider, press.DetailedModel, stop.Token);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // Every failure before the request is a card, never a crash of the recording.
                    await PlanFailedAsync(error, cardId, press.Kind, press.PressedAt, stop.Token);
                    return;
                }
                await RunAsync(plan, cardId, questionId, press.PressedAt, stop.Token);
            });
            _running[press.Kind] = new Running(cardId, stop, work);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Release(cardId, press.Kind);
            Append(FailedCard(press, model, new AnswerFailure.Storage(error.Message)));
        }
    }

    private async Task RefreshLimitCoreAsync()
    {
        try
        {
            var check = await DailyLimit.CheckAsync(dependencies.Ledger, dependencies.Settings, dependencies.Now(), dependencies.Zone);
            var breakdown = conversation.Id is { } id ? await dependencies.Ledger.BreakdownAsync(id) : null;
            lock (_state)
            {
                _limitState = check.State;
                _spentToday = check.Spent;
                _limitToday = check.Limit;
                _breakdown = breakdown ?? _breakdown;
                _costError = null;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Unknown spend is not "under the limit": answers stay off and the reason shows.
            lock (_state)
            {
                _limitState = DailyLimitState.ReachedAsking;
                _costError = error.Message;
            }
        }
        Changed?.Invoke();
    }

    private async Task AnswerLimitBannerAsync(Func<AppSettings, AppSettings> change)
    {
        try
        {
            dependencies.Settings.SaveSettings(change(dependencies.Settings.LoadSettings()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            SetCostError(error.Message);
        }
        await RefreshLimitCoreAsync();
    }

    private async Task<ClaudeModel> AnswerModelAsync(AnswerKind kind)
    {
        if (kind == AnswerKind.Quick)
        {
            return ClaudeModel.Haiku;
        }
        try
        {
            return (await dependencies.Context(CancellationToken.None)).Space.DetailedModel.ToClaudeModel();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Only the card's label; the context is read again, and a failure shown, right after.
            return ClaudeModel.Opus;
        }
    }

    private async Task<Plan> MakePlanAsync(AnswerKind kind, Conversation current, string question, string retrieval, IReadOnlyList<StoredMessage> messages,
        AnswerContext context, PendingImage? screenshot, bool mention, bool wider, DetailedModel? detailedModel, CancellationToken cancellationToken)
    {
        IReadOnlyList<ContentBlock> mentionBlocks = mention ? [new ContentBlock.Text(Prompts.EarlierScreenshot)] : [];
        var now = dependencies.Now();
        var conversationId = current.Id ?? 0;
        if (kind == AnswerKind.Quick)
        {
            var window = ConversationWindow.Select(current, messages, Budgets.QuickConversationWindow, now);
            var found = dependencies.Materials is { } materials
                ? await materials.QuickPagesAsync(retrieval, context.Space, conversationId, cancellationToken)
                : [];
            var request = HaikuPromptLayout.Request(RequestPurpose.QuickAnswer, context, window, current.StartedAt, Prompts.QuickTask(question),
                [.. found, .. mentionBlocks], screenshot?.Reduced);
            return new Plan(request, context.Space, null, screenshot?.AttachmentId, screenshot is not null);
        }
        var detailedWindow = ConversationWindow.Select(current, messages, Budgets.DetailedConversationWindow, now);
        IReadOnlyList<PageTag>? reused = _lastQuick is { } quick && quick.Question == question ? quick.Tags : null;
        var pages = dependencies.Materials is { } source
            ? await source.DetailedPagesAsync(retrieval, detailedWindow, current.StartedAt, context.Space, conversationId, reused, wider, cancellationToken)
            : null;
        var detailed = DetailedPromptLayout.Request(
            detailedModel ?? context.Space.DetailedModel, context, detailedWindow, current.StartedAt, question,
            [.. pages?.Blocks ?? [], .. mentionBlocks], pages?.Images ?? [], screenshot?.Original,
            dependencies.Materials is null ? [] : AnswerTools.All);
        return new Plan(detailed, context.Space, pages?.SelectionUsage, screenshot?.AttachmentId, screenshot is not null);
    }

    /// <summary>The request was never sent. A page selection made before the failure is billed.</summary>
    private async Task PlanFailedAsync(Exception error, Guid cardId, AnswerKind kind, DateTimeOffset startedAt, CancellationToken stop)
    {
        var billed = error as SelectionBilledException;
        var failure = FailureFor(billed?.InnerException ?? error, stop);
        Release(cardId, kind);
        if (billed is null || conversation.Id is not { } conversationId)
        {
            Update(cardId, card => Ended(card, failure));
            return;
        }
        // Billed first, then shown: a failed card means its cost is in the log.
        if (await RecordAsync([SelectionEntry(billed.Usage, conversationId, null, startedAt)]) is { } problem)
        {
            SetCostError(problem);
        }
        Update(cardId, card => Ended(card, failure) with { Cost = Pricing.PriceOf(billed.Usage, ClaudeModel.Haiku) });
        await RefreshLimitCoreAsync();
    }

    /// <summary>A stopped answer is stopped, whatever error its cancellation surfaced as. Null means stopped.</summary>
    private static AnswerFailure? FailureFor(Exception error, CancellationToken stop)
    {
        if (stop.IsCancellationRequested || error is OperationCanceledException)
        {
            return null;
        }
        return error switch
        {
            ClaudeRequestRefusedException refused => new AnswerFailure.Refused(refused.Refusal),
            ClaudeException claude => new AnswerFailure.Claude(claude.Error),
            _ => new AnswerFailure.Storage(error.Message),
        };
    }

    private static AnswerCard Ended(AnswerCard card, AnswerFailure? failure) =>
        failure is null ? card with { State = AnswerState.Stopped } : card.Failing(failure);

    /// <summary>Streams the answer; a detailed answer may use one tool round.</summary>
    private async Task RunAsync(Plan plan, Guid cardId, long? questionId, DateTimeOffset startedAt, CancellationToken stop)
    {
        var request = plan.Request;
        var usages = new List<TokenUsage>();
        var stopReason = "";
        try
        {
            for (var round = 0; round <= Budgets.DetailedToolRounds; round++)
            {
                IReadOnlyList<ContentBlock> content = [];
                await foreach (var answerEvent in dependencies.Provider.StreamAnswerAsync(request, stop))
                {
                    switch (answerEvent)
                    {
                        case AnswerEvent.Text text:
                            Update(cardId, card => card with { Text = card.Text + text.Piece });
                            break;
                        case AnswerEvent.Cited cited:
                            Update(cardId, card => card with { Citations = [.. card.Citations, cited.Citation] });
                            break;
                        case AnswerEvent.Finished finished:
                            usages.Add(finished.Usage);
                            stopReason = finished.StopReason;
                            content = finished.Content;
                            break;
                    }
                }
                if (stopReason != "tool_use" || round >= Budgets.DetailedToolRounds || dependencies.Materials is not { } materials || conversation.Id is not { } conversationId)
                {
                    break;
                }
                var results = await AnswerTools.ResultsAsync(content, materials, plan.Space, conversationId, stop);
                request = request with
                {
                    Messages = [.. request.Messages, new ClaudeMessage(MessageRole.Assistant, content),
                        new ClaudeMessage(MessageRole.User, [.. results, new ContentBlock.Text(AnswerTools.NoMoreTools)])],
                };
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Any failure of the request is the card's, never the recording's.
            var failure = FailureFor(error, stop);
            Update(cardId, card => Ended(card, failure));
        }
        foreach (var (kind, running) in _running.Where(entry => entry.Value.Card == cardId).ToList())
        {
            _running.Remove(kind);
        }
        var current = Cards.FirstOrDefault(card => card.Id == cardId);
        if (usages.Count == 0 || current is null || current.State != AnswerState.Streaming)
        {
            if (stop.IsCancellationRequested)
            {
                Update(cardId, card => card.State == AnswerState.Streaming ? card with { State = AnswerState.Stopped } : card);
            }
            // A round that finished was billed even if a later one failed.
            if (await RecordUsageAsync(usages, plan, null, startedAt) is { } problem)
            {
                SetCostError(problem);
            }
            return;
        }
        switch (AnswerEnding.Of(stopReason, PageTagParser.SplitAnswer(current.Text).Text))
        {
            case AnswerEnding.Complete:
                await CompleteAsync(cardId, plan, usages, cutShort: false, questionId, startedAt);
                break;
            case AnswerEnding.CutShort:
                Update(cardId, card => card with { IsCutShort = true });
                await CompleteAsync(cardId, plan, usages, cutShort: true, questionId, startedAt);
                break;
            case AnswerEnding.Failed failed:
                // Billed first, then shown: a failed card means its cost is in the log.
                if (await RecordUsageAsync(usages, plan, null, startedAt) is { } problem)
                {
                    SetCostError(problem);
                }
                Update(cardId, card => card.Failing(failed.Failure) with { Cost = TotalPrice(usages, plan) });
                await RefreshLimitCoreAsync();
                break;
        }
    }

    private static Money TotalPrice(IEnumerable<TokenUsage> usages, Plan plan)
    {
        var selection = plan.SelectionUsage is { } usage ? Pricing.PriceOf(usage, ClaudeModel.Haiku) : Money.Zero;
        return usages.Aggregate(selection, (sum, each) => sum + Pricing.PriceOf(each, plan.Request.Model));
    }

    private async Task CompleteAsync(Guid cardId, Plan plan, List<TokenUsage> usages, bool cutShort, long? questionId, DateTimeOffset startedAt)
    {
        var request = plan.Request;
        var total = TotalPrice(usages, plan);
        var elapsed = dependencies.Now() - startedAt;
        var card = Cards.FirstOrDefault(each => each.Id == cardId);
        if (card is null || conversation.Id is not { } conversationId)
        {
            return;
        }
        var (text, tags) = PageTagParser.SplitAnswer(card.Text);
        var cited = card.Citations.Select(citation => PageSources.TagFromSource(citation.Source)).OfType<PageTag>();
        var sources = tags.Concat(cited).Distinct().ToList();
        var kind = request.Purpose == RequestPurpose.QuickAnswer ? MessageKind.QuickAnswer : MessageKind.DetailedAnswer;
        Update(cardId, each => each with { Text = text, Sources = sources, Elapsed = elapsed, Cost = total });
        if (plan.HasScreenshot)
        {
            _screenshotShared = true;
        }
        if (kind == MessageKind.QuickAnswer)
        {
            _lastQuick = (card.Question, tags);
        }
        else if (!cutShort)
        {
            // «Try again» on a cut answer asks the same pages again, not "Wider".
            _lastDetailedQuestion = card.Question;
        }
        string? problem = null;
        long? answerId = null;
        try
        {
            answerId = await dependencies.Conversations.InsertMessageAsync(new StoredMessage
            {
                ConversationId = conversationId, Kind = kind, Text = text, StartedAt = startedAt, EndedAt = dependencies.Now(),
                Model = request.Model, Sources = sources, QuestionMessageId = questionId,
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            problem = error.Message;
        }
        if (answerId is { } savedId && plan.AttachmentId is { } attachmentId)
        {
            try
            {
                await dependencies.Conversations.MarkAttachmentAsync(attachmentId, savedId);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                problem = error.Message;
            }
        }
        // Billed whether or not the answer could be saved.
        if (await RecordUsageAsync(usages, plan, answerId, startedAt, (long)elapsed.TotalMilliseconds) is { } failed)
        {
            problem ??= failed;
        }
        // Finished means saved: the answer and what it cost are in the database.
        Update(cardId, each => problem is null
            ? each with { MessageId = answerId, State = AnswerState.Finished }
            : each.Failing(new AnswerFailure.Storage(problem)) with { MessageId = answerId });
        await RefreshLimitCoreAsync();
    }

    /// <summary>Writes what an answer cost, page selection included; the first failure is returned.</summary>
    private async Task<string?> RecordUsageAsync(IEnumerable<TokenUsage> usages, Plan plan, long? messageId, DateTimeOffset startedAt, long milliseconds = 0)
    {
        if (conversation.Id is not { } conversationId)
        {
            return null;
        }
        var request = plan.Request;
        var entries = new List<UsageEntry>();
        if (plan.SelectionUsage is { } selection)
        {
            entries.Add(SelectionEntry(selection, conversationId, messageId, startedAt));
        }
        entries.AddRange(usages.Select(usage => UsageEntry.Create(request.Purpose.UsageStep(), request.Model.ApiId(), startedAt, milliseconds,
            Pricing.PriceOf(usage, request.Model), usage, conversationId: conversationId, messageId: messageId)));
        return await RecordAsync(entries);
    }

    private static UsageEntry SelectionEntry(TokenUsage usage, long conversationId, long? messageId, DateTimeOffset startedAt) =>
        UsageEntry.Create(UsageStep.PageSelection, ClaudeModel.Haiku.ApiId(), startedAt, 0, Pricing.PriceOf(usage, ClaudeModel.Haiku), usage,
            conversationId: conversationId, messageId: messageId);

    /// <summary>Never cancelled: a stopped answer is still billed.</summary>
    private async Task<string?> RecordAsync(IEnumerable<UsageEntry> entries)
    {
        string? problem = null;
        foreach (var entry in entries)
        {
            try
            {
                await dependencies.Usage.RecordUsageAsync(entry, CancellationToken.None);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                problem ??= error.Message;
            }
        }
        return problem;
    }

    private bool IsCurrent(Guid cardId, AnswerKind kind) => _running.TryGetValue(kind, out var running) && running.Card == cardId;

    private void Release(Guid cardId, AnswerKind kind)
    {
        if (IsCurrent(cardId, kind))
        {
            _running.Remove(kind);
        }
    }

    private void Cancel(AnswerKind kind)
    {
        if (!_running.Remove(kind, out var current))
        {
            return;
        }
        current.Stop.Cancel();
        Update(current.Card, card => card.State == AnswerState.Streaming ? card with { State = AnswerState.Stopped } : card);
    }

    private void Append(AnswerCard card)
    {
        lock (_state)
        {
            _cards.Add(card);
        }
        Changed?.Invoke();
    }

    private void Update(Guid id, Func<AnswerCard, AnswerCard> change)
    {
        lock (_state)
        {
            var index = _cards.FindIndex(card => card.Id == id);
            if (index < 0)
            {
                return;
            }
            _cards[index] = change(_cards[index]);
        }
        Changed?.Invoke();
    }

    private void SetCostError(string problem)
    {
        lock (_state)
        {
            _costError = problem;
        }
    }

    private static AnswerCard FailedCard(KeyPress press, ClaudeModel model, AnswerFailure failure) => new()
    {
        Id = Guid.NewGuid(), CreatedAt = press.PressedAt, Kind = press.Kind, Model = model, Question = "",
        State = AnswerState.Failed, Failure = failure,
    };
}
