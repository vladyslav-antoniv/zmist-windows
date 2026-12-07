using System.Globalization;
using System.Text;

namespace Zmist.Core.Tests.Fixtures;

/// <summary>Workbooks written by hand as Excel lays them out: a workbook, its relationships, shared strings and one XML part per sheet.</summary>
public static class XlsxFixture
{
    public abstract record Cell
    {
        public sealed record Shared(string Text) : Cell;

        public sealed record Inline(string Text) : Cell;

        public sealed record Number(string Value) : Cell;

        public sealed record Flag(bool Value) : Cell;

        public sealed record Formula(string Expression, string Result) : Cell;

        public sealed record Error(string Code) : Cell;
    }

    /// <param name="Rows">Each row lists (column letters, cell); missing columns are empty cells.</param>
    public sealed record Sheet(string Name, IReadOnlyList<IReadOnlyList<(string Column, Cell Cell)>> Rows);

    /// <summary><paramref name="prefix"/> writes every element as <c>x:row</c>, as some generators do.</summary>
    public static string Xlsx(IReadOnlyList<Sheet> sheets, string folder, string prefix = "", string name = "budget.xlsx")
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var p = prefix.Length == 0 ? "" : prefix + ":";
        var ns = prefix.Length == 0 ? $"xmlns=\"{main}\"" : $"xmlns:{prefix}=\"{main}\"";
        var shared = new List<string>();
        int SharedIndex(string text)
        {
            var index = shared.IndexOf(text);
            if (index >= 0)
            {
                return index;
            }
            shared.Add(text);
            return shared.Count - 1;
        }
        var entries = new Dictionary<string, byte[]> { ["[Content_Types].xml"] = Encoding.UTF8.GetBytes("<Types/>") };
        var sheetElements = new StringBuilder();
        var relationships = new StringBuilder();
        for (var index = 0; index < sheets.Count; index++)
        {
            var number = index + 1;
            var rows = new StringBuilder();
            for (var rowIndex = 0; rowIndex < sheets[index].Rows.Count; rowIndex++)
            {
                var cells = new StringBuilder();
                foreach (var (column, cell) in sheets[index].Rows[rowIndex])
                {
                    var reference = column + (rowIndex + 1).ToString(CultureInfo.InvariantCulture);
                    cells.Append(cell switch
                    {
                        Cell.Shared text => $"<{p}c r=\"{reference}\" t=\"s\"><{p}v>{SharedIndex(text.Text)}</{p}v></{p}c>",
                        Cell.Inline text => $"<{p}c r=\"{reference}\" t=\"inlineStr\"><{p}is><{p}t>{FixtureFactory.Escape(text.Text)}</{p}t></{p}is></{p}c>",
                        Cell.Number value => $"<{p}c r=\"{reference}\"><{p}v>{value.Value}</{p}v></{p}c>",
                        Cell.Flag flag => $"<{p}c r=\"{reference}\" t=\"b\"><{p}v>{(flag.Value ? 1 : 0)}</{p}v></{p}c>",
                        Cell.Formula formula => $"<{p}c r=\"{reference}\"><{p}f>{formula.Expression}</{p}f><{p}v>{formula.Result}</{p}v></{p}c>",
                        Cell.Error error => $"<{p}c r=\"{reference}\" t=\"e\"><{p}v>{error.Code}</{p}v></{p}c>",
                        _ => "",
                    });
                }
                rows.Append($"<{p}row r=\"{rowIndex + 1}\">{cells}</{p}row>");
            }
            entries[$"xl/worksheets/sheet{number}.xml"] = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><{p}worksheet {ns}><{p}sheetData>{rows}</{p}sheetData></{p}worksheet>");
            sheetElements.Append($"<{p}sheet name=\"{FixtureFactory.Escape(sheets[index].Name)}\" sheetId=\"{number}\" r:id=\"rId{number}\"/>");
            relationships.Append($"<Relationship Id=\"rId{number}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{number}.xml\"/>");
        }
        const string rNamespace = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        entries["xl/workbook.xml"] = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><{p}workbook {ns} {rNamespace}><{p}sheets>{sheetElements}</{p}sheets></{p}workbook>");
        entries["xl/_rels/workbook.xml.rels"] = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{relationships}</Relationships>");
        var items = string.Concat(shared.Select(text => $"<{p}si><{p}t>{FixtureFactory.Escape(text)}</{p}t></{p}si>"));
        entries["xl/sharedStrings.xml"] = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><{p}sst {ns} count=\"{shared.Count}\">{items}</{p}sst>");
        return FixtureFactory.Zip(entries, folder, name);
    }

    /// <summary>A sheet with a header and <paramref name="count"/> numbered rows of readings.</summary>
    public static Sheet Readings(string name, int count) => new(name,
    [
        [("A", new Cell.Shared("№")), ("B", new Cell.Shared("Напруга, В"))],
        .. Enumerable.Range(1, count).Select(index => (IReadOnlyList<(string, Cell)>)[("A", new Cell.Number(index.ToString(CultureInfo.InvariantCulture))), ("B", new Cell.Number(string.Create(CultureInfo.InvariantCulture, $"3.{index % 10}")))]),
    ]);
}
