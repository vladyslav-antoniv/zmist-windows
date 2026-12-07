using System.Text.Json;

namespace Zmist.Core.Json;

/// <summary>Reads JSON text into a <see cref="JsonValue"/>; numbers become doubles, as on the Mac.</summary>
public static class JsonValueParser
{
    public static JsonValue Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        return From(document.RootElement);
    }

    public static JsonValue From(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => new JsonValue.String(element.GetString() ?? ""),
        JsonValueKind.Number => new JsonValue.Number(element.GetDouble()),
        JsonValueKind.True => new JsonValue.Bool(true),
        JsonValueKind.False => new JsonValue.Bool(false),
        JsonValueKind.Null => JsonValue.Null.Instance,
        JsonValueKind.Array => new JsonValue.Array([.. element.EnumerateArray().Select(From)]),
        JsonValueKind.Object => new JsonValue.Object([.. element.EnumerateObject().Select(property =>
            new KeyValuePair<string, JsonValue>(property.Name, From(property.Value)))]),
        _ => throw new JsonException($"Unexpected JSON value {element.ValueKind}."),
    };
}
