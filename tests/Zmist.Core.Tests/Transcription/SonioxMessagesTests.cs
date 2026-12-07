using System.Text.Json;
using Zmist.Core.Costs;
using Zmist.Core.Json;
using Zmist.Core.Text;
using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Transcription;

public class SonioxMessagesTests
{
    [Fact]
    public void StartRequestDescribesOurAudioAndTurnsReconnectOn()
    {
        using var body = JsonDocument.Parse(SonioxStartRequest.Encode(new SpeechContext { Terms = ["STM32"] }));
        var root = body.RootElement;
        Assert.Equal("stt-rt-v6", root.GetProperty("model").GetString());
        Assert.Equal("pcm_s16le", root.GetProperty("audio_format").GetString());
        Assert.Equal(16_000, root.GetProperty("sample_rate").GetInt32());
        Assert.Equal(1, root.GetProperty("num_channels").GetInt32());
        Assert.True(root.GetProperty("enable_reconnect").GetBoolean());
        Assert.True(root.GetProperty("enable_endpoint_detection").GetBoolean());
        Assert.False(root.TryGetProperty("api_key", out _));
    }

    [Fact]
    public void ContextIsCutToTheLimitTopicAndTermsFirst()
    {
        var longDescription = string.Concat(Enumerable.Repeat("опис ", 5_000));
        var context = (JsonValue.Object?)SonioxStartRequest.TrimmedContext(
            new SpeechContext { Terms = ["STM32", "ESP32", "BME280"], Topic = "Захист курсового", Description = longDescription });
        Assert.NotNull(context);
        var topic = ((JsonValue.String)((JsonValue.Object)((JsonValue.Array)context["general"]!).Items[0])["value"]!).Value;
        var terms = ((JsonValue.Array)context["terms"]!).Items.Select(term => ((JsonValue.String)term).Value).ToList();
        var text = ((JsonValue.String)context["text"]!).Value;
        Assert.Equal(Budgets.SonioxContextMaxCharacters, Graphemes.Count(topic) + terms.Sum(Graphemes.Count) + Graphemes.Count(text));
        Assert.Equal(["STM32", "ESP32", "BME280"], terms);
        Assert.Equal("Захист курсового", topic);
    }

    [Fact]
    public void PingAndFinalizeCarryOnlyWhatSonioxExpects()
    {
        using var ping = JsonDocument.Parse(SonioxControl.Ping(7));
        Assert.Equal(2, ping.RootElement.EnumerateObject().Count());
        Assert.Equal(7, ping.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("""{"type":"finalize"}""", SonioxControl.Finalize());
    }

    [Fact]
    public void AnEmptyContextIsLeftOut()
    {
        Assert.Null(SonioxStartRequest.TrimmedContext(new SpeechContext()));
    }

    [Fact]
    public void ReconnectTokenIsQuotedSafely()
    {
        using var decoded = JsonDocument.Parse(SonioxControl.Reconnect("""a"b\c""", 3));
        Assert.Equal("""a"b\c""", decoded.RootElement.GetProperty("reconnect_token").GetString());
        Assert.Equal(3, decoded.RootElement.GetProperty("last_seq").GetInt32());
    }

    [Fact]
    public void TranscriptionResponseCarriesTokensSeqAndBoundaries()
    {
        var message = SonioxMessageParser.Parse("""
            {"tokens":[{"text":"Hello","start_ms":600,"end_ms":760,"confidence":0.97,"is_final":true},
            {"text":"<end>","is_final":true}],"final_audio_proc_ms":760,"total_audio_proc_ms":880,"seq":4}
            """);
        var transcription = Assert.IsType<SonioxServerMessage.Transcription>(message);
        Assert.Equal(4, transcription.Seq);
        Assert.Equal(760, transcription.FinalAudioMs);
        Assert.False(transcription.Finished);
        Assert.Equal(["Hello", "<end>"], transcription.Tokens.Select(token => token.Text));
        Assert.True(transcription.Tokens[1].IsUtteranceBoundary);
    }

    [Fact]
    public void FinishedResponseIsRecognized()
    {
        var message = SonioxMessageParser.Parse("""{"tokens":[],"final_audio_proc_ms":1560,"total_audio_proc_ms":1680,"finished":true}""");
        Assert.Equal(new SonioxServerMessage.Transcription(null, [], 1_560, true), message);
    }

    [Fact]
    public void ErrorResponseIsAnErrorNotAnEmptyTranscription()
    {
        var message = SonioxMessageParser.Parse("""
            {"tokens":[],"error_code":402,"error_type":"organization_balance_exhausted","error_message":"Organization balance exhausted."}
            """);
        Assert.Equal(new SonioxServerMessage.Error(402, "organization_balance_exhausted", "Organization balance exhausted."), message);
    }

    [Fact]
    public void ReconnectAndReconnectedAndPongAreParsed()
    {
        Assert.Equal(new SonioxServerMessage.ReconnectInfo("t1", new Uri("wss://x/y?r=1")),
            SonioxMessageParser.Parse("""{"type":"reconnect","reconnect_token":"t1","reconnect_url":"wss://x/y?r=1"}"""));
        Assert.Equal(new SonioxServerMessage.Reconnected("t2", 118),
            SonioxMessageParser.Parse("""{"type":"reconnected","reconnect_token":"t2","last_request":118}"""));
        Assert.Equal(new SonioxServerMessage.Pong(7), SonioxMessageParser.Parse("""{"type":"pong","id":7}"""));
    }

    [Fact]
    public void AnUnknownMessageIsAnErrorNotSilence()
    {
        Assert.Equal("type surprise", Assert.Throws<SonioxParseException>(() => SonioxMessageParser.Parse("""{"type":"surprise"}""")).Message);
        Assert.Equal("not JSON", Assert.Throws<SonioxParseException>(() => SonioxMessageParser.Parse("not json")).Message);
    }
}
