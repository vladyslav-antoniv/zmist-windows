using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using Zmist.Core.Answers;
using Zmist.Core.FileIngestion;

namespace Zmist.Core.Tests.Fixtures;

/// <summary>
/// A small software renderer for the test PDFs: strokes and fills from the page's paths, letters as
/// their glyph boxes. Windows renders with <c>Windows.Data.Pdf</c>; this one runs on macOS too, so
/// the visual-page rules are tested on both.
/// </summary>
public sealed class RasterPdfRenderer : IPdfPageRenderer
{
    public Task<byte[]> RenderGrayAsync(string pdfPath, int pageIndex, int width, int height, CancellationToken cancellationToken = default)
    {
        using var document = PdfDocument.Open(pdfPath);
        var page = document.GetPage(pageIndex + 1);
        var box = page.MediaBox.Bounds;
        var scale = width / box.Width;
        var pixels = Enumerable.Repeat((byte)255, width * height).ToArray();
        void Plot(double x, double y, int radius)
        {
            var px = (int)Math.Round((x - box.Left) * scale);
            var py = (int)Math.Round(height - (y - box.Bottom) * scale);
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    int cx = px + dx, cy = py + dy;
                    if (cx >= 0 && cx < width && cy >= 0 && cy < height)
                    {
                        pixels[cy * width + cx] = 0;
                    }
                }
            }
        }
        void Fill(PdfRectangle rect)
        {
            for (var y = rect.Bottom; y <= rect.Top; y += 0.5 / scale)
            {
                for (var x = rect.Left; x <= rect.Right; x += 0.5 / scale)
                {
                    Plot(x, y, 0);
                }
            }
        }
        foreach (var path in page.Paths)
        {
            foreach (var subpath in path)
            {
                if (path.IsFilled && subpath.GetBoundingRectangle() is { } bounds)
                {
                    Fill(bounds);
                }
                if (!path.IsStroked)
                {
                    continue;
                }
                var radius = Math.Max(0, (int)Math.Round(path.LineWidth * scale / 2));
                PdfPoint? current = null;
                PdfPoint? start = null;
                foreach (var command in subpath.Commands)
                {
                    switch (command)
                    {
                        case PdfSubpath.Move move:
                            current = move.Location;
                            start = move.Location;
                            break;
                        case PdfSubpath.Line line:
                            Segment(line.From, line.To);
                            current = line.To;
                            break;
                        case PdfSubpath.Close when current is { } from && start is { } to:
                            Segment(from, to);
                            current = to;
                            break;
                    }
                }
                void Segment(PdfPoint from, PdfPoint to)
                {
                    var steps = Math.Max(1, (int)(Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)) * scale * 2));
                    for (var step = 0; step <= steps; step++)
                    {
                        var t = (double)step / steps;
                        Plot(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t, radius);
                    }
                }
            }
        }
        foreach (var letter in page.Letters)
        {
            Fill(letter.BoundingBox);
        }
        return Task.FromResult(pixels);
    }

    public Task<EncodedImage> RenderJpegAsync(string pdfPath, int pageIndex, int longSide, CancellationToken cancellationToken = default)
    {
        using var document = PdfDocument.Open(pdfPath);
        var box = document.GetPage(pageIndex + 1).MediaBox.Bounds;
        var scale = longSide / Math.Max(box.Width, box.Height);
        return new FakeImageCodec().JpegAsync(FixtureFactory.Image(Math.Max(1, (int)(box.Width * scale)), Math.Max(1, (int)(box.Height * scale))), longSide, cancellationToken);
    }
}
