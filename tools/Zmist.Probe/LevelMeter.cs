using Zmist.Core.AudioCapture;
using Zmist.Core.Storage.Records;

namespace Zmist.Probe;

/// <summary>How loud each channel was in each second: RMS and peak in dBFS, and whether a voice was heard.</summary>
internal sealed class LevelMeter
{
    private sealed class Second
    {
        public double SumOfSquares;
        public long Samples;
        public int Peak;
        public bool Voiced;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<(Speaker Channel, int Second), Second> _seconds = [];

    public void Add(AudioChunk chunk)
    {
        var key = (chunk.Channel, (int)chunk.CapturedAt.TotalSeconds);
        lock (_lock)
        {
            if (!_seconds.TryGetValue(key, out var second))
            {
                _seconds[key] = second = new Second();
            }
            foreach (var sample in chunk.Samples)
            {
                second.SumOfSquares += (double)sample * sample;
                second.Peak = Math.Max(second.Peak, Math.Abs((int)sample));
            }
            second.Samples += chunk.Samples.Length;
            second.Voiced |= VoiceActivityGate.IsVoiced(chunk.Samples);
        }
    }

    /// <summary>"-23 dBFS, peak -9, voice" or "no sound delivered".</summary>
    public string Describe(Speaker channel, int second)
    {
        lock (_lock)
        {
            if (!_seconds.TryGetValue((channel, second), out var heard) || heard.Samples == 0)
            {
                return "no sound delivered     ";
            }
            var rms = Math.Sqrt(heard.SumOfSquares / heard.Samples);
            return $"{Decibels(rms),4:0} dBFS, peak {Decibels(heard.Peak),4:0}{(heard.Voiced ? ", voice" : "       ")}";
        }
    }

    private static double Decibels(double level) => level <= 0 ? -96 : Math.Max(-96, 20 * Math.Log10(level / 32_768));
}
