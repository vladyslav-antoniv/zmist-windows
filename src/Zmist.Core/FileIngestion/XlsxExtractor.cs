using System.Globalization;
using System.Text;
using System.Xml;

namespace Zmist.Core.FileIngestion;

/// <summary>
/// XLSX: every sheet as a table (1.0 spec §3.8). Reads shared strings, inline strings, numbers,
/// booleans and the last value of formulas. Styles are not read, so dates stay Excel serial numbers.
/// </summary>
public sealed class XlsxExtractor : IPageExtractor
{
    public Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Extract(path));

    public static Extraction Extract(string path)
    {
        using var archive = new OfficeArchive(path);
        var sharedStrings = archive.Data("xl/sharedStrings.xml") is { } strings ? SharedStrings(strings) : [];
        var tables = Sheets(archive).Select(sheet =>
        {
            var xml = archive.Data(sheet.Path) ?? throw IngestionException.Unreadable($"No {sheet.Path}.");
            return new TablePages.Table(sheet.Name, Rows(xml, sharedStrings));
        }).ToList();
        return TablePages.ExtractionOf(tables);
    }

    /// <summary>Sheets in workbook order, with the part each one lives in.</summary>
    private static List<(string Name, string Path)> Sheets(OfficeArchive archive)
    {
        var workbook = archive.Data("xl/workbook.xml") ?? throw IngestionException.Unreadable("No xl/workbook.xml.");
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (archive.Data("xl/_rels/workbook.xml.rels") is { } rels)
        {
            foreach (var attributes in OfficeXml.Attributes(rels, "Relationship"))
            {
                if (attributes.TryGetValue("Id", out var id) && attributes.TryGetValue("Target", out var target))
                {
                    targets.TryAdd(id, OfficeArchive.Resolve(target, "xl"));
                }
            }
        }
        var sheets = new List<(string, string)>();
        foreach (var attributes in OfficeXml.Attributes(workbook, "sheet"))
        {
            var relationship = attributes.FirstOrDefault(pair => pair.Key.Contains(':', StringComparison.Ordinal) && LocalName(pair.Key) == "id").Value;
            if (attributes.TryGetValue("name", out var name) && relationship is not null && targets.TryGetValue(relationship, out var sheetPath))
            {
                sheets.Add((name, sheetPath));
            }
        }
        return sheets;
    }

    private static string LocalName(string name) => name.Contains(':', StringComparison.Ordinal) ? name[(name.LastIndexOf(':') + 1)..] : name;

    /// <summary><c>xl/sharedStrings.xml</c>: one string per <c>si</c>, its <c>t</c> runs joined. Phonetic guides (<c>rPh</c>) are not part of the text.</summary>
    public static List<string> SharedStrings(byte[] data)
    {
        var strings = new List<string>();
        var current = new StringBuilder();
        var inText = false;
        var phoneticDepth = 0;
        try
        {
            using var reader = OfficeXml.Reader(data);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        switch (reader.LocalName)
                        {
                            case "si":
                                current.Clear();
                                if (reader.IsEmptyElement)
                                {
                                    strings.Add("");
                                }
                                break;
                            case "rPh":
                                phoneticDepth += reader.IsEmptyElement ? 0 : 1;
                                break;
                            case "t":
                                inText = phoneticDepth == 0 && !reader.IsEmptyElement;
                                break;
                        }
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (inText)
                        {
                            current.Append(reader.Value);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        switch (reader.LocalName)
                        {
                            case "si":
                                strings.Add(current.ToString());
                                break;
                            case "rPh":
                                phoneticDepth -= 1;
                                break;
                            case "t":
                                inText = false;
                                break;
                        }
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            throw IngestionException.Unreadable($"Broken XML in the shared strings: {error.Message}");
        }
        return strings;
    }

    /// <summary>One worksheet: its non-empty rows, each cell in the column its reference (<c>C7</c>) names.</summary>
    public static List<IReadOnlyList<string>> Rows(byte[] data, IReadOnlyList<string> sharedStrings)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new Dictionary<int, string>();
        var column = 0;
        var type = "n";
        var value = new StringBuilder();
        var inValue = false;
        try
        {
            using var reader = OfficeXml.Reader(data);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        switch (reader.LocalName)
                        {
                            case "row":
                                row = [];
                                column = 0;
                                break;
                            case "c":
                                column = reader.GetAttribute("r") is { } reference && ColumnIndex(reference) is { } index ? index : column;
                                type = reader.GetAttribute("t") ?? "n";
                                value.Clear();
                                if (reader.IsEmptyElement)
                                {
                                    column += 1;
                                }
                                break;
                            case "v" or "t":
                                inValue = !reader.IsEmptyElement;
                                break;
                        }
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (inValue)
                        {
                            value.Append(reader.Value);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        switch (reader.LocalName)
                        {
                            case "v" or "t":
                                inValue = false;
                                break;
                            case "c":
                                var text = CellText(type, value.ToString(), sharedStrings);
                                if (text.Length > 0)
                                {
                                    row[column] = text;
                                }
                                column += 1;
                                break;
                            case "row":
                                if (row.Count > 0)
                                {
                                    var last = row.Keys.Max();
                                    rows.Add([.. Enumerable.Range(0, last + 1).Select(index => row.GetValueOrDefault(index, ""))]);
                                }
                                break;
                        }
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            throw IngestionException.Unreadable($"Broken XML in a sheet: {error.Message}");
        }
        return rows;
    }

    /// <summary><c>AB12</c> → 27 (zero-based column of the letters).</summary>
    public static int? ColumnIndex(string reference)
    {
        var letters = new string([.. reference.TakeWhile(char.IsLetter)]).ToUpperInvariant();
        if (letters.Length == 0)
        {
            return null;
        }
        return letters.Aggregate(0, (sum, letter) => sum * 26 + letter - 64) - 1;
    }

    private static string CellText(string type, string value, IReadOnlyList<string> sharedStrings)
    {
        switch (type)
        {
            case "s":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0 || index >= sharedStrings.Count)
                {
                    throw IngestionException.Unreadable($"A cell points at shared string {value}, which the file does not have.");
                }
                return sharedStrings[index];
            case "b":
                return value == "1" ? "TRUE" : "FALSE";
            default:
                return value.Trim();
        }
    }
}
