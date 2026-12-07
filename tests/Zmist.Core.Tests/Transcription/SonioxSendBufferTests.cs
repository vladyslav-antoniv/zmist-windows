using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Transcription;

public class SonioxSendBufferTests
{
    /// <summary><paramref name="ms"/> of audio whose samples count up from <paramref name="first"/>.</summary>
    private static AudioChunk Chunk(int ms, int capture, short first = 0) =>
        new(Speaker.Them, Enumerable.Range(0, ms * 16).Select(index => unchecked((short)(first + index))).ToArray(), TimeSpan.FromMilliseconds(capture));

    [Fact]
    public void ConfirmedAndFinalAudioIsDropped()
    {
        var buffer = new SonioxSendBuffer();
        buffer.AppendAudio(Chunk(100, 0));
        buffer.AppendAudio(Chunk(100, 100));
        buffer.Confirm(2);
        buffer.MarkFinal(TimeSpan.FromMilliseconds(100));
        Assert.Equal([2], buffer.Entries.Select(entry => entry.Number));
    }

    [Fact]
    public void ConfirmedButUnfinishedAudioIsKeptForANewStream()
    {
        var buffer = new SonioxSendBuffer();
        buffer.AppendAudio(Chunk(100, 0));
        buffer.Confirm(1);
        Assert.Single(buffer.Entries);
    }

    [Fact]
    public void ResendStartsRightAfterWhatTheServerReported()
    {
        var buffer = new SonioxSendBuffer();
        for (var index = 0; index < 6; index++)
        {
            buffer.AppendAudio(Chunk(100, index * 100));
        }
        Assert.Equal([5, 6], buffer.EntriesAfter(4).Select(entry => entry.Number));
        Assert.Empty(buffer.EntriesAfter(6));
    }

    [Fact]
    public void NumbersKeepGrowingAcrossControlMessages()
    {
        var buffer = new SonioxSendBuffer();
        buffer.AppendAudio(Chunk(100, 0));
        Assert.Equal(2, buffer.AppendControl("""{"type":"finalize"}""").Number);
        Assert.Equal(3, buffer.AppendAudio(Chunk(100, 100)).Number);
    }

    [Fact]
    public void NeverMoreThanTheResendBufferOfAudio()
    {
        var buffer = new SonioxSendBuffer();
        var seconds = (int)Budgets.SonioxResendBuffer.TotalSeconds;
        for (var index = 0; index < seconds + 5; index++)
        {
            buffer.AppendAudio(Chunk(1_000, index * 1_000));
        }
        var kept = buffer.Entries.Aggregate(TimeSpan.Zero, (sum, entry) => sum + (entry.Audio?.Duration ?? TimeSpan.Zero));
        Assert.Equal(Budgets.SonioxResendBuffer, kept);
        Assert.Equal(TimeSpan.FromSeconds(5), buffer.DroppedAudio);
    }

    [Fact]
    public void UnfinalizedAudioIsCutAtTheExactSample()
    {
        var buffer = new SonioxSendBuffer();
        buffer.AppendAudio(Chunk(100, 5_000, first: 0));
        buffer.MarkFinal(TimeSpan.FromMilliseconds(40));
        var left = Assert.Single(buffer.UnfinalizedAudio());
        Assert.Equal(640, left.Samples[0]);
        Assert.Equal(60 * 16, left.Samples.Length);
        Assert.Equal(TimeSpan.FromMilliseconds(5_040), left.CapturedAt);
    }

    [Fact]
    public void AudioIsLittleEndianPcm()
    {
        Assert.Equal([0x01, 0x00, 0xFE, 0xFF], SonioxSendBuffer.Pcm([1, -2]));
    }
}

public class StreamTimelineTests
{
    [Fact]
    public void StreamTimeMapsBackAcrossGateGaps()
    {
        var timeline = new StreamTimeline();
        // 2 s of speech captured at 10 s, then 1 s captured at 30 s.
        timeline.Record(TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2));
        timeline.Record(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromMilliseconds(11_500), timeline.CaptureTime(TimeSpan.FromMilliseconds(1_500)));
        Assert.Equal(TimeSpan.FromMilliseconds(30_500), timeline.CaptureTime(TimeSpan.FromMilliseconds(2_500)));
    }

    [Fact]
    public void ContiguousPiecesBecomeOneSegment()
    {
        var timeline = new StreamTimeline();
        timeline.Record(TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(100));
        timeline.Record(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10_100), TimeSpan.FromMilliseconds(100));
        Assert.Equal(TimeSpan.FromMilliseconds(10_150), timeline.CaptureTime(TimeSpan.FromMilliseconds(150)));
    }
}
