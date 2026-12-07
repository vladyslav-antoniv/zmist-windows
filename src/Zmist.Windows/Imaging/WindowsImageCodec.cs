using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Zmist.Core.Answers;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;

namespace Zmist.Windows.Imaging;

/// <summary>
/// JPEG at most a given long side, white behind transparency, turned upright by its EXIF
/// orientation, at the Mac's quality (<see cref="Budgets.JpegQuality"/>). <c>Windows.Graphics.Imaging</c>.
/// </summary>
public sealed class WindowsImageCodec : IImageCodec
{
    public async Task<EncodedImage> JpegAsync(byte[] imageData, int longSide, CancellationToken cancellationToken = default)
    {
        try
        {
            using var input = await WinRtStreams.FromBytesAsync(imageData);
            var decoder = await BitmapDecoder.CreateAsync(input);
            var scale = Math.Min(1, (double)longSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var scaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
            var scaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
            var transform = new BitmapTransform { ScaledWidth = scaledWidth, ScaledHeight = scaledHeight, InterpolationMode = BitmapInterpolationMode.Fant };
            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            cancellationToken.ThrowIfCancellationRequested();
            // EXIF orientation is applied after the scale: a quarter turn swaps the sides.
            var turned = decoder.OrientedPixelWidth != decoder.PixelWidth;
            var (width, height) = turned ? (scaledHeight, scaledWidth) : (scaledWidth, scaledHeight);
            var bgra = pixels.DetachPixelData();
            OnWhite(bgra);
            return new EncodedImage(await EncodeJpegAsync(bgra, width, height), (int)width, (int)height);
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            throw IngestionException.Unreadable($"The image could not be decoded (0x{error.HResult:X8}).");
        }
    }

    /// <summary>JPEG of BGRA pixels, alpha ignored.</summary>
    internal static async Task<byte[]> EncodeJpegAsync(byte[] bgra, uint width, uint height)
    {
        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)Budgets.JpegQuality, PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, bgra);
        await encoder.FlushAsync();
        return await WinRtStreams.ToBytesAsync(output);
    }

    /// <summary>Premultiplied BGRA over white: each channel gains what the alpha leaves uncovered.</summary>
    private static void OnWhite(byte[] bgra)
    {
        for (var index = 0; index < bgra.Length; index += 4)
        {
            var uncovered = 255 - bgra[index + 3];
            bgra[index] = (byte)Math.Min(255, bgra[index] + uncovered);
            bgra[index + 1] = (byte)Math.Min(255, bgra[index + 1] + uncovered);
            bgra[index + 2] = (byte)Math.Min(255, bgra[index + 2] + uncovered);
            bgra[index + 3] = 255;
        }
    }
}
