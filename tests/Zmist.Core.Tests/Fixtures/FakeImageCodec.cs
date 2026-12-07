using System.Globalization;
using System.Text;
using Zmist.Core.Answers;
using Zmist.Core.FileIngestion;

namespace Zmist.Core.Tests.Fixtures;

/// <summary>
/// Reads the stand-in images of <see cref="FixtureFactory.Image"/>: no pixels, only a size. Resizing
/// keeps the proportions and caps the long side, as WIC does on Windows.
/// </summary>
public sealed class FakeImageCodec : IImageCodec
{
    public EncodedImage Jpeg(byte[] imageData, int longSide)
    {
        var (width, height) = Size(imageData);
        var scale = Math.Min(1, (double)longSide / Math.Max(width, height));
        var scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        return new EncodedImage(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"FAKEIMG:{scaledWidth}x{scaledHeight}")), scaledWidth, scaledHeight);
    }

    public (int Width, int Height) Size(byte[] imageData)
    {
        var text = Encoding.ASCII.GetString(imageData);
        if (!text.StartsWith("FAKEIMG:", StringComparison.Ordinal))
        {
            throw IngestionException.Unreadable("The image could not be decoded.");
        }
        var parts = text["FAKEIMG:".Length..].Split('x');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}
