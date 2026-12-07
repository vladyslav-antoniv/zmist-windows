using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Windows.Imaging;

namespace Zmist.Windows.Tests.Imaging;

public class WindowsImageCodecTests
{
    /// <summary>A PNG whose left half is opaque black and right half fully transparent.</summary>
    private static async Task<byte[]> HalfTransparentPngAsync(uint width, uint height)
    {
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width / 2; x++)
            {
                bgra[((y * width) + x) * 4 + 3] = 255;
            }
        }
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, width, height, 96, 96, bgra);
        await encoder.FlushAsync();
        return await WinRtStreams.ToBytesAsync(output);
    }

    private static async Task<byte[]> DecodeBgraAsync(byte[] jpeg)
    {
        using var input = await WinRtStreams.FromBytesAsync(jpeg);
        var decoder = await BitmapDecoder.CreateAsync(input);
        return (await decoder.GetPixelDataAsync()).DetachPixelData();
    }

    [Fact]
    public async Task AWideImageIsCappedOnItsLongSideAndKeepsItsProportions()
    {
        var image = await new WindowsImageCodec().JpegAsync(await HalfTransparentPngAsync(2_000, 1_000), Budgets.ImageLongSidePixels);
        Assert.Equal((1_280, 640), (image.PixelWidth, image.PixelHeight));
        Assert.Equal((1_280, 640), JpegHeader.Size(image.Jpeg));
    }

    [Fact]
    public async Task TransparencyBecomesWhiteNotBlack()
    {
        var image = await new WindowsImageCodec().JpegAsync(await HalfTransparentPngAsync(200, 100), Budgets.ImageLongSidePixels);
        var pixels = await DecodeBgraAsync(image.Jpeg);
        var rightEdge = ((50 * 200) + 190) * 4;
        var leftEdge = ((50 * 200) + 10) * 4;
        Assert.InRange(pixels[rightEdge], 240, 255);
        Assert.InRange(pixels[leftEdge], 0, 15);
    }

    [Fact]
    public async Task ASmallImageIsNotEnlarged()
    {
        var image = await new WindowsImageCodec().JpegAsync(await HalfTransparentPngAsync(300, 200), Budgets.ImageLongSidePixels);
        Assert.Equal((300, 200), (image.PixelWidth, image.PixelHeight));
    }

    [Fact]
    public async Task BytesThatAreNoImageAreUnreadable()
    {
        var error = await Assert.ThrowsAsync<IngestionException>(() => new WindowsImageCodec().JpegAsync("not an image"u8.ToArray(), 1_280));
        Assert.Equal(IngestionFailure.Unreadable, error.Failure);
    }
}
