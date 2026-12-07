using System.Text.RegularExpressions;
using Zmist.Core.Storage;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Golden;

/// <summary>The database after all migrations is the Mac's, object by object, except <c>chunk_vectors</c>.</summary>
public partial class SchemaGoldenTests
{
    [GeneratedRegex(@"^-- (?<type>\w+) (?<name>\S+)\n(?<sql>.*?);\n\n", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ObjectPattern();

    private static Dictionary<string, string> MacObjects()
    {
        var text = GoldenFiles.Text("schema.sql");
        return ObjectPattern().Matches(text)
            .Where(match => match.Groups["type"].Value != "migrations")
            .ToDictionary(match => match.Groups["type"].Value + " " + match.Groups["name"].Value, match => match.Groups["sql"].Value);
    }

    private static List<string> MacMigrations() =>
    [
        .. GoldenFiles.Text("schema.sql").Split('\n')
            .TakeWhile(line => line.Length > 0)
            .Skip(1)
            .Select(line => line["-- ".Length..]),
    ];

    private static bool IsVectorTable(string key) => key == "table chunk_vectors" || key.StartsWith("table chunk_vectors_", StringComparison.Ordinal);

    [Fact]
    public async Task EveryTableIndexAndTriggerIsTheMacsExceptTheVectorTable()
    {
        using var database = AppDatabase.InMemory();
        var windows = await database.ReadAsync(db => AppDatabase.Query(db, null,
            "SELECT type, name, sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type, name",
            row => (Key: row.GetString(0) + " " + row.GetString(1), Sql: row.IsDBNull(2) ? "(no sql)" : row.GetString(2))));
        var mac = MacObjects();

        var expected = mac.Where(entry => !IsVectorTable(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList();
        var actual = windows.Where(entry => !IsVectorTable(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new KeyValuePair<string, string>(entry.Key, entry.Sql)).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task TheVectorTableIsThePlainTableTheDecisionDescribes()
    {
        using var database = AppDatabase.InMemory();
        var sql = await database.ReadAsync(db => AppDatabase.Scalar<string>(db, null, "SELECT sql FROM sqlite_master WHERE name = 'chunk_vectors'"));
        Assert.Equal("CREATE TABLE chunk_vectors (\n    chunk_id INTEGER PRIMARY KEY,\n    embedding BLOB NOT NULL\n)", sql);
    }

    [Fact]
    public async Task MigrationsHaveTheMacsNamesInTheMacsOrder()
    {
        using var database = AppDatabase.InMemory();
        var names = await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT identifier FROM grdb_migrations ORDER BY rowid", row => row.GetString(0)));
        Assert.Equal(MacMigrations(), names);
    }
}
