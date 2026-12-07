using NAudio.Wave;
using Zmist.Core.AudioCapture;
using Zmist.Windows.Audio;

namespace Zmist.Windows.Tests.Audio;

public class CaptureFormatsTests
{
    [Fact]
    public void TheUsualSharedModeMixFormatIsFloat()
    {
        var mix = new WaveFormatExtensible(48_000, 32, 2, AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT, 32, 3);
        Assert.Equal(new CaptureFormat(48_000, 2, SampleEncoding.Float32), CaptureFormats.From(mix));
    }

    [Fact]
    public void ExtensiblePcmIsReadByItsContainerWidth()
    {
        var mix = new WaveFormatExtensible(44_100, 24, 2, AudioMediaSubtypes.MEDIASUBTYPE_PCM, 24, 3);
        Assert.Equal(new CaptureFormat(44_100, 2, SampleEncoding.Int24), CaptureFormats.From(mix));
    }

    [Fact]
    public void PlainSixteenBitPcm() => Assert.Equal(new CaptureFormat(16_000, 1, SampleEncoding.Int16), CaptureFormats.From(new WaveFormat(16_000, 16, 1)));

    [Fact]
    public void EightBitPcmIsRefusedNotMisread()
    {
        var error = Assert.Throws<AudioCaptureException>(() => CaptureFormats.From(new WaveFormat(8_000, 8, 1)));
        Assert.Equal(AudioCaptureFailure.FormatNotSupported, error.Failure);
    }
}
