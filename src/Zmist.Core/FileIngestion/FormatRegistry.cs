using Zmist.Core.Storage.Records;

namespace Zmist.Core.FileIngestion;

/// <summary>Picks the reader for a file by its extension (1.0 spec §3.8).</summary>
public sealed class FormatRegistry(IImageCodec images)
{
    public static MaterialFormat FormatOf(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant() switch
    {
        "pdf" => MaterialFormat.Pdf,
        "docx" => MaterialFormat.Docx,
        "pptx" => MaterialFormat.Pptx,
        "txt" or "text" or "swift" or "py" or "js" or "ts" or "java" or "kt" or "c" or "h" or "cpp" or "json" or "yaml" or "yml" or "html" or "css" => MaterialFormat.Txt,
        "md" or "markdown" => MaterialFormat.Markdown,
        "csv" => MaterialFormat.Csv,
        "jpg" or "jpeg" or "png" or "heic" => MaterialFormat.Image,
        "xlsx" => MaterialFormat.Xlsx,
        "mp4" or "mov" or "m4v" or "avi" or "mkv" => throw IngestionException.Unsupported("Video is not supported. Add the slides or a transcript instead."),
        "mp3" or "m4a" or "wav" or "aac" or "flac" => throw IngestionException.Unsupported("Audio is not supported. Add a transcript instead."),
        "zip" or "rar" or "7z" or "tar" or "gz" => throw IngestionException.Unsupported("Archives are not supported. Unpack them and add the files."),
        "key" or "pages" or "numbers" => throw IngestionException.Unsupported("Keynote, Pages and Numbers files are not supported. Export to PDF first."),
        "doc" or "ppt" => throw IngestionException.Unsupported("Old Office formats are not supported. Save as DOCX or PPTX, or export to PDF."),
        _ => throw IngestionException.Unsupported("This file type is not supported. Export it to PDF or plain text."),
    };

    public IPageExtractor ExtractorFor(MaterialFormat format) => format switch
    {
        MaterialFormat.Pdf => new PdfExtractor(),
        MaterialFormat.Docx => new DocxExtractor(images),
        MaterialFormat.Pptx => new PptxExtractor(images),
        MaterialFormat.Txt or MaterialFormat.PastedText => new PlainTextExtractor(),
        MaterialFormat.Markdown => new MarkdownExtractor(),
        MaterialFormat.Csv => new CsvExtractor(),
        MaterialFormat.Image => new ImageExtractor(images),
        MaterialFormat.Xlsx => new XlsxExtractor(),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
