using System.Text;
using System.Xml;
using Zmist.Core.Answers;
using Zmist.Core.Costs;

namespace Zmist.Core.FileIngestion;

/// <summary>DOCX: paragraphs, headings as sections, tables as rows (1.0 spec §3.8). Embedded pictures become visual pages after the text.</summary>
public sealed class DocxExtractor(IImageCodec images) : IPageExtractor
{
    public Extraction Extract(string path)
    {
        using var archive = new OfficeArchive(path);
        var xml = archive.Data("word/document.xml") ?? throw IngestionException.Unreadable("No word/document.xml.");
        var pages = TextSplitter.Pages(Sections(xml));
        foreach (var media in archive.Paths.Where(each => each.StartsWith("word/media/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            if (archive.Data(media) is { } data && PictureOf(images, data) is { } image)
            {
                pages.Add(new ExtractedPage(pages.Count + 1, "", "", image));
            }
        }
        return new Extraction(pages);
    }

    /// <summary>A picture that cannot be decoded is skipped, as on the Mac: the text still counts.</summary>
    internal static EncodedImage? PictureOf(IImageCodec images, byte[] data)
    {
        try
        {
            return images.Jpeg(data, Budgets.ImageLongSidePixels);
        }
        catch (IngestionException)
        {
            return null;
        }
    }

    public static List<TextSplitter.Section> Sections(byte[] xml)
    {
        var sections = new List<TextSplitter.Section>();
        var title = "";
        var paragraphs = new List<string>();
        var paragraph = new StringBuilder();
        var isHeading = false;
        var tableDepth = 0;
        var row = new List<string>();
        var cell = "";
        void CloseSection()
        {
            if (paragraphs.Count > 0)
            {
                sections.Add(new TextSplitter.Section(title, [.. paragraphs]));
            }
            paragraphs.Clear();
        }
        var inText = false;
        try
        {
            using var reader = OfficeXml.Reader(xml);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var empty = reader.IsEmptyElement;
                        switch (reader.Name)
                        {
                            case "w:p":
                                paragraph.Clear();
                                isHeading = false;
                                if (empty)
                                {
                                    EndParagraph();
                                }
                                break;
                            case "w:pStyle":
                                var style = (reader.GetAttribute("w:val") ?? "").ToLowerInvariant();
                                isHeading = style.StartsWith("heading", StringComparison.Ordinal) || style == "title" || style.StartsWith("заголовок", StringComparison.Ordinal);
                                break;
                            case "w:t":
                                inText = !empty;
                                break;
                            case "w:tab":
                                paragraph.Append('\t');
                                break;
                            case "w:br":
                                paragraph.Append('\n');
                                break;
                            case "w:tbl":
                                tableDepth += empty ? 0 : 1;
                                break;
                            case "w:tr":
                                row = [];
                                break;
                            case "w:tc":
                                cell = "";
                                if (empty)
                                {
                                    row.Add(cell);
                                }
                                break;
                        }
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (inText)
                        {
                            paragraph.Append(reader.Value);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        switch (reader.Name)
                        {
                            case "w:t":
                                inText = false;
                                break;
                            case "w:p":
                                EndParagraph();
                                break;
                            case "w:tc":
                                row.Add(cell);
                                break;
                            case "w:tr":
                                paragraphs.Add(string.Join(" | ", row));
                                break;
                            case "w:tbl":
                                tableDepth -= 1;
                                break;
                        }
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            throw IngestionException.Unreadable($"Broken XML in the document: {error.Message}");
        }
        CloseSection();
        return sections;

        void EndParagraph()
        {
            var text = paragraph.ToString().Trim();
            if (tableDepth > 0)
            {
                cell += cell.Length == 0 ? text : " " + text;
            }
            else if (isHeading && text.Length > 0)
            {
                CloseSection();
                title = text;
            }
            else if (text.Length > 0)
            {
                paragraphs.Add(text);
            }
        }
    }
}

/// <summary>PPTX: one page per slide — its text, its speaker notes, its first picture. Slides are not rendered (1.0 spec §3.8).</summary>
public sealed class PptxExtractor(IImageCodec images) : IPageExtractor
{
    public Extraction Extract(string path)
    {
        using var archive = new OfficeArchive(path);
        const string prefix = "ppt/slides/slide";
        var slides = archive.Paths
            .Where(each => each.StartsWith(prefix, StringComparison.Ordinal) && each.EndsWith(".xml", StringComparison.Ordinal))
            .Select(each => (Number: int.TryParse(each[prefix.Length..^4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : -1, Path: each))
            .Where(slide => slide.Number >= 0)
            .OrderBy(slide => slide.Number)
            .ToList();
        var pages = new List<ExtractedPage>();
        foreach (var (_, slide) in slides)
        {
            var text = Text(archive.Data(slide));
            if (archive.RelationshipTargets(slide, "/notesSlide").FirstOrDefault() is { } notesPath)
            {
                var notes = Text(archive.Data(notesPath)).Trim();
                if (notes.Length > 0)
                {
                    text += "\n\nSpeaker notes: " + notes;
                }
            }
            EncodedImage? image = null;
            if (archive.RelationshipTargets(slide, "/image").FirstOrDefault() is { } picture && archive.Data(picture) is { } data)
            {
                image = DocxExtractor.PictureOf(images, data);
            }
            pages.Add(new ExtractedPage(pages.Count + 1, "", text.Trim(), image));
        }
        return new Extraction(pages);
    }

    /// <summary>The <c>a:t</c> runs of a slide, one line per <c>a:p</c> paragraph.</summary>
    public static string Text(byte[]? data)
    {
        if (data is null)
        {
            return "";
        }
        var lines = new List<string>();
        var line = new StringBuilder();
        var inText = false;
        try
        {
            using var reader = OfficeXml.Reader(data);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when reader.Name == "a:p":
                        line.Clear();
                        if (reader.IsEmptyElement)
                        {
                            lines.Add("");
                        }
                        break;
                    case XmlNodeType.Element when reader.Name == "a:t":
                        inText = !reader.IsEmptyElement;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (inText)
                        {
                            line.Append(reader.Value);
                        }
                        break;
                    case XmlNodeType.EndElement when reader.Name == "a:t":
                        inText = false;
                        break;
                    case XmlNodeType.EndElement when reader.Name == "a:p":
                        lines.Add(TextSplitter.TrimSpaces(line.ToString()));
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            throw IngestionException.Unreadable($"Broken XML in a slide: {error.Message}");
        }
        return string.Join("\n", lines.Where(each => each.Length > 0));
    }
}

/// <summary>JPG, PNG, HEIC: one photo, one visual page.</summary>
public sealed class ImageExtractor(IImageCodec images) : IPageExtractor
{
    public Extraction Extract(string path)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw IngestionException.Unreadable(error.Message);
        }
        return new Extraction([new ExtractedPage(1, "", "", images.Jpeg(data, Budgets.ImageLongSidePixels))]);
    }
}
