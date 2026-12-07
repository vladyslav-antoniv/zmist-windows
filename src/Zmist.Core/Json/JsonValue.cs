namespace Zmist.Core.Json;

/// <summary>Any JSON value. Object keys keep their order, so writing is deterministic.</summary>
public abstract record JsonValue
{
    private JsonValue()
    {
    }

    public sealed record String(string Value) : JsonValue;

    public sealed record Number(double Value) : JsonValue;

    public sealed record Bool(bool Value) : JsonValue;

    public sealed record Null : JsonValue
    {
        public static Null Instance { get; } = new();
    }

    public sealed record Array(IReadOnlyList<JsonValue> Items) : JsonValue
    {
        public bool Equals(Array? other) => other is not null && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => Items.Count;
    }

    public sealed record Object(IReadOnlyList<KeyValuePair<string, JsonValue>> Members) : JsonValue
    {
        public bool Equals(Object? other) => other is not null && Members.SequenceEqual(other.Members);

        public override int GetHashCode() => Members.Count;

        public JsonValue? this[string key] => Members.FirstOrDefault(member => member.Key == key).Value;
    }

    public static JsonValue Of(string value) => new String(value);

    public static JsonValue Of(double value) => new Number(value);

    public static JsonValue Of(long value) => new Number(value);

    public static JsonValue Of(bool value) => new Bool(value);

    public static JsonValue OfNullable(string? value) => value is null ? Null.Instance : new String(value);

    public static JsonValue OfNullable(long? value) => value is null ? Null.Instance : new Number(value.Value);

    public static JsonValue ArrayOf(IEnumerable<JsonValue> items) => new Array([.. items]);

    public static JsonValue ObjectOf(params (string Key, JsonValue Value)[] members) =>
        new Object([.. members.Select(member => new KeyValuePair<string, JsonValue>(member.Key, member.Value))]);
}
