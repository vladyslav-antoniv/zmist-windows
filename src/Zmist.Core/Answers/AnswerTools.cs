using System.Text.Json;
using Zmist.Core.Claude;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>The detailed model's tools: at most one round (1.0 spec §4.3 step 6).</summary>
public static class AnswerTools
{
    public static readonly ToolDefinition OpenPages = new(
        "open_pages",
        "Open original pages by tag when the pages you have do not hold the answer but the map shows where it is. Example: \"f1:12,f1:13\".",
        """{"type":"object","properties":{"pages":{"type":"string","description":"Page tags, comma separated"}},"required":["pages"],"additionalProperties":false}""");

    public static readonly ToolDefinition Search = new(
        "search",
        "Search the user's files for words when no page you have covers the question.",
        """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"],"additionalProperties":false}""");

    public static readonly IReadOnlyList<ToolDefinition> All = [OpenPages, Search];

    public const string NoMoreTools = "That was the one tool round. Answer now from the pages you have.";

    /// <summary>Runs the tool calls of one assistant turn; a failed call is an error result, not a dropped one.</summary>
    public static async Task<IReadOnlyList<ContentBlock>> ResultsAsync(IEnumerable<ContentBlock> content, IMaterialAnswerSource materials, Space space,
        long conversationId, CancellationToken cancellationToken)
    {
        var results = new List<ContentBlock>();
        foreach (var use in content.OfType<ContentBlock.ToolUse>())
        {
            var arguments = Arguments(use.InputJson);
            try
            {
                IReadOnlyList<ContentBlock> pages;
                if (use.Name == OpenPages.Name)
                {
                    pages = await materials.OpenPagesAsync(PageTagParser.ParseList(arguments.GetValueOrDefault("pages", "")), space, conversationId, cancellationToken);
                }
                else if (use.Name == Search.Name)
                {
                    pages = await materials.SearchPagesAsync(arguments.GetValueOrDefault("query", ""), space, conversationId, cancellationToken);
                }
                else
                {
                    results.Add(new ContentBlock.ToolResult(use.Id, [new ContentBlock.Text($"Unknown tool {use.Name}.")], IsError: true));
                    continue;
                }
                IReadOnlyList<ContentBlock> body = pages.Count == 0 ? [new ContentBlock.Text("Nothing found.")] : pages;
                results.Add(new ContentBlock.ToolResult(use.Id, body, IsError: false));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The model is told the tool failed and answers from what it has; the answer goes on.
                results.Add(new ContentBlock.ToolResult(use.Id, [new ContentBlock.Text($"The tool failed: {error.Message}")], IsError: true));
            }
        }
        return results;
    }

    private static Dictionary<string, string> Arguments(string input)
    {
        try
        {
            using var document = JsonDocument.Parse(input.Length == 0 ? "{}" : input);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.String)
                    .ToDictionary(property => property.Name, property => property.Value.GetString() ?? "")
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
