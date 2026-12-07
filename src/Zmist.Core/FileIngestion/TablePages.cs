using System.Globalization;
using System.Text;
using Zmist.Core.Costs;

namespace Zmist.Core.FileIngestion;

/// <summary>
/// CSV and XLSX as pages (1.0 spec §3.8): each table starts its own pages, a page holds 200
/// rows under the table's header, and only the first 2,000 rows of the file are read.
/// </summary>
public static class TablePages
{
    /// <summary>A CSV file, or one sheet of a workbook. The first row is the header.</summary>
    public sealed record Table(string? Name, IReadOnlyList<IReadOnlyList<string>> Rows);

    public static Extraction ExtractionOf(IReadOnlyList<Table> tables)
    {
        var pages = new List<ExtractedPage>();
        var rowsLeft = Budgets.TableMaxRows;
        foreach (var table in tables)
        {
            if (rowsLeft <= 0)
            {
                break;
            }
            var rows = table.Rows.Take(rowsLeft).ToList();
            if (rows.Count == 0)
            {
                continue;
            }
            rowsLeft -= rows.Count;
            var header = rows[0];
            var body = rows.Skip(1).ToList();
            for (var start = 0; start < Math.Max(body.Count, 1); start += Budgets.TableRowsPerPage)
            {
                var slice = body.Skip(start).Take(Budgets.TableRowsPerPage).ToList();
                var lines = new List<IReadOnlyList<string>> { header };
                lines.AddRange(slice);
                pages.Add(new ExtractedPage(pages.Count + 1, SectionName(table.Name, start + 1, slice.Count),
                    string.Join("\n", lines.Select(line => string.Join(" | ", line)))));
            }
        }
        return new Extraction(pages, tables.Sum(table => table.Rows.Count));
    }

    private static string SectionName(string? name, int first, int count)
    {
        var rows = count > 0 ? string.Create(CultureInfo.InvariantCulture, $"rows {first}–{first + count - 1}") : "";
        return string.Join(" · ", new[] { name, rows }.Where(part => !string.IsNullOrEmpty(part)));
    }
}

/// <summary>CSV: one table, paged by <see cref="TablePages"/>.</summary>
public sealed class CsvExtractor : IPageExtractor
{
    public Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(ExtractionFrom(TextFile.Read(path)));

    public static Extraction ExtractionFrom(string text) => TablePages.ExtractionOf([new TablePages.Table(null, Parse(text))]);

    /// <summary>RFC 4180: quoted fields may hold commas, quotes ("") and line breaks. A semicolon also separates.</summary>
    public static List<IReadOnlyList<string>> Parse(string text)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quoted)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(character);
                }
                continue;
            }
            switch (character)
            {
                case '"':
                    quoted = true;
                    break;
                case ',' or ';':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\n' or '\r':
                    if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index++;
                    }
                    row.Add(field.ToString());
                    field.Clear();
                    if (!(row.Count == 1 && row[0].Length == 0))
                    {
                        rows.Add(row);
                    }
                    row = [];
                    break;
                default:
                    field.Append(character);
                    break;
            }
        }
        row.Add(field.ToString());
        if (!(row.Count == 1 && row[0].Length == 0))
        {
            rows.Add(row);
        }
        return rows;
    }
}
