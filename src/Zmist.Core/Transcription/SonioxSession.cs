using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Diagnostics;

namespace Zmist.Core.Transcription;

/// <summary>
/// One channel's transcription on Soniox, kept alive across dropped connections
/// (1.0 spec §2.3 «Reconnect»).
/// <code>
///  streaming ──drop / late pong──▶ recovering ──reconnected──▶ streaming
///                                     │  refused, or window over
///                                     └──▶ new Soniox stream, unfinished audio resent
///  finish(): empty frame ──▶ … ──finished response──▶ closed
/// </code>
/// Soniox's reconnect replays the responses we missed and says which of our messages it got, so
/// nothing is lost or repeated. When it refuses, a new stream gets the audio after the last final
/// word: the open utterance is transcribed again, the final words are not. All state is touched
/// on one <see cref="SerialExecutor"/>, like the Mac's actor.
/// </summary>
public sealed class SonioxSession
{
    public enum SessionPhase
    {
        Idle,
        Streaming,
        Recovering,
        Closed,
    }

    public sealed record Configuration(IWebSocketConnector Connector, string ApiKey, string StartRequest, ITimeSource Time, Uri Endpoint);

    private readonly SerialExecutor _actor = new();
    private readonly Configuration _configuration;
    private readonly Action<SpeechEvent> _emit;

    private SessionPhase _phase = SessionPhase.Idle;
    private bool _isFinishing;
    private IWebSocketConnection? _connection;
    private int _generation;
    private SonioxSendBuffer _buffer = new();
    /// <summary>The highest buffer number handed to the current connection.</summary>
    private int _transmittedUpTo;
    private StreamTimeline _timeline = new();
    private string? _reconnectToken;
    private Uri? _reconnectUrl;
    private int _lastSeq;
    private int _nextPingId = 1;
    private readonly Dictionary<int, (int Number, TimeSpan SentAt)> _outstandingPings = [];
    private TimeSpan _streamOpenedAt;
    private readonly List<TaskCompletionSource> _finishWaiters = [];
    private CancellationTokenSource? _pinging;
    private bool _loggedFirstTokens;
    /// <summary>A connection being opened during recovery, not adopted yet. A close in the meantime must shut it.</summary>
    private IWebSocketConnection? _candidate;
    /// <summary>When a new stream's start request went through: Soniox bills from here.</summary>
    private TimeSpan? _candidateOpenedAt;
    private TimeSpan _reportedDroppedAudio;

    public SonioxSession(Configuration configuration, Action<SpeechEvent> emit)
    {
        _configuration = configuration;
        _emit = emit;
    }

    public Task<SessionPhase> PhaseAsync() => _actor.Run(() => _phase);

    /// <summary>Opens the first Soniox stream. A failure here is the caller's to show.</summary>
    public Task StartAsync() => _actor.RunAsync(async () =>
    {
        if (_phase != SessionPhase.Idle)
        {
            return;
        }
        await OpenNewStreamAsync();
        _phase = SessionPhase.Streaming;
        StartPinging();
    });

    public Task SendAsync(AudioChunk chunk) => _actor.RunAsync(async () =>
    {
        if (_phase is not (SessionPhase.Streaming or SessionPhase.Recovering) || _isFinishing)
        {
            return;
        }
        var entry = _buffer.AppendAudio(chunk);
        _timeline.Record(entry.StreamStart, chunk.CapturedAt, chunk.Duration);
        await FlushIfStreamingAsync();
    });

    public Task FinalizePendingAsync() => _actor.RunAsync(async () =>
    {
        if (_phase is not (SessionPhase.Streaming or SessionPhase.Recovering) || _isFinishing)
        {
            return;
        }
        _buffer.AppendControl(SonioxControl.Finalize());
        await FlushIfStreamingAsync();
    });

    /// <summary>Sends the empty frame that ends the stream and waits for the last words.</summary>
    public Task FinishAsync() => _actor.RunAsync(async () =>
    {
        switch (_phase)
        {
            case SessionPhase.Closed:
                return;
            case SessionPhase.Idle:
                _phase = SessionPhase.Closed;
                return;
        }
        // No network or a lost stream: Soniox never answers, and «Stop» would wait forever.
        // After the timeout the stream is closed from our side.
        using var giveUp = new CancellationTokenSource();
        _ = _actor.RunAsync(() => CancelAfterTimeoutAsync(giveUp.Token));
        if (!_isFinishing)
        {
            _isFinishing = true;
            _buffer.AppendControl("");
            // A send that finds the connection gone recovers in place; on its own task, that
            // recovery cannot hold «Stop» past the timeout.
            _ = _actor.RunAsync(FlushIfStreamingAsync);
        }
        if (_phase == SessionPhase.Closed)
        {
            await giveUp.CancelAsync();
            return;
        }
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _finishWaiters.Add(waiter);
        await waiter.Task;
        await giveUp.CancelAsync();
    });

    /// <summary>Stops without waiting for the last words.</summary>
    public Task CancelAsync() => _actor.Run(Cancel);

    private async Task CancelAfterTimeoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _configuration.Time.SleepAsync(Budgets.SonioxFinishTimeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Cancel();
    }

    private void Cancel()
    {
        _connection?.Abandon();
        Close();
    }

    // Sending

    private Dictionary<string, string> Headers() => new() { ["Authorization"] = $"Bearer {_configuration.ApiKey}" };

    private async Task OpenNewStreamAsync() => AdoptNewStream(await ConnectNewStreamAsync());

    /// <summary>Connects and sends the start request; the caller adopts the connection.</summary>
    private async Task<IWebSocketConnection> ConnectNewStreamAsync()
    {
        var newConnection = await _configuration.Connector.ConnectAsync(_configuration.Endpoint, Headers());
        _candidate = newConnection;
        try
        {
            await newConnection.SendAsync(new WebSocketMessage.Text(_configuration.StartRequest));
        }
        catch
        {
            DropCandidate();
            throw;
        }
        _candidateOpenedAt = _configuration.Time.Now();
        return newConnection;
    }

    private void AdoptNewStream(IWebSocketConnection newConnection)
    {
        _streamOpenedAt = _candidateOpenedAt ?? _configuration.Time.Now();
        _candidate = null;
        _candidateOpenedAt = null;
        Adopt(newConnection, transmittedUpTo: 0);
        DebugLog.Write("soniox: stream opened");
    }

    /// <summary>Shuts a connection that was not adopted; a stream it opened is billed.</summary>
    private void DropCandidate()
    {
        _candidate?.Abandon();
        if (_candidateOpenedAt is { } opened)
        {
            _emit(new SpeechEvent.StreamClosed(_configuration.Time.Now() - opened));
        }
        _candidate = null;
        _candidateOpenedAt = null;
    }

    private void Adopt(IWebSocketConnection newConnection, int transmittedUpTo)
    {
        _generation += 1;
        _connection = newConnection;
        _transmittedUpTo = transmittedUpTo;
        _outstandingPings.Clear();
        var current = _generation;
        _ = _actor.RunAsync(() => ReceiveAsync(newConnection, current));
    }

    private async Task FlushIfStreamingAsync()
    {
        if (_phase != SessionPhase.Streaming)
        {
            return;
        }
        await FlushAsync();
    }

    /// <summary>Hands every buffered message the connection has not seen to it, in order.</summary>
    private async Task FlushAsync()
    {
        while (_connection is { } connection && _buffer.EntriesAfter(_transmittedUpTo).FirstOrDefault() is { } entry)
        {
            _transmittedUpTo = entry.Number;
            var current = _generation;
            try
            {
                await connection.SendAsync(entry.Message);
            }
            catch (WebSocketClosedException)
            {
                await ConnectionLostAsync(current);
                return;
            }
        }
    }

    // Receiving

    private async Task ReceiveAsync(IWebSocketConnection source, int current)
    {
        while (true)
        {
            WebSocketMessage message;
            try
            {
                message = await source.ReceiveAsync();
            }
            catch (WebSocketClosedException)
            {
                await ConnectionLostAsync(current);
                return;
            }
            if (current != _generation || _phase == SessionPhase.Closed)
            {
                return;
            }
            if (message is WebSocketMessage.Text text)
            {
                await HandleAsync(text.Value);
            }
        }
    }

    private async Task HandleAsync(string text)
    {
        SonioxServerMessage message;
        try
        {
            message = SonioxMessageParser.Parse(text);
        }
        catch (SonioxParseException error)
        {
            DebugLog.Write($"soniox: unreadable message: {error.Message}");
            _emit(new SpeechEvent.Failed(new SpeechError.Rejected($"Unreadable message from Soniox: {error.Message}")));
            return;
        }
        switch (message)
        {
            case SonioxServerMessage.ReconnectInfo info:
                _reconnectToken = info.Token;
                _reconnectUrl = info.Url;
                break;
            case SonioxServerMessage.Reconnected:
                break;
            case SonioxServerMessage.Pong pong:
                if (pong.Id is { } id && _outstandingPings.Remove(id, out var mark))
                {
                    _buffer.Confirm(mark.Number);
                }
                break;
            case SonioxServerMessage.Transcription transcription:
                if (transcription.Seq is { } seq)
                {
                    if (seq <= _lastSeq)
                    {
                        return;
                    }
                    _lastSeq = seq;
                }
                _buffer.MarkFinal(TimeSpan.FromMilliseconds(transcription.FinalAudioMs));
                if (transcription.Tokens.Count > 0 && !_loggedFirstTokens)
                {
                    _loggedFirstTokens = true;
                    DebugLog.Write($"soniox: first words arrived ({transcription.Tokens.Count} tokens)");
                }
                Publish(transcription.Tokens);
                if (transcription.Finished)
                {
                    Close();
                }
                break;
            case SonioxServerMessage.Error error:
                DebugLog.Write($"soniox: error {error.Code} {error.Type}");
                await HandleErrorAsync(error.Code, error.Type, error.Message);
                break;
        }
    }

    private void Publish(IReadOnlyList<SonioxToken> tokens)
    {
        var finals = new List<SpeechToken>();
        var provisional = new List<SpeechToken>();
        foreach (var token in tokens)
        {
            if (token.IsUtteranceBoundary)
            {
                _emit(new SpeechEvent.Tokens([.. finals], []));
                finals.Clear();
                _emit(SpeechEvent.UtteranceEnded.Instance);
                continue;
            }
            var mapped = new SpeechToken(
                token.Text,
                _timeline.CaptureTime(TimeSpan.FromMilliseconds(token.StartMs)),
                _timeline.CaptureTime(TimeSpan.FromMilliseconds(token.EndMs)),
                token.IsFinal);
            (token.IsFinal ? finals : provisional).Add(mapped);
        }
        _emit(new SpeechEvent.Tokens(finals, provisional));
    }

    private async Task HandleErrorAsync(int code, string type, string detail)
    {
        if (type == "connection_replaced")
        {
            return;
        }
        switch (code)
        {
            case 401:
                Fail(new SpeechError.InvalidKey());
                return;
            case 402:
                Fail(new SpeechError.BalanceEmpty());
                return;
        }
        if (type == "reconnect_failed" || code == 408 || code >= 500)
        {
            // The stream itself is over on Soniox's side: only a new one helps.
            _reconnectToken = null;
            await ConnectionLostAsync(_generation);
            return;
        }
        Fail(new SpeechError.Rejected($"{code} {type}: {detail}"));
    }

    private void Fail(SpeechError error)
    {
        _emit(new SpeechEvent.Failed(error));
        _connection?.Abandon();
        Close();
    }

    private void Close()
    {
        if (_phase == SessionPhase.Closed)
        {
            return;
        }
        _phase = SessionPhase.Closed;
        _pinging?.Cancel();
        DropCandidate();
        _emit(new SpeechEvent.StreamClosed(_configuration.Time.Now() - _streamOpenedAt));
        var waiters = _finishWaiters.ToList();
        _finishWaiters.Clear();
        waiters.ForEach(waiter => waiter.TrySetResult());
    }

    // Liveness

    private void StartPinging()
    {
        var pinging = new CancellationTokenSource();
        _pinging = pinging;
        _ = _actor.RunAsync(() => PingLoopAsync(pinging.Token));
    }

    private async Task PingLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _configuration.Time.SleepAsync(Budgets.SonioxPingInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await PingOrDetectLossAsync();
        }
    }

    private async Task PingOrDetectLossAsync()
    {
        if (_phase != SessionPhase.Streaming || _connection is not { } connection)
        {
            return;
        }
        var now = _configuration.Time.Now();
        if (_outstandingPings.Values.Any(ping => now - ping.SentAt >= Budgets.SonioxPingInterval))
        {
            await ConnectionLostAsync(_generation);
            return;
        }
        var id = _nextPingId;
        _nextPingId += 1;
        _outstandingPings[id] = (_transmittedUpTo, now);
        var current = _generation;
        try
        {
            await connection.SendAsync(new WebSocketMessage.Text(SonioxControl.Ping(id)));
        }
        catch (WebSocketClosedException)
        {
            await ConnectionLostAsync(current);
        }
    }

    // Recovery

    private async Task ConnectionLostAsync(int lost)
    {
        if (lost != _generation || _phase != SessionPhase.Streaming)
        {
            return;
        }
        _phase = SessionPhase.Recovering;
        _connection?.Abandon();
        _connection = null;
        DebugLog.Write("soniox: connection lost, recovering");
        _emit(SpeechEvent.Reconnecting.Instance);
        await RecoverAsync();
    }

    private async Task RecoverAsync()
    {
        var started = _configuration.Time.Now();
        while (_phase == SessionPhase.Recovering)
        {
            var withinWindow = _configuration.Time.Now() - started < Budgets.SonioxReconnectWindow;
            if (_reconnectToken is not null && withinWindow)
            {
                if (await AttemptReconnectAsync())
                {
                    await ResumeAsync();
                    return;
                }
                // Refused: the token is gone, go straight to a new stream.
                if (_reconnectToken is null)
                {
                    continue;
                }
            }
            else if (await AttemptNewStreamAsync())
            {
                await ResumeAsync();
                return;
            }
            if (_phase == SessionPhase.Recovering)
            {
                try
                {
                    await _configuration.Time.SleepAsync(Budgets.SonioxPingInterval, CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ResumeAsync()
    {
        if (_phase != SessionPhase.Recovering)
        {
            return;
        }
        _phase = SessionPhase.Streaming;
        _emit(SpeechEvent.Reconnected.Instance);
        await FlushAsync();
    }

    /// <summary>Soniox's own reconnect: the same stream, missed responses replayed.</summary>
    private async Task<bool> AttemptReconnectAsync()
    {
        if (_reconnectToken is not { } token || _reconnectUrl is not { } url)
        {
            return false;
        }
        IWebSocketConnection connection;
        try
        {
            connection = await _configuration.Connector.ConnectAsync(url, Headers());
            _candidate = connection;
            await connection.SendAsync(new WebSocketMessage.Text(SonioxControl.Reconnect(token, _lastSeq)));
        }
        catch (WebSocketClosedException)
        {
            DropCandidate();
            return false;
        }
        var reply = await FirstMessageAsync(connection);
        // Closed while waiting: Close() has shut the connection already.
        if (_phase != SessionPhase.Recovering)
        {
            return false;
        }
        _candidate = null;
        switch (reply)
        {
            case SonioxServerMessage.Reconnected reconnected:
                _reconnectToken = reconnected.Token;
                _buffer.Confirm(reconnected.LastRequest);
                ReportDroppedAudio();
                Adopt(connection, transmittedUpTo: reconnected.LastRequest);
                return true;
            case SonioxServerMessage.Error { Type: "reconnect_failed" }:
                _reconnectToken = null;
                connection.Abandon();
                return false;
            default:
                connection.Abandon();
                return false;
        }
    }

    /// <summary>A fresh Soniox stream, fed the audio of the unfinished utterance.</summary>
    private async Task<bool> AttemptNewStreamAsync()
    {
        var unfinished = _buffer.UnfinalizedAudio();
        var oldOpenedAt = _streamOpenedAt;
        IWebSocketConnection connection;
        try
        {
            connection = await ConnectNewStreamAsync();
        }
        catch (WebSocketClosedException)
        {
            return false;
        }
        // Closed while connecting: Close() shut and billed it, unless the start request went
        // through only after that.
        if (_phase != SessionPhase.Recovering)
        {
            DropCandidate();
            return false;
        }
        AdoptNewStream(connection);
        _emit(new SpeechEvent.StreamClosed(_streamOpenedAt - oldOpenedAt));
        ReportDroppedAudio();
        _reconnectToken = null;
        _reconnectUrl = null;
        _lastSeq = 0;
        _buffer = new SonioxSendBuffer();
        _reportedDroppedAudio = TimeSpan.Zero;
        _timeline = new StreamTimeline();
        foreach (var chunk in unfinished)
        {
            var entry = _buffer.AppendAudio(chunk);
            _timeline.Record(entry.StreamStart, chunk.CapturedAt, chunk.Duration);
        }
        if (_isFinishing)
        {
            _buffer.AppendControl("");
        }
        return true;
    }

    private void ReportDroppedAudio()
    {
        var dropped = _buffer.DroppedAudio - _reportedDroppedAudio;
        if (dropped <= TimeSpan.Zero)
        {
            return;
        }
        _reportedDroppedAudio = _buffer.DroppedAudio;
        _emit(new SpeechEvent.AudioLost(dropped));
    }

    /// <summary>The first parsed message on a reconnect connection, or null after one ping interval.</summary>
    private async Task<SonioxServerMessage?> FirstMessageAsync(IWebSocketConnection candidate)
    {
        using var timeout = new CancellationTokenSource();
        var receive = ReceiveParsedAsync(candidate);
        var sleep = _configuration.Time.SleepAsync(Budgets.SonioxPingInterval, timeout.Token);
        var first = await Task.WhenAny(receive, sleep);
        await timeout.CancelAsync();
        var reply = first == receive ? await receive : null;
        if (reply is null)
        {
            candidate.Abandon();
        }
        return reply;
    }

    private static async Task<SonioxServerMessage?> ReceiveParsedAsync(IWebSocketConnection candidate)
    {
        try
        {
            return await candidate.ReceiveAsync() is WebSocketMessage.Text text ? SonioxMessageParser.Parse(text.Value) : null;
        }
        catch (Exception error) when (error is WebSocketClosedException or SonioxParseException)
        {
            return null;
        }
    }
}
