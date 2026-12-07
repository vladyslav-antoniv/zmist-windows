using System.Globalization;
using System.Text;

namespace Zmist.Core.Json;

[Flags]
public enum SwiftJsonFormatting
{
    None = 0,
    SortedKeys = 1,
    PrettyPrinted = 2,
    WithoutEscapingSlashes = 4,
}

/// <summary>
/// Writes JSON byte for byte as Foundation's <c>JSONEncoder</c> on the Mac does, so the
/// requests, the shared Haiku prefix and the export match Zmist for Mac
/// (<c>tests/Golden/mac/encoder</c>): keys sorted by ordinal, <c>\u00xx</c> in lower case,
/// everything else above U+001F written as is, and <c>"key" : value</c> when pretty.
/// </summary>
public static class SwiftJsonWriter
{
    public static string Write(JsonValue value, SwiftJsonFormatting formatting)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value, formatting, depth: 0);
        return builder.ToString();
    }

    public static byte[] WriteUtf8(JsonValue value, SwiftJsonFormatting formatting) =>
        Encoding.UTF8.GetBytes(Write(value, formatting));

    private static void WriteValue(StringBuilder builder, JsonValue value, SwiftJsonFormatting formatting, int depth)
    {
        switch (value)
        {
            case JsonValue.String text:
                WriteString(builder, text.Value, formatting);
                break;
            case JsonValue.Number number:
                builder.Append(FormatNumber(number.Value));
                break;
            case JsonValue.Bool flag:
                builder.Append(flag.Value ? "true" : "false");
                break;
            case JsonValue.Null:
                builder.Append("null");
                break;
            case JsonValue.Array array:
                WriteArray(builder, array, formatting, depth);
                break;
            case JsonValue.Object obj:
                WriteObject(builder, obj, formatting, depth);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    private static void WriteArray(StringBuilder builder, JsonValue.Array array, SwiftJsonFormatting formatting, int depth)
    {
        var pretty = formatting.HasFlag(SwiftJsonFormatting.PrettyPrinted);
        builder.Append('[');
        if (pretty)
        {
            builder.Append('\n');
        }
        for (var index = 0; index < array.Items.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(pretty ? ",\n" : ",");
            }
            Indent(builder, pretty, depth + 1);
            WriteValue(builder, array.Items[index], formatting, depth + 1);
        }
        if (pretty)
        {
            builder.Append('\n');
            Indent(builder, pretty, depth);
        }
        builder.Append(']');
    }

    private static void WriteObject(StringBuilder builder, JsonValue.Object obj, SwiftJsonFormatting formatting, int depth)
    {
        var pretty = formatting.HasFlag(SwiftJsonFormatting.PrettyPrinted);
        IEnumerable<KeyValuePair<string, JsonValue>> members = obj.Members;
        if (formatting.HasFlag(SwiftJsonFormatting.SortedKeys))
        {
            members = members.OrderBy(member => member.Key, StringComparer.Ordinal);
        }
        builder.Append('{');
        if (pretty)
        {
            builder.Append('\n');
        }
        var first = true;
        foreach (var member in members)
        {
            if (!first)
            {
                builder.Append(pretty ? ",\n" : ",");
            }
            first = false;
            Indent(builder, pretty, depth + 1);
            WriteString(builder, member.Key, formatting);
            builder.Append(pretty ? " : " : ":");
            WriteValue(builder, member.Value, formatting, depth + 1);
        }
        if (pretty)
        {
            builder.Append('\n');
            Indent(builder, pretty, depth);
        }
        builder.Append('}');
    }

    private static void Indent(StringBuilder builder, bool pretty, int depth)
    {
        if (pretty)
        {
            builder.Append(' ', depth * 2);
        }
    }

    private static void WriteString(StringBuilder builder, string text, SwiftJsonFormatting formatting)
    {
        var escapeSlashes = !formatting.HasFlag(SwiftJsonFormatting.WithoutEscapingSlashes);
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '/' when escapeSlashes:
                    builder.Append("\\/");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case < ' ':
                    builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }
        builder.Append('"');
    }

    private static string FormatNumber(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "JSON has no NaN or infinity.");
        }
        if (Math.Floor(value) == value && Math.Abs(value) < 1e16)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }
        return value.ToString("R", CultureInfo.InvariantCulture);
    }
}
