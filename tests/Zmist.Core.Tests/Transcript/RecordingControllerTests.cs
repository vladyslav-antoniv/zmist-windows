using Zmist.Core.Answers;
using Zmist.Core.AudioCapture;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcript;
using Zmist.Core.Transcription;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Transcript;

internal static class Recording
{
    public static RecordingController Controller(AppDatabase database, IReadOnlyList<IAudioSource> sources, ISpeechProvider speech,
        AnswerEnvironment? answers = null) =>
        new(new DatabaseConversationStore(database),
            () => new RecordingSession.Dependencies(sources, speech, new DatabaseUtteranceStore(database), new DatabaseUsageRecorder(database)),
            answers);

    public static AnswerEnvironment Environment(AppDatabase database, IAnswerProvider provider, ISettingsStore? settings = null,
        Func<Space, AnswerContext>? context = null) =>
        new(provider, new DatabaseUsageRecorder(database), new DatabaseCostLedger(database), settings ?? new InMemorySettingsStore(),
            new DatabaseConversationStore(database), database)
        {
            Materials = context is null ? null : new FixedContext(context),
            Zone = TimeZoneInfo.Utc,
        };

    public static async Task<Space> SpaceAsync(AppDatabase database, string otherSideName = "", bool pregenerate = false) =>
        await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "Навчання", Icon = SpaceIcon.Book, OtherSideName = otherSideName, Pregenerate = pregenerate });

    public static async Task PlayAsync(ManualTimeSource time, Func<bool> done)
    {
        for (var step = 0; step < 300 && !done(); step++)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(2);
        }
    }

    /// <summary>Answers' context only, for tests that need materials in the Haiku prefix.</summary>
    private sealed class FixedContext(Func<Space, AnswerContext> context) : IMaterialAnswerSource
    {
        public Task<AnswerContext> ContextAsync(Space space, long conversationId, CancellationToken cancellationToken = default) => Task.FromResult(context(space));

        public Task<IReadOnlyList<ContentBlock>> QuickPagesAsync(string question, Space space, long conversationId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ContentBlock>>([]);

        public Task<DetailedPages> DetailedPagesAsync(string question, ConversationWindow window, DateTimeOffset callStart, Space space, long conversationId,
            IReadOnlyList<PageTag>? reusedTags, bool wider, CancellationToken cancellationToken = default) => Task.FromResult(new DetailedPages([], [], [], null, 0));

        public Task<IReadOnlyList<ContentBlock>> OpenPagesAsync(IReadOnlyList<PageTag> tags, Space space, long conversationId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ContentBlock>>([]);

        public Task<IReadOnlyList<ContentBlock>> SearchPagesAsync(string query, Space space, long conversationId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ContentBlock>>([]);
    }
}

public class RecordingControllerTests
{
    [Fact]
    public async Task AScriptedCallLandsInTheDatabaseAndTheChat()
    {
        using var database = AppDatabase.InMemory();
        var space = await Recording.SpaceAsync(database);
        var time = new ManualTimeSource();
        var speech = new ScriptedSpeechProvider(
        [
            new ScriptedSpeechProvider.Line(Speaker.Them, "А скільки він пропрацює?") { PauseBefore = TimeSpan.FromSeconds(1) },
            new ScriptedSpeechProvider.Line(Speaker.Me, "Кілька місяців") { PauseBefore = TimeSpan.FromSeconds(1) },
        ], time, TimeSpan.FromMilliseconds(100));
        var recording = Recording.Controller(database, [new SilentAudioSource(Speaker.Them), new SilentAudioSource(Speaker.Me)], speech);
        var model = await recording.StartRecordingAsync(space, "Захист", recordOnly: false, "Them");
        Assert.NotNull(model);
        await Recording.PlayAsync(time, () => model.Messages.Count >= 2);
        await recording.StopRecordingAsync();
        Assert.Equal(["А скільки він пропрацює?", "Кілька місяців"], model.Messages.Select(message => message.Text));
        Assert.Equal([Speaker.Them, Speaker.Me], model.Messages.Select(message => message.Speaker!.Value));
        var stored = await new DatabaseConversationStore(database).MessagesAsync(model.Conversation.Id!.Value);
        Assert.Equal(["А скільки він пропрацює?", "Кілька місяців"], stored.Select(message => message.Text));
        var ended = await new DatabaseConversationStore(database).ConversationAsync(model.Conversation.Id!.Value);
        Assert.NotNull(ended.EndedAt);
    }

    [Fact]
    public async Task AChannelThatCannotStartIsAProblemAndTheOtherKeepsGoing()
    {
        using var database = AppDatabase.InMemory();
        var refused = new AudioCaptureException(AudioCaptureFailure.PermissionMissing, "microphone access is off");
        var recording = Recording.Controller(database, [new ScriptedAudioSource(Speaker.Me, failure: refused), new SilentAudioSource(Speaker.Them)],
            new ScriptedSpeechProvider([], new ManualTimeSource()));
        var model = await recording.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: false, "Them");
        Assert.NotNull(model);
        await WaitUntil(() => model.Problems.Any(problem => problem is RecordingProblem.AudioCapture));
        Assert.Contains(new RecordingProblem.AudioCapture(Speaker.Me, refused.Message), model.Problems);
        Assert.True(model.IsRecording);
        await recording.StopRecordingAsync();
    }

    private sealed class NoKey : ISpeechProvider
    {
        public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default) =>
            throw new SpeechException(new SpeechError.MissingKey());
    }

    [Fact]
    public async Task WhenNoChannelStartsTheErrorIsShownAndNothingRecords()
    {
        using var database = AppDatabase.InMemory();
        var recording = Recording.Controller(database, [new SilentAudioSource(Speaker.Me)], new NoKey());
        var model = await recording.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: false, "Them");
        Assert.Null(model);
        Assert.NotNull(recording.StartError);
        Assert.False(recording.IsRecording);
    }

    [Fact]
    public async Task ASecondStartWhileRecordingStartsNothing()
    {
        using var database = AppDatabase.InMemory();
        var space = await Recording.SpaceAsync(database);
        var recording = Recording.Controller(database, [new SilentAudioSource(Speaker.Me)], new ScriptedSpeechProvider([], new ManualTimeSource()));
        var first = await recording.StartRecordingAsync(space, "a", recordOnly: false, "Them");
        var second = await recording.StartRecordingAsync(space, "b", recordOnly: false, "Them");
        Assert.Same(first, second);
        Assert.Equal(1, await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM conversations")));
        await recording.StopRecordingAsync();
    }

    [Fact]
    public async Task ASecondRecordingInOneLaunchStarts()
    {
        using var database = AppDatabase.InMemory();
        var space = await Recording.SpaceAsync(database);
        var recording = Recording.Controller(database, [new SilentAudioSource(Speaker.Me)], new ScriptedSpeechProvider([], new ManualTimeSource()));
        var first = await recording.StartRecordingAsync(space, "a", recordOnly: true, "Them");
        await recording.StopRecordingAsync();
        var second = await recording.StartRecordingAsync(space, "b", recordOnly: true, "Them");
        Assert.NotSame(first, second);
        Assert.True(second?.IsRecording);
        await recording.StopRecordingAsync();
    }

    [Fact]
    public async Task ARecordingCallsTheOtherSideByTheSpacesName()
    {
        using var database = AppDatabase.InMemory();
        var recording = Recording.Controller(database, [new SilentAudioSource(Speaker.Them)], new ScriptedSpeechProvider([]));
        var model = await recording.StartRecordingAsync(await Recording.SpaceAsync(database, otherSideName: "Викладач"), "", recordOnly: true, "Them");
        Assert.Equal("Викладач", model?.OtherSideLabel);
        await recording.StopRecordingAsync();
    }

    [Fact]
    public async Task AStopPressedWhileStartingWaitsForTheStartThenStops()
    {
        using var database = AppDatabase.InMemory();
        var space = await Recording.SpaceAsync(database);
        var speech = new GatedSpeechProvider(gated: true);
        var source = new GatedAudioSource(Speaker.Me, gated: false);
        var recording = Recording.Controller(database, [source], speech);
        var starting = Task.Run(() => recording.StartRecordingAsync(space, "", recordOnly: true, "Them"));
        await WaitUntil(() => speech.Gate.SleeperCount == 1);
        var stopping = Task.Run(() => recording.StopRecordingAsync());
        await Task.Delay(20);
        Assert.False(stopping.IsCompleted, "the stop waits while the start is on its way");
        speech.Gate.Advance(TimeSpan.FromSeconds(1));
        await stopping;
        // Read from the tasks themselves: notes written after each await would race on the thread pool.
        Assert.True(starting.IsCompleted, "the start finished before the stop did");
        await starting;
        Assert.False(recording.IsRecording);
        Assert.Equal([Speaker.Me], speech.Finished.All);
        Assert.False(source.IsCapturing);
        Assert.Equal(1, await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM conversations WHERE ended_at IS NOT NULL")));
    }
}

/// <summary>Guardrail «Nothing is generated without a key press» (CLAUDE.md).</summary>
public class KeyPressGuardrailTests
{
    private static async Task<FakeAnswerProvider> RunScriptedCallAsync(bool recordOnly, bool materials)
    {
        using var database = AppDatabase.InMemory();
        // The stored pre-generation switch is on: no spec lets it generate anything yet.
        var space = await Recording.SpaceAsync(database, pregenerate: true);
        var provider = new FakeAnswerProvider([new FakeAnswerProvider.Script.Answer("warm", new TokenUsage(CacheWrite1hTokens: 3_000))]);
        var bigMaterial = new ContentBlock.Text("⟦f1:1⟧ …", new TokenWeight.Counted(3_000));
        var environment = Recording.Environment(database, provider, context: each => new AnswerContext(each, [], materials ? [bigMaterial] : [], [], []));
        var time = new ManualTimeSource();
        var speech = new ScriptedSpeechProvider(
        [
            new ScriptedSpeechProvider.Line(Speaker.Them, "А скільки він пропрацює без заряджання?") { PauseBefore = TimeSpan.FromSeconds(1) },
            new ScriptedSpeechProvider.Line(Speaker.Them, "І чому саме STM32?") { PauseBefore = TimeSpan.FromSeconds(3) },
        ], time, TimeSpan.FromMilliseconds(100));
        var controller = Recording.Controller(database, [new SilentAudioSource(Speaker.Them)], speech, environment);
        var model = await controller.StartRecordingAsync(space, "", recordOnly, "Them");
        Assert.NotNull(model);
        await Recording.PlayAsync(time, () => model.Messages.Count >= 2);
        await Task.Delay(20);
        await controller.StopRecordingAsync();
        Assert.Equal(2, model.Messages.Count);
        return provider;
    }

    [Fact]
    public async Task AWholeCallWithQuestionsSendsNoAnswerRequestWithoutAKeyPress()
    {
        var provider = await RunScriptedCallAsync(recordOnly: false, materials: true);
        Assert.DoesNotContain(provider.Requests, request => request.Purpose is RequestPurpose.QuickAnswer or RequestPurpose.DetailedAnswer or RequestPurpose.PageSelection);
        // The one automatic request the spec allows at the start: the warm-up.
        Assert.Equal([RequestPurpose.CacheWarm], provider.Requests.Select(request => request.Purpose));
    }

    [Fact]
    public async Task RecordOnlySendsNothingAtAll()
    {
        Assert.Empty((await RunScriptedCallAsync(recordOnly: true, materials: true)).Requests);
    }

    [Fact]
    public async Task APrefixTooSmallToCacheIsNotWarmed()
    {
        Assert.Empty((await RunScriptedCallAsync(recordOnly: false, materials: false)).Requests);
    }
}

/// <summary>Rows of 1.0 spec §6.3 «Edge cases» that live in recording.</summary>
public class EdgeCaseTests
{
    private static (RecordingController, ManualTimeSource) Recorder(AppDatabase database, IReadOnlyList<ScriptedSpeechProvider.Line> lines, ISettingsStore? settings = null)
    {
        var time = new ManualTimeSource();
        var speech = new ScriptedSpeechProvider(lines, time, TimeSpan.FromMilliseconds(100));
        var environment = Recording.Environment(database, new FakeAnswerProvider([]), settings);
        return (Recording.Controller(database, [new SilentAudioSource(Speaker.Them), new SilentAudioSource(Speaker.Me)], speech, environment), time);
    }

    [Fact]
    public async Task ThirtySecondsWithoutTheOtherSideShowsTheHint()
    {
        using var database = AppDatabase.InMemory();
        var (controller, _) = Recorder(database, []);
        var model = (await controller.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: true, "Them"))!;
        model.CheckOtherSide(model.Conversation.StartedAt.AddSeconds(29));
        Assert.DoesNotContain(new RecordingProblem.OtherSideSilent(), model.Problems);
        model.CheckOtherSide(model.Conversation.StartedAt.AddSeconds(31));
        Assert.Contains(new RecordingProblem.OtherSideSilent(), model.Problems);
        await controller.StopRecordingAsync();
    }

    [Fact]
    public async Task TheHintGoesAwayAndStaysAwayOnceTheOtherSideSpeaks()
    {
        using var database = AppDatabase.InMemory();
        var (controller, time) = Recorder(database, [new ScriptedSpeechProvider.Line(Speaker.Them, "Почнімо захист.") { PauseBefore = TimeSpan.FromSeconds(1) }]);
        var model = (await controller.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: true, "Them"))!;
        model.CheckOtherSide(model.Conversation.StartedAt.AddSeconds(31));
        Assert.Contains(new RecordingProblem.OtherSideSilent(), model.Problems);
        await Recording.PlayAsync(time, () => model.Messages.Count > 0);
        Assert.DoesNotContain(new RecordingProblem.OtherSideSilent(), model.Problems);
        model.CheckOtherSide(model.Conversation.StartedAt.AddSeconds(120));
        Assert.DoesNotContain(new RecordingProblem.OtherSideSilent(), model.Problems);
        await controller.StopRecordingAsync();
    }

    [Fact]
    public async Task TheOtherSidesWordsComingBackThroughTheMicrophoneAreAnEcho()
    {
        using var database = AppDatabase.InMemory();
        var (controller, time) = Recorder(database,
        [
            new ScriptedSpeechProvider.Line(Speaker.Them, "А скільки він пропрацює без заряджання?") { PauseBefore = TimeSpan.FromSeconds(1) },
            new ScriptedSpeechProvider.Line(Speaker.Me, "скільки він пропрацює без заряджання") { PauseBefore = TimeSpan.FromMilliseconds(200) },
        ]);
        var model = (await controller.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: true, "Them"))!;
        await Recording.PlayAsync(time, () => model.Messages.Count == 2);
        Assert.Contains(new RecordingProblem.Echo(), model.Problems);
        await controller.StopRecordingAsync();
    }

    [Fact]
    public async Task TheShareAWindowReminderShowsAtTheFirstRecordingOnly()
    {
        using var database = AppDatabase.InMemory();
        var settings = new InMemorySettingsStore();
        var (first, _) = Recorder(database, [], settings);
        var model = (await first.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: true, "Them"))!;
        Assert.Contains(new RecordingProblem.ShareAWindow(), model.Problems);
        await first.StopRecordingAsync();
        var (second, _) = Recorder(database, [], settings);
        var next = (await second.StartRecordingAsync(await Recording.SpaceAsync(database), "", recordOnly: true, "Them"))!;
        Assert.DoesNotContain(new RecordingProblem.ShareAWindow(), next.Problems);
        await second.StopRecordingAsync();
    }
}

/// <summary>What the floating panel shows over a presentation (screen 10).</summary>
public class FloatingLinesTests
{
    private const string Question = "Яке живлення у цієї схеми?";

    private static async Task<ConversationModel> ModelAsync(params FakeAnswerProvider.Script[] scripts)
    {
        var database = AppDatabase.InMemory();
        var space = await Recording.SpaceAsync(database);
        var store = new DatabaseConversationStore(database);
        var conversation = await store.StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
        await store.InsertMessageAsync(new StoredMessage
        {
            ConversationId = conversation.Id!.Value, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = Question,
            StartedAt = DateTimeOffset.UtcNow, EndedAt = DateTimeOffset.UtcNow,
        });
        var model = new ConversationModel(conversation, store, "Them")
        {
            Answers = new AnswerCoordinator(conversation, new AnswerDependencies(new FakeAnswerProvider(scripts), store, new DatabaseUsageRecorder(database),
                new DatabaseCostLedger(database), new InMemorySettingsStore(), _ => Task.FromResult(new AnswerContext(space)))),
        };
        await model.LoadHistoryAsync();
        return model;
    }

    private static async Task AskAsync(ConversationModel model, string streamed)
    {
        await model.AskFromHotkeyAsync(AnswerKind.Quick, DateTimeOffset.UtcNow);
        await WaitUntil(() => model.Answers?.Cards.FirstOrDefault()?.Text == streamed);
    }

    [Fact]
    public async Task WithoutAnswersTheQuestionIsShownAndThereIsNoTextToSay()
    {
        var model = await ModelAsync();
        Assert.Equal((Question, (string?)null), model.FloatingLines);
    }

    [Fact]
    public async Task UntilTheSayPartIsWrittenTheMainPartIsShownWithoutTags()
    {
        const string streamed = "Живлення від мережі 12 В. ⟦f1:2⟧\nSA";
        var model = await ModelAsync(new FakeAnswerProvider.Script.Hang(streamed));
        await AskAsync(model, streamed);
        Assert.Equal((Question, (string?)"Живлення від мережі 12 В."), model.FloatingLines);
        await model.Answers!.StopAllAsync();
    }

    [Fact]
    public async Task WhileStreamingOnceTheSayPartIsWrittenOnlyItIsShownWithoutTags()
    {
        const string streamed = "Живлення від мережі 12 В. ⟦f1:2⟧\n**SAY:** Схема живиться від дванадцяти вольт. ⟦f1:";
        var model = await ModelAsync(new FakeAnswerProvider.Script.Hang(streamed));
        await AskAsync(model, streamed);
        Assert.Equal("Схема живиться від дванадцяти вольт.", model.FloatingLines.Answer);
        await model.Answers!.StopAllAsync();
    }

    [Fact]
    public async Task AFinishedAnswerShowsItsSayPart()
    {
        var model = await ModelAsync(new FakeAnswerProvider.Script.Answer("Живлення 12 В. ⟦f1:2⟧\nSAY: Дванадцять вольт.", new TokenUsage(InputTokens: 1)));
        await model.AskFromHotkeyAsync(AnswerKind.Quick, DateTimeOffset.UtcNow);
        await WaitUntil(() => model.Answers?.Cards.FirstOrDefault()?.State == AnswerState.Finished);
        Assert.Equal("Дванадцять вольт.", model.FloatingLines.Answer);
    }
}
