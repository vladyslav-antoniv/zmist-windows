using System.Buffers.Binary;
using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;

namespace Zmist.Core.Tests.AudioCapture;

public class PcmConverterTests
{
    private static byte[] Interleave(CaptureFormat format, int frames, Func<int, int, double> sample)
    {
        var bytes = new byte[frames * format.BytesPerFrame];
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < format.Channels; channel++)
            {
                var span = bytes.AsSpan((frame * format.BytesPerFrame) + (channel * format.BytesPerSample));
                var value = sample(frame, channel);
                switch (format.Encoding)
                {
                    case SampleEncoding.Float32:
                        BinaryPrimitives.WriteSingleLittleEndian(span, (float)value);
                        break;
                    case SampleEncoding.Int16:
                        BinaryPrimitives.WriteInt16LittleEndian(span, (short)Math.Round(value * 32_767));
                        break;
                    case SampleEncoding.Int24:
                        var int24 = (int)Math.Round(value * 8_388_607);
                        span[0] = (byte)int24;
                        span[1] = (byte)(int24 >> 8);
                        span[2] = (byte)(int24 >> 16);
                        break;
                    case SampleEncoding.Int32:
                        BinaryPrimitives.WriteInt32LittleEndian(span, (int)Math.Round(value * 2_147_483_647));
                        break;
                }
            }
        }
        return bytes;
    }

    private static double Tone(int frame, int rate, double hertz, double amplitude = 0.5) => amplitude * Math.Sin(2 * Math.PI * hertz * frame / rate);

    private static List<short> ConvertInChunks(PcmConverter converter, byte[] bytes, int frameBytes, int framesPerChunk)
    {
        var output = new List<short>();
        for (var offset = 0; offset < bytes.Length; offset += framesPerChunk * frameBytes)
        {
            output.AddRange(converter.Convert(bytes.AsSpan(offset, Math.Min(framesPerChunk * frameBytes, bytes.Length - offset))));
        }
        return output;
    }

    private static double Rms(IEnumerable<short> samples, int skip = 200) =>
        Math.Sqrt(samples.Skip(skip).Select(sample => (sample / 32_767.0) * (sample / 32_767.0)).Average());

    [Fact]
    public void FortyEightKilohertzStereoFloatBecomesOneSecondOfSixteenKilohertzMono()
    {
        var format = new CaptureFormat(48_000, 2, SampleEncoding.Float32);
        var bytes = Interleave(format, 48_000, (frame, _) => Tone(frame, 48_000, 440));
        var output = ConvertInChunks(new PcmConverter(format), bytes, format.BytesPerFrame, 480);
        Assert.InRange(output.Count, Budgets.AudioSampleRate - 1, Budgets.AudioSampleRate + 1);
        Assert.InRange(Rms(output), 0.5 / Math.Sqrt(2) * 0.95, 0.5 / Math.Sqrt(2) * 1.05);
    }

    [Theory]
    [InlineData(441)]
    [InlineData(137)]
    [InlineData(1)]
    public void FortyFourPointOneKilohertzDoesNotDriftOverManyBuffers(int framesPerChunk)
    {
        var format = new CaptureFormat(44_100, 1, SampleEncoding.Int16);
        var bytes = Interleave(format, 44_100 * 10, (frame, _) => Tone(frame, 44_100, 300));
        var whole = new PcmConverter(format).Convert(bytes);
        var chunked = ConvertInChunks(new PcmConverter(format), bytes, format.BytesPerFrame, framesPerChunk);
        Assert.InRange(chunked.Count, (Budgets.AudioSampleRate * 10) - 1, (Budgets.AudioSampleRate * 10) + 1);
        Assert.Equal(whole.Length, chunked.Count);
        Assert.All(whole.Zip(chunked), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0, 1));
    }

    [Fact]
    public void BufferEdgesMakeNoClick()
    {
        var format = new CaptureFormat(48_000, 1, SampleEncoding.Float32);
        var bytes = Interleave(format, 48_000, (frame, _) => Tone(frame, 48_000, 200));
        var output = ConvertInChunks(new PcmConverter(format), bytes, format.BytesPerFrame, 441);
        // A 200 Hz tone at 0.5 moves at most 0.5 × 2π × 200 / 16,000 ≈ 0.04 of full scale between samples.
        var largestJump = output.Zip(output.Skip(1)).Skip(100).Max(pair => Math.Abs(pair.First - pair.Second) / 32_767.0);
        Assert.True(largestJump < 0.045, $"jump {largestJump}");
    }

    [Fact]
    public void WithMoreThanTwoChannelsOnlyTheFirstIsHeard()
    {
        var format = new CaptureFormat(48_000, 6, SampleEncoding.Float32);
        var bytes = Interleave(format, 48_000, (frame, channel) => channel == 0 ? 0 : Tone(frame, 48_000, 500, 0.9));
        Assert.True(Rms(new PcmConverter(format).Convert(bytes)) < 0.001);
    }

    [Fact]
    public void TwoChannelsAreAveraged()
    {
        var format = new CaptureFormat(16_000, 2, SampleEncoding.Int16);
        var bytes = Interleave(format, 10, (_, channel) => channel == 0 ? 0.5 : 0);
        Assert.All(new PcmConverter(format).Convert(bytes), sample => Assert.InRange(sample, 8_190, 8_194));
    }

    [Theory]
    [InlineData(SampleEncoding.Int16)]
    [InlineData(SampleEncoding.Int24)]
    [InlineData(SampleEncoding.Int32)]
    [InlineData(SampleEncoding.Float32)]
    public void EveryIntegerWidthIsReadAtTheSameLevel(SampleEncoding encoding)
    {
        var format = new CaptureFormat(16_000, 1, encoding);
        var bytes = Interleave(format, 4, (frame, _) => frame % 2 == 0 ? 0.25 : -0.25);
        var output = new PcmConverter(format).Convert(bytes);
        Assert.Equal(4, output.Length);
        Assert.All(output, sample => Assert.InRange(Math.Abs((int)sample), 8_191, 8_192));
        Assert.Equal([1, -1, 1, -1], output.Select(sample => Math.Sign(sample)));
    }

    [Fact]
    public void SoundAboveEightKilohertzDoesNotFoldIntoTheVoiceBand()
    {
        var format = new CaptureFormat(48_000, 1, SampleEncoding.Float32);
        var bytes = Interleave(format, 48_000, (frame, _) => Tone(frame, 48_000, 12_000));
        Assert.True(Rms(new PcmConverter(format).Convert(bytes)) < 0.01);
    }

    [Fact]
    public void AFormatWithoutChannelsIsRefused()
    {
        var error = Assert.Throws<AudioCaptureException>(() => new PcmConverter(new CaptureFormat(48_000, 0, SampleEncoding.Float32)));
        Assert.Equal(AudioCaptureFailure.FormatNotSupported, error.Failure);
    }
}

public class PlaybackRouteTests
{
    [Theory]
    [InlineData(EndpointFormFactor.Speakers)]
    [InlineData(EndpointFormFactor.DigitalAudioDisplayDevice)]
    public void SpeakersAndDisplaysAreLoudspeakers(EndpointFormFactor formFactor) => Assert.True(PlaybackRoute.IsLoudspeaker(formFactor));

    [Theory]
    [InlineData(EndpointFormFactor.Headphones)]
    [InlineData(EndpointFormFactor.Headset)]
    [InlineData(EndpointFormFactor.Handset)]
    [InlineData(EndpointFormFactor.LineLevel)]
    [InlineData(EndpointFormFactor.Spdif)]
    [InlineData(EndpointFormFactor.UnknownFormFactor)]
    [InlineData(EndpointFormFactor.UnknownDigitalPassthrough)]
    [InlineData(EndpointFormFactor.RemoteNetworkDevice)]
    public void EverythingElseIsTakenForHeadphones(EndpointFormFactor formFactor) => Assert.False(PlaybackRoute.IsLoudspeaker(formFactor));
}

public class AudioErrorsTests
{
    [Theory]
    [InlineData(unchecked((int)0x8007_0005), AudioCaptureFailure.PermissionMissing)]
    [InlineData(unchecked((int)0x8889_0004), AudioCaptureFailure.NoDevice)]
    [InlineData(unchecked((int)0x8007_0490), AudioCaptureFailure.NoDevice)]
    [InlineData(unchecked((int)0x8889_0008), AudioCaptureFailure.FormatNotSupported)]
    [InlineData(unchecked((int)0x8889_000A), AudioCaptureFailure.SystemCallFailed)]
    public void WindowsAudioErrorsBecomeWhatTheUserIsTold(int hresult, AudioCaptureFailure expected)
    {
        var error = AudioErrors.FromHResult(hresult, "open the microphone");
        Assert.Equal(expected, error.Failure);
        Assert.Contains($"0x{unchecked((uint)hresult):X8}", error.Message, StringComparison.Ordinal);
    }
}
