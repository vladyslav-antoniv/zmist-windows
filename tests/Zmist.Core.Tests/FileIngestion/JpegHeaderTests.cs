using Zmist.Core.FileIngestion;

namespace Zmist.Core.Tests.FileIngestion;

public class JpegHeaderTests
{
    private static byte[] Segment(byte marker, params byte[] body) => [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    private static byte[] Frame(byte marker, int width, int height) => Segment(marker, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00);

    [Fact]
    public void TheSizeIsReadAfterTablesThatComeBeforeTheFrame()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xE0, "JFIF\0"u8.ToArray()), .. Segment(0xDB, new byte[65]), .. Segment(0xC4, new byte[30]), .. Frame(0xC0, 2_880, 1_800), 0xFF, 0xD9];
        Assert.Equal((2_880, 1_800), JpegHeader.Size(jpeg));
    }

    [Fact]
    public void AProgressiveJpegIsMeasuredToo()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Frame(0xC2, 640, 480), 0xFF, 0xD9];
        Assert.Equal((640, 480), JpegHeader.Size(jpeg));
    }

    [Fact]
    public void APngIsAnErrorNotZeroByZero()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Throws<IngestionException>(() => JpegHeader.Size(png));
    }

    [Fact]
    public void AJpegCutBeforeItsFrameIsAnError()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xDB, new byte[65])];
        Assert.Throws<IngestionException>(() => JpegHeader.Size(jpeg));
    }
}
