using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Keys;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Transcription;

public class SonioxSpeechStreamTests
{
    private static InMemoryKeyVault VaultWithKey() => new(new Dictionary<SecretKind, string> { [SecretKind.SonioxApiKey] = "k" });

    [Fact]
    public async Task AMissingKeyIsAnErrorBeforeAnyConnection()
    {
        var connector = new FakeWebSocketConnector();
        var provider = new SonioxSpeechProvider(new InMemoryKeyVault(), connector, new ManualTimeSource());
        var error = await Assert.ThrowsAsync<SpeechException>(() => provider.OpenStreamAsync(Speaker.Them, new SpeechContext()));
        Assert.IsType<SpeechError.MissingKey>(error.Error);
        Assert.Empty(connector.Connections);
    }

    [Fact]
    public async Task ARefusedConnectionIsSonioxUnavailableNotASilentMicrophone()
    {
        var connector = new FakeWebSocketConnector { FailingConnects = 1 };
        var provider = new SonioxSpeechProvider(VaultWithKey(), connector, new ManualTimeSource());
        var error = await Assert.ThrowsAsync<SpeechException>(() => provider.OpenStreamAsync(Speaker.Them, new SpeechContext()));
        Assert.IsType<SpeechError.ServiceUnavailable>(error.Error);
    }

    [Fact]
    public async Task RolloverAtAPauseKeepsEveryWordOnce()
    {
        var connector = new FakeWebSocketConnector
        {
            Configure = (connection, index) => connection.OnSend = (message, socket) =>
            {
                if (message != new WebSocketMessage.Text(""))
                {
                    return;
                }
                var word = index == 0 ? "до" : "після";
                socket.Push($$"""{"tokens":[{"text":"{{word}}","start_ms":0,"end_ms":10,"is_final":true}],"final_audio_proc_ms":10,"finished":true}""");
            },
        };
        var time = new ManualTimeSource();
        var provider = new SonioxSpeechProvider(VaultWithKey(), connector, time);
        var stream = await provider.OpenStreamAsync(Speaker.Them, new SpeechContext { Terms = ["STM32"] });
        var log = new EventLog<SpeechEvent>();
        var reader = Task.Run(async () =>
        {
            await foreach (var speechEvent in stream.Events)
            {
                log.Append(speechEvent);
            }
        });

        var start = connector.Connections[0].SentTexts[0];
        Assert.Contains("STM32", start, StringComparison.Ordinal);
        Assert.DoesNotContain("\"k\"", start, StringComparison.Ordinal);

        await stream.SendAsync(new AudioChunk(Speaker.Them, [1, 2], TimeSpan.Zero));
        time.Advance(Budgets.SonioxStreamRollover);
        await stream.FinalizePendingAsync();
        Assert.Equal(2, connector.Connections.Count);

        await stream.FinishAsync();
        await reader;
        var words = log.All.OfType<SpeechEvent.Tokens>().SelectMany(tokens => tokens.Final.Select(token => token.Text)).Order(StringComparer.Ordinal);
        Assert.Equal(["до", "після"], words);
        Assert.Equal(2, log.All.Count(speechEvent => speechEvent is SpeechEvent.StreamClosed));
    }

    [Fact]
    public async Task NoRolloverBeforeTheLimit()
    {
        var connector = new FakeWebSocketConnector();
        var time = new ManualTimeSource();
        var provider = new SonioxSpeechProvider(VaultWithKey(), connector, time);
        var stream = await provider.OpenStreamAsync(Speaker.Me, new SpeechContext());
        time.Advance(Budgets.SonioxStreamRollover - TimeSpan.FromSeconds(1));
        await stream.FinalizePendingAsync();
        Assert.Single(connector.Connections);
    }
}
