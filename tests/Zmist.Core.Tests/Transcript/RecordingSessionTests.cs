using System.Threading.Channels;
using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcript;
using Zmist.Core.Transcription;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Transcript;

/// <summary>An audio source that plays a fixed list of chunks, then waits for stop.</summary>
public sealed class ScriptedAudioSource(Speaker channel, IReadOnlyList<AudioChunk>? chunks = null, Exception? failure = null) : IAudioSource
{
    private readonly Lock _lock = new();
    private Channel<AudioChunk>? _stream;

    public Speaker Channel { get; } = channel;

    public Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default)
    {
        if (failure is not null)
        {
            throw failure;
        }
        var stream = System.Threading.Channels.Channel.CreateUnbounded<AudioChunk>();
        foreach (var chunk in chunks ?? [])
        {
            stream.Writer.TryWrite(chunk);
        }
        lock (_lock)
        {
            _stream = stream;
        }
        return Task.FromResult(stream.Reader.ReadAllAsync(CancellationToken.None));
    }

    public Task StopAsync()
    {
        GiveUp();
        return Task.CompletedTask;
    }

    /// <summary>Delivers one more chunk after the start.</summary>
    public void Push(AudioChunk chunk)
    {
        lock (_lock)
        {
            _stream?.Writer.TryWrite(chunk);
        }
    }

    /// <summary>The device went away and could not be restarted: the stream ends before «Stop».</summary>
    public void GiveUp()
    {
        lock (_lock)
        {
            _stream?.Writer.TryComplete();
            _stream = null;
        }
    }
}

public class RecordingSessionTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private sealed record Harness(AppDatabase Database, long ConversationId, RecordingSession Session, EventLog<RecordingUpdate> Updates, Task Reader);

    private static async Task<Harness> StartAsync(IReadOnlyList<IAudioSource> sources, ISpeechProvider speech, bool start = true, Func<bool>? suppressesEcho = null)
    {
        var database = AppDatabase.InMemory();
        var conversationId = await Words.NewConversationAsync(database, Start);
        var session = new RecordingSession(
            new RecordingSession.Dependencies(sources, speech, new DatabaseUtteranceStore(database), new DatabaseUsageRecorder(database), suppressesEcho),
            conversationId, Start, new SpeechContext());
        var updates = new EventLog<RecordingUpdate>();
        var reader = Task.Run(async () =>
        {
            await foreach (var update in session.Updates)
            {
                updates.Append(update);
            }
        });
        if (start)
        {
            await session.StartAsync();
        }
        return new Harness(database, conversationId, session, updates, reader);
    }

    private static IEnumerable<RecordingProblem> Problems(Harness harness) =>
        harness.Updates.All.OfType<RecordingUpdate.Problem>().Select(problem => problem.Kind);

    [Fact]
    public async Task AScriptedCallLandsInTheDatabaseAndTheChat()
    {
        var time = new ManualTimeSource();
        var speech = new ScriptedSpeechProvider(
        [
            new ScriptedSpeechProvider.Line(Speaker.Them, "А скільки він пропрацює?") { PauseBefore = TimeSpan.FromSeconds(1) },
            new ScriptedSpeechProvider.Line(Speaker.Me, "Кілька місяців") { PauseBefore = TimeSpan.FromSeconds(1) },
        ], time, TimeSpan.FromMilliseconds(100));
        var harness = await StartAsync([new SilentAudioSource(Speaker.Them), new SilentAudioSource(Speaker.Me)], speech);
        for (var step = 0; step < 300 && harness.Updates.All.OfType<RecordingUpdate.Stored>().Count() < 2; step++)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(2);
        }
        await harness.Session.StopAsync();
        await harness.Reader;

        var stored = harness.Updates.All.OfType<RecordingUpdate.Stored>().Select(update => update.Message).ToList();
        Assert.Equal(["А скільки він пропрацює?", "Кілька місяців"], stored.Select(message => message.Text));
        Assert.Equal([Speaker.Them, Speaker.Me], stored.Select(message => message.Speaker!.Value));
        var rows = await harness.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT text FROM messages ORDER BY started_at", row => row.GetString(0)));
        Assert.Equal(["А скільки він пропрацює?", "Кілька місяців"], rows);
    }

    [Fact]
    public async Task AChannelThatCannotStartIsAProblemAndTheOtherKeepsGoing()
    {
        var refused = new AudioCaptureException(AudioCaptureFailure.PermissionMissing, "microphone access is off");
        var harness = await StartAsync(
            [new ScriptedAudioSource(Speaker.Me, failure: refused), new SilentAudioSource(Speaker.Them)],
            new ScriptedSpeechProvider([], new ManualTimeSource()));
        await WaitUntil(() => Problems(harness).Any());
        Assert.Equal([new RecordingProblem.AudioCapture(Speaker.Me, refused.Message)], Problems(harness));
        await harness.Session.StopAsync();
    }

    private sealed class NoKey : ISpeechProvider
    {
        public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default) =>
            throw new SpeechException(new SpeechError.MissingKey());
    }

    [Fact]
    public async Task WhenNoChannelStartsTheErrorIsThrownAndNothingRecords()
    {
        var harness = await StartAsync([new SilentAudioSource(Speaker.Me)], new NoKey(), start: false);
        var error = await Assert.ThrowsAsync<SpeechException>(harness.Session.StartAsync);
        Assert.IsType<SpeechError.MissingKey>(error.Error);
    }

    [Fact]
    public async Task AMicrophoneThatGivesUpDuringTheCallIsShownAndTheRecordingGoesOn()
    {
        var microphone = new ScriptedAudioSource(Speaker.Me);
        var harness = await StartAsync([new SilentAudioSource(Speaker.Them), microphone], new ScriptedSpeechProvider([], new ManualTimeSource()));
        microphone.GiveUp();
        await WaitUntil(() => Problems(harness).Contains(new RecordingProblem.MicrophoneStopped()));
        Assert.Contains(new RecordingProblem.MicrophoneStopped(), Problems(harness));
        await harness.Session.StopAsync();
    }

    [Fact]
    public async Task CallAudioThatGivesUpDuringTheCallIsShownAndTheRecordingGoesOn()
    {
        var callAudio = new ScriptedAudioSource(Speaker.Them);
        var harness = await StartAsync([callAudio, new SilentAudioSource(Speaker.Me)], new ScriptedSpeechProvider([], new ManualTimeSource()));
        callAudio.GiveUp();
        await WaitUntil(() => Problems(harness).Contains(new RecordingProblem.CallAudioStopped()));
        Assert.Contains(new RecordingProblem.CallAudioStopped(), Problems(harness));
        Assert.DoesNotContain(new RecordingProblem.MicrophoneStopped(), Problems(harness));
        await harness.Session.StopAsync();
    }

    [Fact]
    public async Task StoppingIsNotTakenForTheMicrophoneGivingUp()
    {
        var harness = await StartAsync([new ScriptedAudioSource(Speaker.Me)], new ScriptedSpeechProvider([], new ManualTimeSource()));
        await harness.Session.StopAsync();
        await harness.Reader;
        Assert.DoesNotContain(new RecordingProblem.MicrophoneStopped(), Problems(harness));
    }

    private sealed class ClosingStream(Channel<SpeechEvent> events) : ISpeechStream
    {
        public IAsyncEnumerable<SpeechEvent> Events => events.Reader.ReadAllAsync(CancellationToken.None);

        public Task SendAsync(AudioChunk chunk) => Task.CompletedTask;

        public Task FinalizePendingAsync() => Task.CompletedTask;

        public Task FinishAsync() => Task.CompletedTask;
    }

    private sealed class OneHour : ISpeechProvider
    {
        public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default)
        {
            var events = Channel.CreateUnbounded<SpeechEvent>();
            events.Writer.TryWrite(new SpeechEvent.StreamClosed(TimeSpan.FromSeconds(3_600)));
            events.Writer.TryComplete();
            return Task.FromResult<ISpeechStream>(new ClosingStream(events));
        }
    }

    [Fact]
    public async Task AClosedSonioxStreamIsBilledForItsWholeDuration()
    {
        var harness = await StartAsync([new SilentAudioSource(Speaker.Me)], new OneHour());
        await harness.Session.StopAsync();
        var entries = await harness.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM usage_log", RecordRows.ReadUsage));
        Assert.Equal([UsageStep.Transcription], entries.Select(entry => entry.Step));
        Assert.Equal(Money.FromDollars(0.12), entries[0].Price);
        Assert.Equal(3_600_000, entries[0].AudioMilliseconds);
    }

    /// <summary>Records what reached the speech service, to see what the gate and the loudspeaker rule let through.</summary>
    private sealed class ListeningSpeech : ISpeechProvider
    {
        public EventLog<(Speaker Channel, AudioChunk Chunk)> Sent { get; } = new();

        public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult<ISpeechStream>(new Stream(channel, Sent));

        private sealed class Stream(Speaker channel, EventLog<(Speaker, AudioChunk)> sent) : ISpeechStream
        {
            private readonly Channel<SpeechEvent> _events = Channel.CreateUnbounded<SpeechEvent>();

            public IAsyncEnumerable<SpeechEvent> Events => _events.Reader.ReadAllAsync(CancellationToken.None);

            public Task SendAsync(AudioChunk chunk)
            {
                sent.Append((channel, chunk));
                return Task.CompletedTask;
            }

            public Task FinalizePendingAsync() => Task.CompletedTask;

            public Task FinishAsync()
            {
                _events.Writer.TryComplete();
                return Task.CompletedTask;
            }
        }
    }

    private static short[] Tone(int milliseconds) =>
        [.. Enumerable.Range(0, milliseconds * 16).Select(index => (short)(8_000 * Math.Sin(2 * Math.PI * 440 * index / 16_000)))];

    [Fact]
    public async Task OnLoudspeakersTheMicrophoneIsSilentWhileTheOtherSideSounds()
    {
        var speech = new ListeningSpeech();
        var harness = await StartAsync(
            [new ScriptedAudioSource(Speaker.Them, [new AudioChunk(Speaker.Them, Tone(1_000), TimeSpan.Zero)]),
             new ScriptedAudioSource(Speaker.Me, [new AudioChunk(Speaker.Me, Tone(500), TimeSpan.FromMilliseconds(500))])],
            speech, suppressesEcho: () => true);
        await WaitUntil(() => speech.Sent.All.Any(sent => sent.Channel == Speaker.Them));
        await harness.Session.StopAsync();
        Assert.Contains(speech.Sent.All, sent => sent.Channel == Speaker.Them);
        Assert.DoesNotContain(speech.Sent.All, sent => sent.Channel == Speaker.Me);
    }

    [Fact]
    public async Task MovingFromHeadphonesToLoudspeakersStartsMutingTheMicrophoneMidCall()
    {
        var speech = new ListeningSpeech();
        var loudspeakers = false;
        var them = new ScriptedAudioSource(Speaker.Them);
        var me = new ScriptedAudioSource(Speaker.Me);
        var harness = await StartAsync([them, me], speech, suppressesEcho: () => Volatile.Read(ref loudspeakers));
        bool VoicedFromMe(TimeSpan from, TimeSpan to) =>
            speech.Sent.All.Any(sent => sent.Channel == Speaker.Me && sent.Chunk.CapturedAt >= from && sent.Chunk.CapturedAt < to && VoiceActivityGate.IsVoiced(sent.Chunk.Samples));
        them.Push(new AudioChunk(Speaker.Them, Tone(1_000), TimeSpan.Zero));
        await WaitUntil(() => speech.Sent.All.Any(sent => sent.Channel == Speaker.Them));
        me.Push(new AudioChunk(Speaker.Me, Tone(500), TimeSpan.FromMilliseconds(500)));
        await WaitUntil(() => VoicedFromMe(TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.True(VoicedFromMe(TimeSpan.Zero, TimeSpan.FromSeconds(1)), "on headphones the microphone is heard");

        Volatile.Write(ref loudspeakers, true);
        them.Push(new AudioChunk(Speaker.Them, Tone(1_000), TimeSpan.FromSeconds(4)));
        await WaitUntil(() => speech.Sent.All.Any(sent => sent.Channel == Speaker.Them && sent.Chunk.CapturedAt >= TimeSpan.FromSeconds(4)));
        me.Push(new AudioChunk(Speaker.Me, Tone(500), TimeSpan.FromSeconds(4.5)));
        me.Push(new AudioChunk(Speaker.Me, Tone(500), TimeSpan.FromSeconds(10)));
        await WaitUntil(() => VoicedFromMe(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(11)));
        await harness.Session.StopAsync();
        Assert.True(VoicedFromMe(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(11)), "after the tail the microphone is heard again");
        Assert.False(VoicedFromMe(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5)), "on loudspeakers their voice is not written as mine");
    }

    [Fact]
    public async Task OnHeadphonesTheMicrophoneIsNeverMuted()
    {
        var speech = new ListeningSpeech();
        var harness = await StartAsync(
            [new ScriptedAudioSource(Speaker.Them, [new AudioChunk(Speaker.Them, Tone(1_000), TimeSpan.Zero)]),
             new ScriptedAudioSource(Speaker.Me, [new AudioChunk(Speaker.Me, Tone(500), TimeSpan.FromMilliseconds(500))])],
            speech, suppressesEcho: () => false);
        await WaitUntil(() => speech.Sent.All.Any(sent => sent.Channel == Speaker.Me));
        await harness.Session.StopAsync();
        Assert.Contains(speech.Sent.All, sent => sent.Channel == Speaker.Me);
    }
    private sealed class FinishCountingSpeech : ISpeechProvider
    {
        public EventLog<Speaker> Finished { get; } = new();

        public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult<ISpeechStream>(new Stream(channel, Finished));

        private sealed class Stream(Speaker channel, EventLog<Speaker> finished) : ISpeechStream
        {
            private readonly Channel<SpeechEvent> _events = Channel.CreateUnbounded<SpeechEvent>();

            public IAsyncEnumerable<SpeechEvent> Events => _events.Reader.ReadAllAsync(CancellationToken.None);

            public Task SendAsync(AudioChunk chunk) => Task.CompletedTask;

            public Task FinalizePendingAsync() => Task.CompletedTask;

            public Task FinishAsync()
            {
                finished.Append(channel);
                _events.Writer.TryComplete();
                return Task.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task ASourceThatCannotStartClosesItsBilledSpeechStream()
    {
        var speech = new FinishCountingSpeech();
        var refused = new AudioCaptureException(AudioCaptureFailure.NoDevice, "no microphone");
        var harness = await StartAsync([new ScriptedAudioSource(Speaker.Me, failure: refused), new SilentAudioSource(Speaker.Them)], speech);
        Assert.Equal([Speaker.Me], speech.Finished.All);
        await harness.Session.StopAsync();
    }
}
