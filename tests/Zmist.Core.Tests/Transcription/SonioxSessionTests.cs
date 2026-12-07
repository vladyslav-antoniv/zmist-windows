using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcription;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.Transcription;

public class SonioxSessionTests
{
    private static readonly Uri Endpoint = new("wss://stt-rt.soniox.com/transcribe-websocket");
    private const string ReconnectUrl = "wss://stt-rt.soniox.com/transcribe-websocket?reconnect=true&r=abc";

    private static (SonioxSession, EventLog<SpeechEvent>) MakeSession(FakeWebSocketConnector connector, ManualTimeSource? time = null)
    {
        var log = new EventLog<SpeechEvent>();
        var session = new SonioxSession(
            new SonioxSession.Configuration(connector, "soniox-key", "{start}", time ?? new ManualTimeSource(), Endpoint), log.Append);
        return (session, log);
    }

    private static AudioChunk Chunk(int ms, int capture, short value) =>
        new(Speaker.Them, Enumerable.Repeat(value, ms * 16).ToArray(), TimeSpan.FromMilliseconds(capture));

    private static List<string> FinalWords(EventLog<SpeechEvent> log) =>
        [.. log.All.OfType<SpeechEvent.Tokens>().SelectMany(tokens => tokens.Final.Select(token => token.Text))];

    private static List<TimeSpan> Billed(EventLog<SpeechEvent> log) =>
        [.. log.All.OfType<SpeechEvent.StreamClosed>().Select(closed => closed.BilledDuration)];

    private static byte[] Pcm(short value, int count) => SonioxSendBuffer.Pcm(Enumerable.Repeat(value, count).ToArray());

    [Fact]
    public async Task TheKeyGoesInTheHeaderAndTheStartRequestFirst()
    {
        var connector = new FakeWebSocketConnector();
        var (session, _) = MakeSession(connector);
        await session.StartAsync();
        var first = Assert.Single(connector.Connections);
        Assert.Equal("Bearer soniox-key", first.Headers["Authorization"]);
        Assert.Equal("{start}", first.SentTexts[0]);
    }

    [Fact]
    public async Task ADropMidUtteranceReconnectsResendsAndCompletesTheUtteranceOnce()
    {
        var connector = new FakeWebSocketConnector
        {
            Configure = (connection, index) =>
            {
                if (index != 1)
                {
                    return;
                }
                connection.OnSend = (message, socket) =>
                {
                    if (message is not WebSocketMessage.Text text || !text.Value.Contains("\"reconnect\"", StringComparison.Ordinal))
                    {
                        return;
                    }
                    socket.Push("""{"type":"reconnected","reconnect_token":"t2","last_request":1}""");
                    socket.Push("""{"tokens":[{"text":" протягне","start_ms":150,"end_ms":190,"is_final":true},{"text":"<end>","is_final":true}],"final_audio_proc_ms":200,"seq":2}""");
                    socket.Push("""{"tokens":[{"text":"Скільки","start_ms":0,"end_ms":60,"is_final":true}],"final_audio_proc_ms":60,"seq":1}""");
                };
            },
        };
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        var first = connector.Connections[0];
        first.Push($$"""{"type":"reconnect","reconnect_token":"t1","reconnect_url":"{{ReconnectUrl}}"}""");
        await session.SendAsync(Chunk(100, 10_000, 1));
        await session.SendAsync(Chunk(100, 10_100, 2));
        first.Push("""{"tokens":[{"text":"Скільки","start_ms":0,"end_ms":60,"is_final":true},{"text":" він","start_ms":70,"end_ms":120,"is_final":false}],"final_audio_proc_ms":60,"seq":1}""");
        await WaitUntil(() => FinalWords(log).SequenceEqual(["Скільки"]));

        first.Drop();
        await WaitUntil(() => log.All.Contains(SpeechEvent.UtteranceEnded.Instance));

        Assert.Equal(["Скільки", " протягне"], FinalWords(log));
        Assert.Single(log.All, speechEvent => speechEvent is SpeechEvent.UtteranceEnded);
        Assert.Contains(SpeechEvent.Reconnecting.Instance, log.All);
        Assert.Contains(SpeechEvent.Reconnected.Instance, log.All);
        var second = connector.Connections[1];
        Assert.Equal(ReconnectUrl, second.Url.OriginalString);
        var reconnect = second.SentTexts[0];
        Assert.Contains("\"last_seq\":1", reconnect, StringComparison.Ordinal);
        Assert.Contains("\"reconnect_token\":\"t1\"", reconnect, StringComparison.Ordinal);
        // Only message 2 is resent: the server reported it got message 1.
        await WaitUntil(() => second.SentAudio.Count == 1);
        Assert.Equal(Pcm(2, 1_600), Assert.Single(second.SentAudio));
    }

    [Fact]
    public async Task ARefusedReconnectStartsANewStreamWithTheAudioAfterTheLastFinalWord()
    {
        var connector = new FakeWebSocketConnector
        {
            Configure = (connection, index) =>
            {
                if (index != 1)
                {
                    return;
                }
                connection.OnSend = (message, socket) =>
                {
                    if (message is WebSocketMessage.Text text && text.Value.Contains("\"reconnect\"", StringComparison.Ordinal))
                    {
                        socket.Push("""{"tokens":[],"error_code":400,"error_type":"reconnect_failed","error_message":"Start a new stream."}""");
                    }
                };
            },
        };
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        var first = connector.Connections[0];
        first.Push($$"""{"type":"reconnect","reconnect_token":"t1","reconnect_url":"{{ReconnectUrl}}"}""");
        await session.SendAsync(Chunk(100, 0, 1));
        await session.SendAsync(Chunk(100, 100, 2));
        first.Push("""{"tokens":[{"text":"Так","start_ms":0,"end_ms":90,"is_final":true},{"text":" ні","start_ms":120,"end_ms":180,"is_final":false}],"final_audio_proc_ms":100,"seq":1}""");
        await WaitUntil(() => FinalWords(log).SequenceEqual(["Так"]));

        first.Drop();
        await WaitUntil(() => connector.Connections.Count == 3 && connector.Connections[2].SentAudio.Count == 1);

        var third = connector.Connections[2];
        Assert.Equal(Endpoint, third.Url);
        Assert.Equal("{start}", third.SentTexts[0]);
        Assert.Equal(Pcm(2, 1_600), Assert.Single(third.SentAudio));
        Assert.Contains(log.All, speechEvent => speechEvent is SpeechEvent.StreamClosed);

        third.Push("""{"tokens":[{"text":"ні","start_ms":20,"end_ms":80,"is_final":true}],"final_audio_proc_ms":100}""");
        await WaitUntil(() => FinalWords(log).Count == 2);
        Assert.Equal(["Так", "ні"], FinalWords(log));
        // The new stream's word maps back to its original capture time.
        var lastTokens = log.All.OfType<SpeechEvent.Tokens>().Last(tokens => tokens.Final.Count > 0);
        Assert.Equal(TimeSpan.FromMilliseconds(120), lastTokens.Final[0].Start);
    }

    [Fact]
    public async Task AnInvalidKeyFailsWithoutReconnecting()
    {
        var connector = new FakeWebSocketConnector();
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        connector.Connections[0].Push("""{"tokens":[],"error_code":401,"error_type":"unauthenticated","error_message":"Incorrect API key"}""");
        await WaitUntil(() => log.All.Contains(new SpeechEvent.Failed(new SpeechError.InvalidKey())));
        Assert.Contains(new SpeechEvent.Failed(new SpeechError.InvalidKey()), log.All);
        Assert.Single(connector.Connections);
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());
    }

    [Fact]
    public async Task AnEmptyBalanceFailsWithoutReconnecting()
    {
        var connector = new FakeWebSocketConnector();
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        connector.Connections[0].Push("""{"tokens":[],"error_code":402,"error_type":"organization_balance_exhausted","error_message":"x"}""");
        await WaitUntil(() => log.All.Contains(new SpeechEvent.Failed(new SpeechError.BalanceEmpty())));
        Assert.Contains(new SpeechEvent.Failed(new SpeechError.BalanceEmpty()), log.All);
        Assert.Single(connector.Connections);
    }

    [Fact]
    public async Task ConnectionReplacedIsNotShownAsAnError()
    {
        var connector = new FakeWebSocketConnector();
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        connector.Connections[0].Push("""{"tokens":[],"error_code":400,"error_type":"connection_replaced","error_message":"x"}""");
        connector.Connections[0].Push("""{"tokens":[{"text":"ok","start_ms":0,"end_ms":10,"is_final":true}],"final_audio_proc_ms":10}""");
        await WaitUntil(() => FinalWords(log).SequenceEqual(["ok"]));
        Assert.Equal(["ok"], FinalWords(log));
        Assert.DoesNotContain(log.All, speechEvent => speechEvent is SpeechEvent.Failed);
    }

    [Fact]
    public async Task AMissingPongCountsAsALostConnection()
    {
        var connector = new FakeWebSocketConnector();
        var time = new ManualTimeSource();
        var (session, log) = MakeSession(connector, time);
        await session.StartAsync();
        await WaitUntil(() => time.SleeperCount == 1);
        time.Advance(Budgets.SonioxPingInterval);
        await WaitUntil(() => connector.Connections[0].SentTexts.Any(text => text.Contains("\"ping\"", StringComparison.Ordinal)));
        await WaitUntil(() => time.SleeperCount == 1);
        time.Advance(Budgets.SonioxPingInterval);
        await WaitUntil(() => log.All.Contains(SpeechEvent.Reconnecting.Instance));
        Assert.Contains(SpeechEvent.Reconnecting.Instance, log.All);
        Assert.True(connector.Connections[0].Closed);
    }

    [Fact]
    public async Task AStreamIsBilledForTheWholeTimeItWasOpenSilenceIncluded()
    {
        var connector = new FakeWebSocketConnector
        {
            Configure = (connection, _) => connection.OnSend = (message, socket) =>
            {
                if (message == new WebSocketMessage.Text(""))
                {
                    socket.Push("""{"tokens":[],"final_audio_proc_ms":1000,"finished":true}""");
                }
            },
        };
        var time = new ManualTimeSource();
        var (session, log) = MakeSession(connector, time);
        await session.StartAsync();
        await session.SendAsync(Chunk(1_000, 0, 1));
        time.Advance(TimeSpan.FromSeconds(600));
        await session.FinishAsync();
        Assert.Equal([TimeSpan.FromSeconds(600)], Billed(log));
    }

    [Fact]
    public async Task FinishSendsTheEmptyFrameAndWaitsForTheFinishedResponse()
    {
        var connector = new FakeWebSocketConnector
        {
            Configure = (connection, _) => connection.OnSend = (message, socket) =>
            {
                if (message == new WebSocketMessage.Text(""))
                {
                    socket.Push("""{"tokens":[{"text":"кінець","start_ms":0,"end_ms":10,"is_final":true}],"final_audio_proc_ms":10,"finished":true}""");
                }
            },
        };
        var (session, log) = MakeSession(connector);
        await session.StartAsync();
        await session.FinishAsync();
        Assert.Equal(["кінець"], FinalWords(log));
        Assert.Contains(log.All, speechEvent => speechEvent is SpeechEvent.StreamClosed);
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());
    }

    [Fact]
    public async Task FinishGivesUpWhenSonioxNeverAnswers()
    {
        var connector = new FakeWebSocketConnector();
        var time = new ManualTimeSource();
        var (session, log) = MakeSession(connector, time);
        await session.StartAsync();
        await WaitUntil(() => time.SleeperCount == 1);
        var finishing = session.FinishAsync();
        await WaitUntil(() => time.SleeperCount == 2);
        Assert.True(time.SleeperCount == 2, "the timeout waits on the session's clock");
        time.Advance(Budgets.SonioxFinishTimeout);
        await finishing;
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());
        Assert.True(connector.Connections[0].Closed);
        Assert.Equal([Budgets.SonioxFinishTimeout], Billed(log));
    }

    [Fact]
    public async Task FinishGivesUpWhenItsLastFrameFindsTheConnectionGone()
    {
        var connector = new FakeWebSocketConnector();
        var time = new ManualTimeSource();
        var (session, log) = MakeSession(connector, time);
        await session.StartAsync();
        await WaitUntil(() => time.SleeperCount == 1);
        connector.Connections[0].FailSends();
        var network = new ManualTimeSource();
        connector.BeforeConnect = async () =>
        {
            try
            {
                await network.SleepAsync(TimeSpan.FromSeconds(60), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
            }
        };
        var finished = new EventLog<bool>();
        _ = Task.Run(async () =>
        {
            await session.FinishAsync();
            finished.Append(true);
        });
        // The ping and the finish timeout; the recovery waits for a network that does not answer.
        await WaitUntil(() => time.SleeperCount == 2 && network.SleeperCount == 1);
        Assert.True(time.SleeperCount == 2, "the timeout runs while the recovery waits");
        time.Advance(Budgets.SonioxFinishTimeout);
        await WaitUntil(() => finished.All.Count > 0);
        Assert.Equal([true], finished.All);
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());
        Assert.Equal([Budgets.SonioxFinishTimeout], Billed(log));
        network.Advance(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task AStreamThatConnectsAfterTheCloseIsShutAndNeverResumes()
    {
        var connector = new FakeWebSocketConnector();
        var time = new ManualTimeSource();
        var network = new ManualTimeSource();
        var (session, log) = MakeSession(connector, time);
        await session.StartAsync();
        await session.SendAsync(Chunk(100, 0, 1));
        connector.BeforeConnect = async () =>
        {
            try
            {
                await network.SleepAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
            }
        };
        connector.Connections[0].Drop();
        await WaitUntil(() => network.SleeperCount == 1);
        var finishing = session.FinishAsync();
        await WaitUntil(() => time.SleeperCount == 2);
        Assert.True(time.SleeperCount == 2, "the timeout waits on the session's clock");
        time.Advance(Budgets.SonioxFinishTimeout);
        await finishing;
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());

        network.Advance(TimeSpan.FromSeconds(1));
        await WaitUntil(() => connector.Connections.Count == 2 && connector.Connections[1].Closed);
        Assert.True(connector.Connections[1].Closed);
        Assert.Equal(SonioxSession.SessionPhase.Closed, await session.PhaseAsync());
        Assert.DoesNotContain(SpeechEvent.Reconnected.Instance, log.All);
        Assert.Equal([Budgets.SonioxFinishTimeout, TimeSpan.Zero], Billed(log));
    }
}
