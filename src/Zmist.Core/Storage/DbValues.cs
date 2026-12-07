using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Zmist.Core.Storage;

/// <summary>How values are written to and read from columns: dates as the Mac's GRDB writes them.</summary>
public static class DbValues
{
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss.fff";

    private static readonly string[] ReadableDateFormats =
    [
        "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm:ss.fff", "yyyy-MM-dd'T'HH:mm:ss",
    ];

    /// <summary>UTC, to the millisecond: <c>2026-12-01 09:30:00.000</c>.</summary>
    public static string Date(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(DateFormat, CultureInfo.InvariantCulture);

    public static object NullableDate(DateTimeOffset? value) => value is null ? DBNull.Value : Date(value.Value);

    public static DateTimeOffset ParseDate(string text) =>
        DateTimeOffset.ParseExact(text, ReadableDateFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    /// <summary>A date truncated to what the database keeps.</summary>
    public static DateTimeOffset Truncated(DateTimeOffset value) => ParseDate(Date(value));

    public static string Text(this SqliteDataReader reader, string column) => reader.GetString(reader.GetOrdinal(column));

    public static string? TextOrNull(this SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    public static long Int64(this SqliteDataReader reader, string column) => reader.GetInt64(reader.GetOrdinal(column));

    public static long? Int64OrNull(this SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    }

    public static int Int32(this SqliteDataReader reader, string column) => checked((int)reader.Int64(column));

    public static int? Int32OrNull(this SqliteDataReader reader, string column)
    {
        var value = reader.Int64OrNull(column);
        return value is null ? null : checked((int)value.Value);
    }

    public static bool Bool(this SqliteDataReader reader, string column) => reader.Int64(column) != 0;

    public static DateTimeOffset DateValue(this SqliteDataReader reader, string column) => ParseDate(reader.Text(column));

    public static DateTimeOffset? DateOrNull(this SqliteDataReader reader, string column)
    {
        var text = reader.TextOrNull(column);
        return text is null ? null : ParseDate(text);
    }
}
