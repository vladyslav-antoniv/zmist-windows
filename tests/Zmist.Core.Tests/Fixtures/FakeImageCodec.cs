using Zmist.Core.Answers;
using Zmist.Core.FileIngestion;

namespace Zmist.Core.Tests.Fixtures;

/// <summary>
/// Reads the stand-in images of <see cref="FixtureFactory.Image"/>: a JPEG frame header without
/// pixels. Resizing keeps the proportions and caps the long side, as the Windows codec does.
/// </summary>
public sealed class FakeImageCodec : IImageCodec
{
    public Task<EncodedImage> JpegAsync(byte[] imageData, int longSide, CancellationToken cancellationToken = default)
    {
        var (width, height) = JpegHeader.Size(imageData);
        var scale = Math.Min(1, (double)longSide / Math.Max(width, height));
        var scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        return Task.FromResult(new EncodedImage(FixtureFactory.Image(scaledWidth, scaledHeight), scaledWidth, scaledHeight));
    }
}
