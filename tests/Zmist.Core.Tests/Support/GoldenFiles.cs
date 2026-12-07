using System.Text.Json.Nodes;

namespace Zmist.Core.Tests.Support;

/// <summary>The files Zmist for Mac produced (tests/Golden/mac, copied next to the test binary).</summary>
public static class GoldenFiles
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Golden", "mac", name.Replace('/', Path.DirectorySeparatorChar));

    public static byte[] Bytes(string name) => File.ReadAllBytes(PathOf(name));

    public static string Text(string name) => File.ReadAllText(PathOf(name));

    public static JsonNode Json(string name) => JsonNode.Parse(Text(name)) ?? throw new InvalidOperationException($"{name} is empty.");
}
