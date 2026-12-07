using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace Zmist.Core.FileIngestion;

/// <summary>PDF with text: one page per PDF page, the text PdfPig finds on it.</summary>
public sealed class PdfExtractor : IPageExtractor
{
    public Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Extract(path));

    public static Extraction Extract(string path)
    {
        using var document = Open(path);
        return new Extraction([.. document.GetPages().Select(page => new ExtractedPage(page.Number, "", PageText(page)))]);
    }

    /// <summary>Words joined by spaces, lines by line breaks, as a reader would copy them.</summary>
    public static string PageText(UglyToad.PdfPig.Content.Page page)
    {
        var lines = page.GetWords()
            .GroupBy(word => Math.Round(word.BoundingBox.Bottom, 0))
            .OrderByDescending(line => line.Key)
            .Select(line => string.Join(" ", line.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text)));
        return string.Join("\n", lines).Trim();
    }

    public static PdfDocument Open(string path)
    {
        try
        {
            return PdfDocument.Open(path);
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new IngestionException(IngestionFailure.PasswordProtected, "The PDF is password-protected.");
        }
        catch (Exception error) when (error is UglyToad.PdfPig.Core.PdfDocumentFormatException or IOException or InvalidOperationException or ArgumentException)
        {
            throw IngestionException.Unreadable($"The PDF could not be opened: {error.Message}");
        }
    }
}
