using System.Text.Json.Nodes;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Golden;

/// <summary>
/// The messages sent to Soniox carry what the Mac's carry. The Mac's encoder orders their keys
/// differently from run to run, so the comparison is by content.
/// </summary>
public class SonioxGoldenTests
{
    private const string Tricky = "Він сказав: \"12 В\" / 5\tA\\B\u0001 😀 \u2028кінець <a&b>";

    private static void AssertSameJson(string goldenName, string windows) =>
        Assert.True(JsonNode.DeepEquals(GoldenFiles.Json(goldenName), JsonNode.Parse(windows)), $"{goldenName}: {windows}");

    [Fact]
    public void StartRequestsMatchTheMac()
    {
        AssertSameJson("soniox/start-with-context.json", SonioxStartRequest.Encode(new SpeechContext
        {
            Terms = ["STM32", "BME280", "ESP32", ""], Topic = "Захист курсового / 2026", Description = "Опис " + Tricky,
        }));
        AssertSameJson("soniox/start-without-context.json", SonioxStartRequest.Encode(new SpeechContext()));
        AssertSameJson("soniox/start-trimmed-context.json", SonioxStartRequest.Encode(new SpeechContext
        {
            Terms = [new string('т', 5_990), "ab", "abcdefghijk", "c"], Topic = "тема", Description = "опис",
        }));
    }

    [Fact]
    public void ControlMessagesMatchTheMac()
    {
        AssertSameJson("soniox/reconnect.json", SonioxControl.Reconnect("tok/en+1", 41));
        AssertSameJson("soniox/ping.json", SonioxControl.Ping(7));
        AssertSameJson("soniox/finalize.json", SonioxControl.Finalize());
    }
}
