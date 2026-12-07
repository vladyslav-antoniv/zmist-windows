using Zmist.Core.Answers;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcription;

namespace Zmist.Core.Transcript;

/// <summary>The one recording the app may have at a time, shared by the window and the notification-area icon (screens 6 and 16).</summary>
public sealed class RecordingController(IConversationStore conversations, Func<RecordingSession.Dependencies> makeDependencies, AnswerEnvironment? answers = null)
{
    private readonly SerialExecutor _actor = new();
    private readonly List<(Task Work, CancellationTokenSource Stop)> _background = [];
    private readonly List<TaskCompletionSource> _stopWaiters = [];
    private bool _isStarting;

    public ConversationModel? Active { get; private set; }
    public string? StartError { get; private set; }

    public event Action? Changed;

    public bool IsRecording => Active?.IsRecording == true;

    /// <summary>Answers for any conversation, recording or not: typed questions work without a call (1.0 spec §1.1).</summary>
    public AnswerCoordinator? MakeAnswerCoordinator(Conversation conversation, Space space) =>
        answers is not null && conversation.Id is { } id ? new AnswerCoordinator(conversation, answers.Dependencies(space, id)) : null;

    /// <summary>
    /// Creates the conversation and starts both channels. A second call while starting or recording
    /// does nothing and returns what is there.
    /// </summary>
    public Task<ConversationModel?> StartRecordingAsync(Space space, string topic, bool recordOnly, string otherSideDefaultLabel, IReadOnlyList<string>? terms = null) =>
        _actor.RunAsync(async () =>
        {
            // A conversation that has ended stays on screen until the next one starts; it must not block that start.
            if (Active is { } current)
            {
                if (current.IsRecording)
                {
                    return current;
                }
                Active = null;
            }
            if (_isStarting || space.Id is not { } spaceId)
            {
                return null;
            }
            _isStarting = true;
            try
            {
                return await StartCoreAsync(space, spaceId, topic, recordOnly, otherSideDefaultLabel, terms ?? []);
            }
            finally
            {
                _isStarting = false;
                var waiters = _stopWaiters.ToList();
                _stopWaiters.Clear();
                waiters.ForEach(waiter => waiter.TrySetResult());
                Changed?.Invoke();
            }
        });

    private async Task<ConversationModel?> StartCoreAsync(Space space, long spaceId, string topic, bool recordOnly, string otherSideDefaultLabel, IReadOnlyList<string> terms)
    {
        var start = answers?.Now() ?? DateTimeOffset.UtcNow;
        try
        {
            var conversation = await conversations.StartConversationAsync(spaceId, topic, start, recordOnly);
            if (conversation.Id is not { } conversationId)
            {
                return null;
            }
            var model = new ConversationModel(conversation, conversations, space.OtherSideLabel(otherSideDefaultLabel), recordOnly);
            Active = model;
            var dependencies = makeDependencies();
            var session = new RecordingSession(dependencies, conversationId, start,
                new SpeechContext { Terms = terms, Topic = topic, Description = space.Description });
            model.Attach(session, dependencies.Sources.Count);
            model.Answers = MakeAnswerCoordinator(conversation, space);
            await session.StartAsync();
            StartError = null;
            // A «Stop» is waiting: nothing to start only to cancel at once.
            if (_stopWaiters.Count > 0)
            {
                return model;
            }
            RemindToShareAWindow(model);
            WatchTheOtherSide(model);
            if (!recordOnly)
            {
                StartBackgroundWork(model, space, conversationId, start);
            }
            return model;
        }
        catch (Exception error) when (error is SpeechException or AudioCapture.AudioCaptureException or Microsoft.Data.Sqlite.SqliteException)
        {
            StartError = error.Message;
            if (Active is { } failed)
            {
                await failed.StopRecordingAsync(DateTimeOffset.UtcNow);
            }
            Active = null;
            return null;
        }
    }

    /// <summary>«Stop». Pressed while starting, it waits for the start, then stops.</summary>
    public Task StopRecordingAsync() => _actor.RunAsync(async () =>
    {
        if (_isStarting)
        {
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopWaiters.Add(waiter);
            await waiter.Task;
        }
        if (Active is not { } model)
        {
            return;
        }
        foreach (var (_, stop) in _background)
        {
            await stop.CancelAsync();
        }
        await Task.WhenAll(_background.Select(entry => entry.Work));
        _background.Clear();
        if (model.Answers is { } coordinator)
        {
            await coordinator.StopAllAsync();
        }
        await model.StopRecordingAsync(answers?.Now() ?? DateTimeOffset.UtcNow);
        // The streams' cost moved from the live estimate into the log when they closed: read it again.
        if (model.Answers is { } refreshed)
        {
            await refreshed.RefreshLimitAsync();
        }
        Changed?.Invoke();
    });

    /// <summary>Leaves the finished conversation's screen.</summary>
    public Task CloseConversationAsync() => _actor.Run(() =>
    {
        if (Active?.IsRecording != true)
        {
            Active = null;
            Changed?.Invoke();
        }
    });

    /// <summary>
    /// The two automatic requests the spec allows, both skipped in «Record only»: warming the Haiku
    /// cache and refreshing the rolling summary.
    /// </summary>
    private void StartBackgroundWork(ConversationModel model, Space space, long conversationId, DateTimeOffset start)
    {
        if (answers is not { } environment)
        {
            return;
        }
        Background(async stop =>
        {
            try
            {
                var context = await environment.ContextAsync(space, conversationId, stop);
                await new CacheWarmer(environment.Provider, environment.Usage).WarmAsync(context, conversationId, stop);
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                // A failed warm-up costs speed, not answers: a banner, and the call goes on.
                model.Report(new RecordingProblem.BackgroundRequest(error.Message));
            }
        });
        var summarizer = new RollingSummarizer(new HaikuSummaryWriter(environment.Provider, environment.Usage, conversationId), environment.Database, conversationId, start);
        Background(async stop =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Budgets.SummaryCheckInterval, stop);
                    await summarizer.RefreshIfDueAsync(environment.Now(), stop);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    model.Report(new RecordingProblem.BackgroundRequest(error.Message));
                }
            }
        });
    }

    /// <summary>Once ever, at the first recording. If settings cannot be read, the reminder shows again next time rather than never.</summary>
    private void RemindToShareAWindow(ConversationModel model)
    {
        if (answers?.Settings is not { } settings)
        {
            return;
        }
        try
        {
            var current = settings.LoadSettings();
            if (current.ShareWindowReminderShown)
            {
                return;
            }
            model.Report(new RecordingProblem.ShareAWindow());
            settings.SaveSettings(current with { ShareWindowReminderShown = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            model.Report(new RecordingProblem.ShareAWindow());
        }
    }

    /// <summary>Local and free, so it runs in «Record only» too.</summary>
    private void WatchTheOtherSide(ConversationModel model) => Background(async stop =>
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Budgets.OtherSideSilenceCheckInterval, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            model.CheckOtherSide(DateTimeOffset.UtcNow);
        }
    });

    private void Background(Func<CancellationToken, Task> work)
    {
        var stop = new CancellationTokenSource();
        _background.Add((Task.Run(() => work(stop.Token)), stop));
    }
}
