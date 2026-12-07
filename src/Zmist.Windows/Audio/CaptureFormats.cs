using NAudio.Wave;
using Zmist.Core.AudioCapture;

namespace Zmist.Windows.Audio;

/// <summary>The device's mix format, as the converter reads it.</summary>
internal static class CaptureFormats
{
    /// <exception cref="AudioCaptureException">An encoding Zmist does not read (not PCM or 32-bit float).</exception>
    public static CaptureFormat From(WaveFormat format)
    {
        var isFloat = format is WaveFormatExtensible extensible
            ? extensible.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT
            : format.Encoding == WaveFormatEncoding.IeeeFloat;
        var isPcm = format is WaveFormatExtensible pcm
            ? pcm.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_PCM
            : format.Encoding == WaveFormatEncoding.Pcm;
        SampleEncoding? encoding = (isFloat, isPcm, format.BitsPerSample) switch
        {
            (true, _, 32) => SampleEncoding.Float32,
            (_, true, 16) => SampleEncoding.Int16,
            (_, true, 24) => SampleEncoding.Int24,
            (_, true, 32) => SampleEncoding.Int32,
            _ => null,
        };
        return encoding is { } known
            ? new CaptureFormat(format.SampleRate, format.Channels, known)
            : throw new AudioCaptureException(AudioCaptureFailure.FormatNotSupported, $"{format.Encoding}, {format.BitsPerSample} bits");
    }
}
