using System.Threading.Channels;
using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Keys;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcription;

/// <summary><see cref="ISpeechProvider"/> on Soniox <c>stt-rt-v6</c>.</summary>
public sealed class SonioxSpeechProvider(IKeyVault vault, IWebSocketConnector connector, ITimeSource? time = null) : ISpeechProvider
{
    private readonly ITimeSource _time = time ?? new ContinuousTimeSource();

    public async Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default)
    {
        var key = vault.ReadSecret(SecretKind.SonioxApiKey) ?? throw new SpeechException(new SpeechError.MissingKey());
        var configuration = new SonioxSession.Configuration(connector, key, SonioxStartRequest.Encode(context), _time, SonioxEndpoints.Realtime);
        var stream = new SonioxSpeechStream(configuration);
        try
        {
            await stream.StartAsync();
        }
        catch (WebSocketClosedException error)
        {
            // No network or a refused connection: say it is Soniox, so the chat does not blame the microphone.
            throw new SpeechException(new SpeechError.ServiceUnavailable(error.Message));
        }
        return stream;
    }
}

/// <summary>
/// One channel for the whole call. Soniox caps a stream at 300 minutes, so a new session takes
/// over at a pause after <see cref="Budgets.SonioxStreamRollover"/>; the old one finishes its last
/// words in the background.
/// </summary>
public sealed class SonioxSpeechStream : ISpeechStream
{
    private readonly SerialExecutor _actor = new();
    private readonly Channel<SpeechEvent> _events = Channel.CreateUnbounded<SpeechEvent>();
    private readonly SonioxSession.Configuration _configuration;
    private SonioxSession _current;
    private TimeSpan _currentStartedAt;
    private readonly List<SonioxSession> _retiring = [];

    public SonioxSpeechStream(SonioxSession.Configuration configuration)
    {
        _configuration = configuration;
        _current = NewSession();
    }

    public IAsyncEnumerable<SpeechEvent> Events => _events.Reader.ReadAllAsync(CancellationToken.None);

    private SonioxSession NewSession() => new(_configuration, speechEvent => _events.Writer.TryWrite(speechEvent));

    public Task StartAsync() => _actor.RunAsync(async () =>
    {
        await _current.StartAsync();
        _currentStartedAt = _configuration.Time.Now();
    });

    public Task SendAsync(AudioChunk chunk) => _actor.RunAsync(async () =>
    {
        if (Age >= Budgets.SonioxStreamForcedRollover)
        {
            await RollOverAsync();
        }
        await _current.SendAsync(chunk);
    });

    /// <summary>The gate just closed: a pause, the right moment to roll over.</summary>
    public Task FinalizePendingAsync() => _actor.RunAsync(async () =>
    {
        await _current.FinalizePendingAsync();
        if (Age >= Budgets.SonioxStreamRollover)
        {
            await RollOverAsync();
        }
    });

    public Task FinishAsync() => _actor.RunAsync(async () =>
    {
        await _current.FinishAsync();
        foreach (var session in _retiring)
        {
            await session.FinishAsync();
        }
        _retiring.Clear();
        _events.Writer.TryComplete();
    });

    private TimeSpan Age => _configuration.Time.Now() - _currentStartedAt;

    private async Task RollOverAsync()
    {
        var next = NewSession();
        try
        {
            await next.StartAsync();
        }
        catch (WebSocketClosedException)
        {
            return;
        }
        var old = _current;
        _current = next;
        _currentStartedAt = _configuration.Time.Now();
        _retiring.Add(old);
        _ = old.FinishAsync();
    }
}
