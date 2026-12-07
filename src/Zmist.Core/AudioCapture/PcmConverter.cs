using System.Buffers.Binary;
using Zmist.Core.Costs;

namespace Zmist.Core.AudioCapture;

public enum SampleEncoding
{
    Float32,
    Int16,
    Int24,
    Int32,
}

/// <summary>What a capture device delivers: interleaved frames, little-endian.</summary>
public sealed record CaptureFormat(int SampleRate, int Channels, SampleEncoding Encoding)
{
    public int BytesPerSample => Encoding switch
    {
        SampleEncoding.Int16 => 2,
        SampleEncoding.Int24 => 3,
        _ => 4,
    };

    public int BytesPerFrame => BytesPerSample * Channels;
}

/// <summary>
/// Converts whatever a device delivers to 16 kHz mono <c>Int16</c>, one buffer after another, with
/// no gap or click between buffers. Two channels are averaged; with more, the voice is in the first,
/// as on the Mac. Downsampling goes through a low-pass filter first, so sound above 8 kHz does not
/// fold back into the voice band.
/// </summary>
public sealed class PcmConverter
{
    private const int FilterTaps = 63;
    private const double CutoffHertz = 7_000;

    private readonly CaptureFormat _input;
    private readonly double _step;
    private readonly float[]? _filter;
    private readonly float[] _history = new float[FilterTaps - 1];
    /// <summary>The last filtered sample of the previous buffer, for the step that crosses the edge.</summary>
    private float _previous;
    /// <summary>Where the next output sample falls, in input samples from the start of the next buffer; -1 to 0 means between buffers.</summary>
    private double _time;

    /// <exception cref="AudioCaptureException">The format has no samples to convert.</exception>
    public PcmConverter(CaptureFormat input)
    {
        if (input.SampleRate <= 0 || input.Channels <= 0)
        {
            throw new AudioCaptureException(AudioCaptureFailure.FormatNotSupported, $"{input.SampleRate} Hz, {input.Channels} channels");
        }
        _input = input;
        _step = (double)input.SampleRate / Budgets.AudioSampleRate;
        _filter = input.SampleRate > Budgets.AudioSampleRate ? LowPass(CutoffHertz / input.SampleRate) : null;
    }

    public short[] Convert(ReadOnlySpan<byte> interleaved)
    {
        var mono = Mono(interleaved);
        if (_input.SampleRate == Budgets.AudioSampleRate)
        {
            return [.. mono.Select(ToInt16)];
        }
        var filtered = _filter is null ? mono : Filter(mono, _filter);
        if (filtered.Length == 0)
        {
            return [];
        }
        var output = new List<short>((int)(filtered.Length / _step) + 2);
        while (_time < filtered.Length - 1)
        {
            var index = (int)Math.Floor(_time);
            var fraction = (float)(_time - index);
            var before = index < 0 ? _previous : filtered[index];
            var after = filtered[index + 1];
            output.Add(ToInt16(before + ((after - before) * fraction)));
            _time += _step;
        }
        _time -= filtered.Length;
        _previous = filtered[^1];
        return [.. output];
    }

    private float[] Mono(ReadOnlySpan<byte> interleaved)
    {
        var frames = interleaved.Length / _input.BytesPerFrame;
        var mono = new float[frames];
        var averaged = _input.Channels == 2 ? 2 : 1;
        for (var frame = 0; frame < frames; frame++)
        {
            var offset = frame * _input.BytesPerFrame;
            var sum = 0f;
            for (var channel = 0; channel < averaged; channel++)
            {
                sum += Sample(interleaved[(offset + (channel * _input.BytesPerSample))..]);
            }
            mono[frame] = sum / averaged;
        }
        return mono;
    }

    private float Sample(ReadOnlySpan<byte> bytes) => _input.Encoding switch
    {
        SampleEncoding.Float32 => BinaryPrimitives.ReadSingleLittleEndian(bytes),
        SampleEncoding.Int16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32_768f,
        SampleEncoding.Int24 => ((bytes[0] | (bytes[1] << 8) | (bytes[2] << 16)) << 8 >> 8) / 8_388_608f,
        SampleEncoding.Int32 => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2_147_483_648f,
        _ => throw new ArgumentOutOfRangeException(nameof(bytes)),
    };

    private float[] Filter(float[] samples, float[] taps)
    {
        var joined = new float[_history.Length + samples.Length];
        _history.CopyTo(joined, 0);
        samples.CopyTo(joined, _history.Length);
        var filtered = new float[samples.Length];
        for (var index = 0; index < samples.Length; index++)
        {
            var sum = 0f;
            for (var tap = 0; tap < taps.Length; tap++)
            {
                sum += taps[tap] * joined[index + tap];
            }
            filtered[index] = sum;
        }
        Array.Copy(joined, joined.Length - _history.Length, _history, 0, _history.Length);
        return filtered;
    }

    /// <summary>A windowed-sinc low-pass (Blackman window), unity gain; the cutoff is a fraction of the input rate.</summary>
    private static float[] LowPass(double cutoff)
    {
        var taps = new double[FilterTaps];
        var middle = (FilterTaps - 1) / 2.0;
        for (var index = 0; index < FilterTaps; index++)
        {
            var x = index - middle;
            var sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            var window = 0.42 - (0.5 * Math.Cos(2 * Math.PI * index / (FilterTaps - 1))) + (0.08 * Math.Cos(4 * Math.PI * index / (FilterTaps - 1)));
            taps[index] = sinc * window;
        }
        var total = taps.Sum();
        return [.. taps.Select(tap => (float)(tap / total))];
    }

    private static short ToInt16(float sample) => (short)Math.Clamp(Math.Round(sample * 32_767f), short.MinValue, short.MaxValue);
}
