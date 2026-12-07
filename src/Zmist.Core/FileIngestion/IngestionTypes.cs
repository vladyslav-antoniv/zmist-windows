using Zmist.Core.Answers;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.FileIngestion;

/// <summary>What the user adds: a file from disk, or text pasted into Zmist.</summary>
public abstract record MaterialSource
{
    private MaterialSource()
    {
    }

    public sealed record FromFile(string Path) : MaterialSource;

    public sealed record PastedText(string Name, string Text) : MaterialSource;

    public string DisplayName => this switch
    {
        FromFile file => System.IO.Path.GetFileName(file.Path),
        PastedText pasted => pasted.Name,
        _ => "",
    };
}

/// <summary>One page as a format reader produced it, before anything is paid for.</summary>
/// <param name="Image">The picture of a page whose image is the page itself: a photo, a picture on a slide, a scan.</param>
public sealed record ExtractedPage(int Number, string Section, string Text, EncodedImage? Image = null);

public enum IngestionFailure
{
    /// <summary>Video, audio, archives, Keynote, Pages (1.0 spec §3.8): the message says what to do instead.</summary>
    UnsupportedFormat,
    PasswordProtected,
    TooLarge,
    SpaceFull,
    Unreadable,
    Empty,
}

public sealed class IngestionException(IngestionFailure failure, string detail) : Exception(detail)
{
    public IngestionFailure Failure { get; } = failure;

    public static IngestionException Unreadable(string reason) => new(IngestionFailure.Unreadable, reason);

    public static IngestionException Unsupported(string advice) => new(IngestionFailure.UnsupportedFormat, advice);
}

/// <summary>The steps of 1.0 spec §3.3 «Pipeline». A file's <c>completed_step</c> is the last one finished.</summary>
public enum IngestionStep
{
    Copied = 1,
    Registered,
    TextExtracted,
    WordIndexed,
    VisualPagesDetected,
    Described,
    Counted,
    Mapped,
    Embedded,
}

public abstract record AddOutcome
{
    private AddOutcome()
    {
    }

    public sealed record Added(long FileId) : AddOutcome;

    /// <summary>The same bytes are already there: nothing was processed (§6.3).</summary>
    public sealed record AlreadyPresent(long FileId) : AddOutcome;
}

/// <summary>What a format reader found in a file.</summary>
/// <param name="TableRowCount">Rows in the source table, header rows included, before the cut; null for a file that is not a table.</param>
public sealed record Extraction(IReadOnlyList<ExtractedPage> Pages, int? TableRowCount = null);

/// <summary>Reads the pages of one format.</summary>
public interface IPageExtractor
{
    Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Writes a 2–5 sentence description of a visual page, or transcribes a scan verbatim. Haiku in the app.</summary>
public interface IPageDescriber
{
    Task<string> DescribeAsync(ExtractedPage page, EncodedImage image, bool isScan, long fileId, CancellationToken cancellationToken = default);
}

/// <summary>Writes the two-level map of a file (1.0 spec §3.6). Haiku in the app.</summary>
public interface IMapWriter
{
    Task<FileMap> WriteMapAsync(string fileName, IReadOnlyList<Page> pages, long fileId, CancellationToken cancellationToken = default);
}

/// <summary>Turns text into vectors for search.</summary>
public interface IEmbedder
{
    int Dimensions { get; }

    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}

/// <summary>Decodes and re-encodes images: <c>Windows.Graphics.Imaging</c> on Windows; a fake in the Core tests.</summary>
public interface IImageCodec
{
    /// <summary>The picture as a JPEG at most <paramref name="longSide"/> on its long side, white behind transparency.</summary>
    /// <exception cref="IngestionException">The data is not a picture the codec can decode.</exception>
    Task<EncodedImage> JpegAsync(byte[] imageData, int longSide, CancellationToken cancellationToken = default);
}

/// <summary>Renders PDF pages: <c>Windows.Data.Pdf</c> on Windows; a fake in the Core tests.</summary>
public interface IPdfPageRenderer
{
    /// <summary>The page as 8-bit gray pixels, rows top to bottom, white background.</summary>
    Task<byte[]> RenderGrayAsync(string pdfPath, int pageIndex, int width, int height, CancellationToken cancellationToken = default);

    /// <summary>The page as a JPEG at most <paramref name="longSide"/> on its long side.</summary>
    Task<EncodedImage> RenderJpegAsync(string pdfPath, int pageIndex, int longSide, CancellationToken cancellationToken = default);
}
