using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Tests.AudioCapture;

public class VoiceActivityGateTests
{
    /// <summary>20 ms of audio at 16 kHz.</summary>
    private const int Frame = 320;

    private static short[] Silence(int frames) => new short[Frame * frames];

    /// <summary>A 440 Hz tone at about −12 dBFS: clearly voice for the gate.</summary>
    private static short[] Tone(int frames) =>
        [.. Enumerable.Range(0, Frame * frames).Select(index => (short)(8_000 * Math.Sin(2 * Math.PI * 440 * index / 16_000)))];

    private static IReadOnlyList<VoiceActivityGate.Output> Feed(short[] samples, VoiceActivityGate gate, TimeSpan start = default) =>
        gate.Process(new AudioChunk(Speaker.Them, samples, start));

    private static int SentSamples(IEnumerable<VoiceActivityGate.Output> outputs) =>
        outputs.OfType<VoiceActivityGate.Output.Audio>().Sum(audio => audio.Chunk.Samples.Length);

    private static readonly int PreRollFrames = (int)(Budgets.GatePreRoll.TotalMilliseconds / 20);
    private static readonly int HangoverFrames = (int)(Budgets.GateHangover.TotalMilliseconds / 20);

    [Fact]
    public void SilenceSendsNothing()
    {
        Assert.Empty(Feed(Silence(500), new VoiceActivityGate(Speaker.Them)));
    }

    [Fact]
    public void VoiceIsSentWithThePreRollBeforeIt()
    {
        var outputs = Feed([.. Silence(50), .. Tone(10)], new VoiceActivityGate(Speaker.Them));
        Assert.Equal(Frame * (PreRollFrames + 10), SentSamples(outputs));
        var first = Assert.IsType<VoiceActivityGate.Output.Audio>(outputs[0]);
        Assert.Equal(TimeSpan.FromMilliseconds((50 - PreRollFrames) * 20), first.Chunk.CapturedAt);
    }

    [Fact]
    public void AClickShorterThanTheMinimumVoiceIsDropped()
    {
        Assert.Empty(Feed([.. Silence(20), .. Tone(1), .. Silence(50)], new VoiceActivityGate(Speaker.Them)));
    }

    [Fact]
    public void SpeechEndsOnceAfterTheHangoverAndTheHangoverIsSent()
    {
        var outputs = Feed([.. Tone(10), .. Silence(200)], new VoiceActivityGate(Speaker.Me));
        Assert.Single(outputs, output => output is VoiceActivityGate.Output.SpeechEnded);
        Assert.IsType<VoiceActivityGate.Output.SpeechEnded>(outputs[^1]);
        Assert.Equal(Frame * (10 + HangoverFrames), SentSamples(outputs));
    }

    [Fact]
    public void AShortPauseInsideSpeechDoesNotEndIt()
    {
        var outputs = Feed([.. Tone(10), .. Silence(HangoverFrames - 1), .. Tone(10)], new VoiceActivityGate(Speaker.Me));
        Assert.DoesNotContain(outputs, output => output is VoiceActivityGate.Output.SpeechEnded);
    }

    [Fact]
    public void FramesSplitAcrossChunksAreJoined()
    {
        var gate = new VoiceActivityGate(Speaker.Me);
        var samples = Tone(10);
        var outputs = Feed(samples[..1_000], gate).ToList();
        outputs.AddRange(Feed(samples[1_000..], gate, TimeSpan.FromTicks(1_000L * 10_000_000 / 16_000)));
        Assert.Equal(Frame * 10, SentSamples(outputs));
    }
}
