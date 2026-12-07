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

/// <summary>Speech whose streams open only when the test lets them, if gated, and that remembers which streams were finished.</summary>
public sealed class GatedSpeechProvider(bool gated) : ISpeechProvider
{
    public ManualTimeSource Gate { get; } = new();
    public EventLog<Speaker> Finished { get; } = new();

    public async Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default)
    {
        if (gated)
        {
            await Gate.SleepAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        }
        return new Stream(channel, Finished);
    }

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

/// <summary>An audio source that starts only when the test lets it, if gated, and says whether it is still capturing.</summary>
public sealed class GatedAudioSource(Speaker channel, bool gated) : IAudioSource
{
    private readonly Lock _lock = new();
    private Channel<AudioChunk>? _stream;
    private int _starts;

    public Speaker Channel { get; } = channel;
    public ManualTimeSource Gate { get; } = new();

    public bool IsCapturing
    {
        get
        {
            lock (_lock)
            {
                return _stream is not null;
            }
        }
    }

    public int StartCount
    {
        get
        {
            lock (_lock)
            {
                return _starts;
            }
        }
    }

    public async Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _starts += 1;
        }
        if (gated)
        {
            await Gate.SleepAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        }
        var stream = System.Threading.Channels.Channel.CreateUnbounded<AudioChunk>();
        lock (_lock)
        {
            _stream = stream;
        }
        return stream.Reader.ReadAllAsync(CancellationToken.None);
    }

    public Task StopAsync()
    {
        lock (_lock)
        {
            _stream?.Writer.TryComplete();
            _stream = null;
        }
        return Task.CompletedTask;
    }
}

public class StopWhileStartingTests
{
    private static RecordingSession Session(GatedAudioSource source, GatedSpeechProvider speech)
    {
        var database = AppDatabase.InMemory();
        return new RecordingSession(
            new RecordingSession.Dependencies([source], speech, new DatabaseUtteranceStore(database), new DatabaseUsageRecorder(database)),
            1, DateTimeOffset.UtcNow, new SpeechContext());
    }

    [Fact]
    public async Task AStopWhileTheSpeechStreamOpensClosesItAndStartsNoSound()
    {
        var speech = new GatedSpeechProvider(gated: true);
        var source = new GatedAudioSource(Speaker.Me, gated: false);
        var session = Session(source, speech);
        var starting = session.StartAsync();
        await WaitUntil(() => speech.Gate.SleeperCount == 1);
        var stopping = session.StopAsync();
        speech.Gate.Advance(TimeSpan.FromSeconds(1));
        await starting;
        await stopping;
        Assert.Equal([Speaker.Me], speech.Finished.All);
        Assert.Equal(0, source.StartCount);
        Assert.False(source.IsCapturing);
    }

    [Fact]
    public async Task AStopWhileTheSoundStartsStopsTheSoundAndClosesTheStream()
    {
        var speech = new GatedSpeechProvider(gated: false);
        var source = new GatedAudioSource(Speaker.Me, gated: true);
        var session = Session(source, speech);
        var starting = session.StartAsync();
        await WaitUntil(() => source.Gate.SleeperCount == 1);
        var stopping = session.StopAsync();
        source.Gate.Advance(TimeSpan.FromSeconds(1));
        await starting;
        await stopping;
        Assert.Equal([Speaker.Me], speech.Finished.All);
        Assert.False(source.IsCapturing);
    }
}
