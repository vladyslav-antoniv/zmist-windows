using UglyToad.PdfPig;

namespace Zmist.Core.FileIngestion;

/// <summary>What the visual-page check needs from a PDF page: its size and where its text is.</summary>
public sealed record PdfPageLayout(int Number, double Width, double Height, IReadOnlyList<PageRect> TextRectangles);

public static class PdfPages
{
    /// <summary>
    /// A word's box as tall as its line: from the descent to the ascent of its font size, as the
    /// Mac's PDFKit reports a selection by line. A tight glyph box would leave the edges of
    /// letters behind as "ink".
    /// </summary>
    private static PageRect LineBox(UglyToad.PdfPig.Content.Word word, double originX, double originY)
    {
        var letters = word.Letters;
        if (letters.Count == 0)
        {
            return default;
        }
        var size = letters.Max(letter => letter.PointSize);
        var baseline = letters.Min(letter => letter.StartBaseLine.Y);
        var left = Math.Min(word.BoundingBox.Left, letters.Min(letter => letter.StartBaseLine.X));
        var right = Math.Max(word.BoundingBox.Right, letters.Max(letter => letter.EndBaseLine.X));
        var bottom = Math.Min(word.BoundingBox.Bottom, baseline - size * 0.3);
        var top = Math.Max(word.BoundingBox.Top, baseline + size);
        return new PageRect(left - originX, bottom - originY, right - left, top - bottom);
    }

    /// <summary>The media box size and the word rectangles of every page, in page points.</summary>
    public static List<PdfPageLayout> Layouts(string path)
    {
        using var document = PdfExtractor.Open(path);
        return [.. document.GetPages().Select(page =>
        {
            var box = page.MediaBox.Bounds;
            return new PdfPageLayout(page.Number, box.Width, box.Height,
                [.. page.GetWords().Select(word => LineBox(word, box.Left, box.Bottom)).Where(rect => rect.Width > 0 && rect.Height > 0)]);
        })];
    }
}
