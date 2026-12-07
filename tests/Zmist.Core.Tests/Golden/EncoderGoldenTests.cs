using Zmist.Core.Json;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Golden;

/// <summary>The JSON writer produces the bytes Foundation's encoder produced on the Mac.</summary>
public class EncoderGoldenTests
{
    private static JsonValue EdgeCases()
    {
        var controls = new string([.. Enumerable.Range(0, 0x20).Select(code => (char)code)]) + "\u007F\u0085\u2028\u2029\uFEFF/\\\"é";
        return JsonValue.ObjectOf(
            ("controls", JsonValue.Of(controls)),
            ("emptyArray", JsonValue.ArrayOf([])),
            ("emptyObject", JsonValue.ObjectOf()),
            ("numbers", JsonValue.ArrayOf(new double[] { 0, 1, -3, 0.8, 0.1, 1e15, 1234567.25, 0.0001, 4_500_000_000 }.Select(JsonValue.Of))),
            ("nested", JsonValue.ArrayOf([JsonValue.ObjectOf(("b", JsonValue.Of(true)), ("a", JsonValue.Null.Instance))])),
            ("B", JsonValue.Of("upper")), ("a_b", JsonValue.Of("underscore")), ("aB", JsonValue.Of("camel")), ("a", JsonValue.Of("plain")));
    }

    [Theory]
    [InlineData("compact-sorted", SwiftJsonFormatting.SortedKeys | SwiftJsonFormatting.WithoutEscapingSlashes)]
    [InlineData("pretty-sorted", SwiftJsonFormatting.SortedKeys | SwiftJsonFormatting.PrettyPrinted | SwiftJsonFormatting.WithoutEscapingSlashes)]
    [InlineData("compact-default", SwiftJsonFormatting.SortedKeys)]
    public void EscapingNumbersAndLayoutMatchTheMacByteForByte(string name, SwiftJsonFormatting formatting)
    {
        Assert.Equal(GoldenFiles.Bytes($"encoder/{name}.json"), SwiftJsonWriter.WriteUtf8(EdgeCases(), formatting));
    }
}
