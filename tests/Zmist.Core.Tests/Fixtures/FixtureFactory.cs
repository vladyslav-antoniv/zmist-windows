using System.Globalization;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Zmist.Core.Tests.Fixtures;

/// <summary>Builds every upload scenario in code. No file here holds anything personal.</summary>
public static class FixtureFactory
{
    public enum Drawing
    {
        None,
        Diagram,
        Photo,
        RuledTable,
        /// <summary>Thin-line pages of 1.0 spec §3.4: content that must be visual.</summary>
        OutlinedBoxesWithArrows,
        RuledTableWithText,
        LineChart,
        /// <summary>Decoration that must not make a page visual.</summary>
        HorizontalRule,
        SectionDividers,
        PageBorder,
        HeaderFooterLines,
        CornerLogo,
    }

    public sealed record PdfPageSpec(string Text, Drawing Drawing = Drawing.None);

    public static string Folder()
    {
        var path = Path.Combine(Path.GetTempPath(), "zmist-fixtures-" + Guid.NewGuid());
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Generated prose: paragraphs about a weather station.</summary>
    public static string Prose(int seed, int paragraphs = 3) => string.Join("\n\n", Enumerable.Range(0, paragraphs).Select(index =>
        string.Create(CultureInfo.InvariantCulture, $"Розділ {seed}.{index}. Метеостанція на STM32 вимірює температуру датчиком BME280 і передає дані через ESP32. ")
        + string.Create(CultureInfo.InvariantCulture, $"Живлення від акумулятора: між вимірюваннями мікроконтролер спить, тому заряду вистачає на кілька місяців. Сторінка {seed}.")));

    /// <summary>The same prose in English: the PDF fixtures use a standard font, which has no Cyrillic.</summary>
    public static string EnglishProse(int seed, int paragraphs = 3) => string.Join("\n\n", Enumerable.Range(0, paragraphs).Select(index =>
        string.Create(CultureInfo.InvariantCulture, $"Section {seed}.{index}. The weather station on STM32 measures temperature with a BME280 sensor and sends data through ESP32. ")
        + string.Create(CultureInfo.InvariantCulture, $"Battery power: the microcontroller sleeps between measurements, so one charge lasts several months. Page {seed}.")));

    public static string Pdf(IReadOnlyList<PdfPageSpec> pages, string folder, string name = "note.pdf")
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var spec in pages)
        {
            var page = builder.AddPage(595, 842);
            DrawThick(spec.Drawing, page);
            DrawThin(spec.Drawing, page, font);
            if (spec.Text.Length > 0)
            {
                DrawText(page, font, spec.Text, TextBox(spec.Drawing), 11);
            }
        }
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    /// <summary>Where the page's prose goes so that it does not overlap the drawing (x, y, width, height).</summary>
    private static (double X, double Y, double Width, double Height) TextBox(Drawing drawing) => drawing switch
    {
        Drawing.None or Drawing.PageBorder or Drawing.CornerLogo => (50, 50, 495, 720),
        Drawing.HeaderFooterLines => (50, 60, 495, 720),
        Drawing.HorizontalRule or Drawing.SectionDividers => (50, 440, 495, 340),
        _ => (50, 600, 495, 200),
    };

    /// <summary>Words wrapped into the box, top to bottom.</summary>
    private static void DrawText(PdfPageBuilder page, PdfDocumentBuilder.AddedFont font, string text, (double X, double Y, double Width, double Height) box, double size)
    {
        var lineHeight = size * 1.3;
        var y = box.Y + box.Height - size;
        foreach (var paragraph in text.Split("\n\n"))
        {
            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (candidate.Length * size * 0.5 > box.Width && line.Length > 0)
                {
                    if (y < box.Y)
                    {
                        return;
                    }
                    page.AddText(line.ToString(), size, new PdfPoint(box.X, y), font);
                    y -= lineHeight;
                    line.Clear().Append(word);
                }
                else
                {
                    line.Clear().Append(candidate);
                }
            }
            if (line.Length > 0 && y >= box.Y)
            {
                page.AddText(line.ToString(), size, new PdfPoint(box.X, y), font);
                y -= lineHeight;
            }
            y -= lineHeight * 0.5;
        }
    }

    private static void Line(PdfPageBuilder page, double x1, double y1, double x2, double y2, double width = 0.75) =>
        page.DrawLine(new PdfPoint(x1, y1), new PdfPoint(x2, y2), width);

    private static void DrawThick(Drawing drawing, PdfPageBuilder page)
    {
        switch (drawing)
        {
            case Drawing.Diagram:
                page.SetTextAndFillColor(40, 40, 40);
                foreach (var x in new[] { 70.0, 250, 430 })
                {
                    page.DrawRectangle(new PdfPoint(x, 330), 100, 80, 2, fill: true);
                }
                page.SetTextAndFillColor(0, 0, 0);
                Line(page, 170, 370, 250, 370, 3);
                Line(page, 350, 370, 430, 370, 3);
                break;
            case Drawing.Photo:
                page.SetTextAndFillColor(60, 90, 120);
                page.DrawRectangle(new PdfPoint(60, 100), 475, 640, 1, fill: true);
                page.SetTextAndFillColor(0, 0, 0);
                break;
            case Drawing.RuledTable:
                for (var row = 0; row <= 8; row++)
                {
                    Line(page, 60, 200 + row * 40, 535, 200 + row * 40, 1.5);
                }
                for (var column = 0; column <= 5; column++)
                {
                    Line(page, 60 + column * 95, 200, 60 + column * 95, 520, 1.5);
                }
                break;
        }
    }

    private static void DrawThin(Drawing drawing, PdfPageBuilder page, PdfDocumentBuilder.AddedFont font)
    {
        switch (drawing)
        {
            case Drawing.OutlinedBoxesWithArrows:
                // Three outlined boxes; the arrows stop short of them, as drawing tools leave a gap.
                string[] labels = ["BME280", "STM32", "ESP32"];
                var xs = new[] { 60.0, 230, 400 };
                for (var index = 0; index < 3; index++)
                {
                    var x = xs[index];
                    page.DrawRectangle(new PdfPoint(x, 300), 120, 60, 0.75);
                    page.AddText(labels[index], 11, new PdfPoint(x + 30, 325), font);
                    if (index < 2)
                    {
                        Line(page, x + 124, 330, x + 166, 330);
                        Line(page, x + 166, 330, x + 160, 334);
                        Line(page, x + 166, 330, x + 160, 326);
                    }
                }
                break;
            case Drawing.RuledTableWithText:
                var columns = Enumerable.Range(0, 6).Select(index => 50.0 + index * 99).ToList();
                var rows = Enumerable.Range(0, 9).Select(index => 230.0 + index * 40).ToList();
                foreach (var y in rows)
                {
                    Line(page, 50, y, 545, y);
                }
                foreach (var x in columns)
                {
                    Line(page, x, 230, x, 550);
                }
                for (var row = 0; row < rows.Count - 1; row++)
                {
                    for (var column = 0; column < columns.Count - 1; column++)
                    {
                        page.AddText(string.Create(CultureInfo.InvariantCulture, $"Row {row + 1}, {column * 7 + row} mA"), 9, new PdfPoint(columns[column] + 4, rows[row] + 14), font);
                    }
                }
                break;
            case Drawing.LineChart:
                Line(page, 80, 250, 80, 550);
                Line(page, 80, 250, 520, 250);
                for (var step = 1; step <= 10; step++)
                {
                    Line(page, 80 + step * 44, 250, 80 + step * 44, 245);
                    Line(page, 80, 250 + step * 30, 75, 250 + step * 30);
                }
                var values = new[] { 300.0, 340, 330, 400, 380, 450, 430, 480, 470, 520 };
                for (var step = 0; step < values.Length - 1; step++)
                {
                    Line(page, 90 + step * 44, values[step], 134 + step * 44, values[step + 1]);
                }
                page.AddText("Battery voltage, V", 9, new PdfPoint(200, 222), font);
                break;
            case Drawing.HorizontalRule:
                Line(page, 50, 425, 545, 425);
                DrawText(page, font, EnglishProse(9, 3), (50, 50, 495, 360), 11);
                break;
            case Drawing.SectionDividers:
                Line(page, 50, 425, 545, 425);
                Line(page, 50, 230, 545, 230);
                DrawText(page, font, EnglishProse(9, 2), (50, 245, 495, 165), 11);
                DrawText(page, font, EnglishProse(10, 2), (50, 90, 495, 125), 11);
                break;
            case Drawing.PageBorder:
                page.DrawRectangle(new PdfPoint(20, 20), 555, 802, 0.75);
                break;
            case Drawing.HeaderFooterLines:
                Line(page, 50, 795, 545, 795);
                Line(page, 50, 45, 545, 45);
                page.AddText("Course project - Weather station", 9, new PdfPoint(50, 808), font);
                page.AddText("Page 7", 9, new PdfPoint(480, 24), font);
                break;
            case Drawing.CornerLogo:
                // A logo at the top and a page-number badge at the bottom, as university templates have.
                page.SetTextAndFillColor(50, 50, 50);
                page.DrawRectangle(new PdfPoint(515, 790), 30, 30, 1, fill: true);
                page.DrawRectangle(new PdfPoint(30, 15), 18, 18, 1, fill: true);
                page.SetTextAndFillColor(0, 0, 0);
                break;
        }
    }

    /// <summary>A stand-in image the <see cref="FakeImageCodec"/> reads: it carries only its size.</summary>
    /// <summary>A JPEG of the given size that carries only its frame header: enough for every size check.</summary>
    public static byte[] Image(int width = 800, int height = 600) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width,
        0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01, 0xFF, 0xD9,
    ];

    public static string Zip(IReadOnlyDictionary<string, byte[]> entries, string folder, string name)
    {
        var path = Path.Combine(folder, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryPath, data) in entries.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            using var stream = archive.CreateEntry(entryPath).Open();
            stream.Write(data);
        }
        return path;
    }

    public static string Docx(IReadOnlyList<(string Title, string[] Paragraphs)> sections, string folder, string[][]? table = null)
    {
        static string Run(string text) => $"<w:r><w:t xml:space=\"preserve\">{Escape(text)}</w:t></w:r>";
        var body = new StringBuilder();
        foreach (var (title, paragraphs) in sections)
        {
            body.Append("<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr>").Append(Run(title)).Append("</w:p>");
            foreach (var paragraph in paragraphs)
            {
                body.Append("<w:p>").Append(Run(paragraph)).Append("</w:p>");
            }
        }
        if (table is { Length: > 0 })
        {
            body.Append("<w:tbl>");
            foreach (var row in table)
            {
                body.Append("<w:tr>").Append(string.Concat(row.Select(cell => $"<w:tc><w:p>{Run(cell)}</w:p></w:tc>"))).Append("</w:tr>");
            }
            body.Append("</w:tbl>");
        }
        var document = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>";
        return Zip(new Dictionary<string, byte[]> { ["word/document.xml"] = Encoding.UTF8.GetBytes(document), ["[Content_Types].xml"] = Encoding.UTF8.GetBytes("<Types/>") }, folder, "requirements.docx");
    }

    public static string Pptx(IReadOnlyList<(string Text, string Notes, bool Picture)> slides, string folder, string name = "slides.pptx")
    {
        var entries = new Dictionary<string, byte[]> { ["[Content_Types].xml"] = Encoding.UTF8.GetBytes("<Types/>") };
        for (var index = 0; index < slides.Count; index++)
        {
            var number = index + 1;
            var slide = slides[index];
            var paragraphs = string.Concat(slide.Text.Split('\n').Select(line => $"<a:p><a:r><a:t>{Escape(line)}</a:t></a:r></a:p>"));
            entries[$"ppt/slides/slide{number}.xml"] = Encoding.UTF8.GetBytes($"<p:sld xmlns:p=\"p\" xmlns:a=\"a\"><p:txBody>{paragraphs}</p:txBody></p:sld>");
            var rels = new StringBuilder();
            if (slide.Notes.Length > 0)
            {
                entries[$"ppt/notesSlides/notesSlide{number}.xml"] = Encoding.UTF8.GetBytes($"<p:notes xmlns:p=\"p\" xmlns:a=\"a\"><a:p><a:r><a:t>{Escape(slide.Notes)}</a:t></a:r></a:p></p:notes>");
                rels.Append($"<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide\" Target=\"../notesSlides/notesSlide{number}.xml\"/>");
            }
            if (slide.Picture)
            {
                entries[$"ppt/media/image{number}.jpeg"] = Image();
                rels.Append($"<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"../media/image{number}.jpeg\"/>");
            }
            entries[$"ppt/slides/_rels/slide{number}.xml.rels"] = Encoding.UTF8.GetBytes($"<Relationships>{rels}</Relationships>");
        }
        return Zip(entries, folder, name);
    }

    public static string Write(string text, string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
}
