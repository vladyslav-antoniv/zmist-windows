using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;

namespace Zmist.Core.Transcription;

/// <summary>
/// Every message sent on one Soniox stream, numbered from 1, kept until the server is known to
/// have it. Soniox's reconnect says how many messages it got (<c>last_request</c>); a pong says it
/// has everything sent before its ping. Audio is also kept until Soniox has turned it into final
/// words, so a new stream can be fed the audio of an unfinished utterance. At most
/// <see cref="Budgets.SonioxResendBuffer"/> of audio is kept; older audio is dropped and counted.
/// </summary>
public sealed class SonioxSendBuffer
{
    /// <summary>For audio: the chunk and where it starts in the stream's audio.</summary>
    public sealed record Entry(int Number, WebSocketMessage Message, AudioChunk? Audio, TimeSpan StreamStart);

    private readonly List<Entry> _entries = [];
    private int _confirmedNumber;
    private TimeSpan _finalPosition;

    public IReadOnlyList<Entry> Entries => _entries;
    public int LastNumber { get; private set; }
    /// <summary>Total audio sent on this stream: Soniox's clock for <c>start_ms</c>.</summary>
    public TimeSpan StreamPosition { get; private set; }
    public TimeSpan DroppedAudio { get; private set; }

    public Entry AppendAudio(AudioChunk chunk)
    {
        LastNumber += 1;
        var entry = new Entry(LastNumber, new WebSocketMessage.Binary(Pcm(chunk.Samples)), chunk, StreamPosition);
        StreamPosition += chunk.Duration;
        _entries.Add(entry);
        Trim();
        return entry;
    }

    /// <summary><c>finalize</c>, or the empty text frame that ends the stream.</summary>
    public Entry AppendControl(string text)
    {
        LastNumber += 1;
        var entry = new Entry(LastNumber, new WebSocketMessage.Text(text), null, StreamPosition);
        _entries.Add(entry);
        return entry;
    }

    /// <summary>The server has every message up to <paramref name="number"/>.</summary>
    public void Confirm(int number)
    {
        _confirmedNumber = Math.Max(_confirmedNumber, number);
        Trim();
    }

    /// <summary>Soniox's <c>final_audio_proc_ms</c>: audio before it is final words now.</summary>
    public void MarkFinal(TimeSpan position)
    {
        _finalPosition = position > _finalPosition ? position : _finalPosition;
        Trim();
    }

    /// <summary>What to resend after <c>reconnected</c> reports <c>last_request</c>.</summary>
    public IReadOnlyList<Entry> EntriesAfter(int lastRequest) => [.. _entries.Where(entry => entry.Number > lastRequest)];

    /// <summary>Audio not yet turned into final words, cut at the exact sample, for a new stream.</summary>
    public IReadOnlyList<AudioChunk> UnfinalizedAudio()
    {
        var chunks = new List<AudioChunk>();
        foreach (var entry in _entries)
        {
            if (entry.Audio is not { } chunk)
            {
                continue;
            }
            var end = entry.StreamStart + chunk.Duration;
            if (end <= _finalPosition)
            {
                continue;
            }
            if (entry.StreamStart >= _finalPosition)
            {
                chunks.Add(chunk);
                continue;
            }
            var skip = (int)((_finalPosition - entry.StreamStart).WholeMilliseconds() * Budgets.AudioSampleRate / 1_000);
            var offset = Durations.Microseconds((long)skip * 1_000_000 / Budgets.AudioSampleRate);
            chunks.Add(new AudioChunk(chunk.Channel, chunk.Samples[skip..], chunk.CapturedAt + offset));
        }
        return chunks;
    }

    private void Trim()
    {
        _entries.RemoveAll(entry =>
        {
            if (entry.Number > _confirmedNumber)
            {
                return false;
            }
            return entry.Audio is not { } chunk || entry.StreamStart + chunk.Duration <= _finalPosition;
        });
        var kept = _entries.Aggregate(TimeSpan.Zero, (sum, entry) => sum + (entry.Audio?.Duration ?? TimeSpan.Zero));
        while (kept > Budgets.SonioxResendBuffer)
        {
            var index = _entries.FindIndex(entry => entry.Audio is not null);
            if (index < 0)
            {
                break;
            }
            var duration = _entries[index].Audio?.Duration ?? TimeSpan.Zero;
            _entries.RemoveAt(index);
            kept -= duration;
            DroppedAudio += duration;
        }
    }

    public static byte[] Pcm(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var index = 0; index < samples.Length; index++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2), samples[index]);
        }
        return bytes;
    }
}

/// <summary>
/// Maps a position in a stream's audio back to when it was captured. The gate removes
/// silence, so the two clocks drift apart at every pause.
/// </summary>
public sealed class StreamTimeline
{
    private sealed class Segment(TimeSpan streamStart, TimeSpan captureStart, TimeSpan length)
    {
        public TimeSpan StreamStart { get; } = streamStart;
        public TimeSpan CaptureStart { get; } = captureStart;
        public TimeSpan Length { get; set; } = length;
    }

    private readonly List<Segment> _segments = [];

    public void Record(TimeSpan streamStart, TimeSpan capturedAt, TimeSpan length)
    {
        if (_segments.Count > 0)
        {
            var last = _segments[^1];
            if (last.StreamStart + last.Length == streamStart && last.CaptureStart + last.Length == capturedAt)
            {
                last.Length += length;
                return;
            }
        }
        _segments.Add(new Segment(streamStart, capturedAt, length));
    }

    /// <summary>The capture time of a stream position; past the end of a segment it stays at that segment's end.</summary>
    public TimeSpan CaptureTime(TimeSpan streamTime)
    {
        var segment = _segments.LastOrDefault(candidate => candidate.StreamStart <= streamTime) ?? _segments.FirstOrDefault();
        if (segment is null)
        {
            return streamTime;
        }
        var into = streamTime - segment.StreamStart;
        if (into < TimeSpan.Zero)
        {
            into = TimeSpan.Zero;
        }
        if (into > segment.Length)
        {
            into = segment.Length;
        }
        return segment.CaptureStart + into;
    }
}
