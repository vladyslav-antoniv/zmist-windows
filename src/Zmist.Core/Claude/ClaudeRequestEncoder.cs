using System.Text;
using Zmist.Core.Json;

namespace Zmist.Core.Claude;

/// <summary>
/// Writes a <see cref="ClaudeRequest"/> as Messages API JSON, byte for byte as the Mac does:
/// keys sorted, slashes not escaped. The quick-answer and page-selection requests share a
/// byte-identical prefix only because these bytes are stable.
/// </summary>
public static class ClaudeRequestEncoder
{
    private const SwiftJsonFormatting Formatting = SwiftJsonFormatting.SortedKeys | SwiftJsonFormatting.WithoutEscapingSlashes;

    public static byte[] Body(ClaudeRequest request, bool stream) =>
        Encoding.UTF8.GetBytes(SwiftJsonWriter.Write(BodyValue(request, stream, counting: false), Formatting));

    /// <summary>The <c>count_tokens</c> body: the same request without sending options.</summary>
    public static byte[] CountBody(ClaudeRequest request) =>
        Encoding.UTF8.GetBytes(SwiftJsonWriter.Write(BodyValue(request, stream: null, counting: true), Formatting));

    private static JsonValue BodyValue(ClaudeRequest request, bool? stream, bool counting)
    {
        var members = new List<(string, JsonValue)> { ("model", JsonValue.Of(request.Model.ApiId())) };
        if (!counting)
        {
            members.Add(("max_tokens", JsonValue.Of(request.MaxTokens)));
        }
        if (stream is { } streaming)
        {
            members.Add(("stream", JsonValue.Of(streaming)));
        }
        if (request.System.Count > 0)
        {
            members.Add(("system", JsonValue.ArrayOf(request.System.Select(Block))));
        }
        members.Add(("messages", JsonValue.ArrayOf(request.Messages.Select(Message))));
        if (request.Tools.Count > 0)
        {
            members.Add(("tools", JsonValue.ArrayOf(request.Tools.Select(Tool))));
        }
        switch (ThinkingPolicy.SettingFor(request))
        {
            case ThinkingPolicy.Setting.Disabled:
                members.Add(("thinking", JsonValue.ObjectOf(("type", JsonValue.Of("disabled")))));
                break;
            case ThinkingPolicy.Setting.BetweenTools:
                members.Add(("thinking", JsonValue.ObjectOf(("type", JsonValue.Of("between_tools")))));
                break;
        }
        if (ThinkingPolicy.EffortFor(request) is { } effort)
        {
            members.Add(("output_config", JsonValue.ObjectOf(("effort", JsonValue.Of(effort)))));
        }
        return JsonValue.ObjectOf([.. members]);
    }

    private static JsonValue Message(ClaudeMessage message) => JsonValue.ObjectOf(
        ("role", JsonValue.Of(message.Role == MessageRole.User ? "user" : "assistant")),
        ("content", JsonValue.ArrayOf(message.Content.Select(Block))));

    private static JsonValue Tool(ToolDefinition tool) => JsonValue.ObjectOf(
        ("name", JsonValue.Of(tool.Name)),
        ("description", JsonValue.Of(tool.Description)),
        ("input_schema", JsonValueParser.Parse(tool.InputSchemaJson)));

    private static JsonValue Block(ContentBlock block)
    {
        switch (block)
        {
            case ContentBlock.Text text:
                var members = new List<(string, JsonValue)> { ("type", JsonValue.Of("text")), ("text", JsonValue.Of(text.Value)) };
                if (text.Cache is not null)
                {
                    members.Add(("cache_control", JsonValue.ObjectOf(("type", JsonValue.Of("ephemeral")), ("ttl", JsonValue.Of("1h")))));
                }
                return JsonValue.ObjectOf([.. members]);
            case ContentBlock.Image image:
                return JsonValue.ObjectOf(
                    ("type", JsonValue.Of("image")),
                    ("source", JsonValue.ObjectOf(
                        ("type", JsonValue.Of("base64")), ("media_type", JsonValue.Of("image/jpeg")),
                        ("data", JsonValue.Of(Convert.ToBase64String(image.Jpeg))))));
            case ContentBlock.SearchResult result:
                return JsonValue.ObjectOf(
                    ("type", JsonValue.Of("search_result")),
                    ("source", JsonValue.Of(result.Source)),
                    ("title", JsonValue.Of(result.Title)),
                    ("content", JsonValue.ArrayOf([Block(new ContentBlock.Text(result.Body))])),
                    ("citations", JsonValue.ObjectOf(("enabled", JsonValue.Of(true)))));
            case ContentBlock.ToolUse use:
                return JsonValue.ObjectOf(
                    ("type", JsonValue.Of("tool_use")), ("id", JsonValue.Of(use.Id)), ("name", JsonValue.Of(use.Name)),
                    ("input", JsonValueParser.Parse(use.InputJson.Length == 0 ? "{}" : use.InputJson)));
            case ContentBlock.ToolResult result:
                var resultMembers = new List<(string, JsonValue)>
                {
                    ("type", JsonValue.Of("tool_result")), ("tool_use_id", JsonValue.Of(result.ToolUseId)),
                    ("content", JsonValue.ArrayOf(result.Content.Select(Block))),
                };
                if (result.IsError)
                {
                    resultMembers.Add(("is_error", JsonValue.Of(true)));
                }
                return JsonValue.ObjectOf([.. resultMembers]);
            case ContentBlock.Thinking thinking:
                return JsonValue.ObjectOf(
                    ("type", JsonValue.Of("thinking")), ("thinking", JsonValue.Of(thinking.Value)), ("signature", JsonValue.Of(thinking.Signature)));
            default:
                throw new ArgumentOutOfRangeException(nameof(block));
        }
    }
}

/// <summary>
/// Thinking per model and purpose. Haiku answers in about a second, so its thinking is off.
/// Opus cannot turn thinking off: it runs at effort <c>low</c>. Sonnet turns it off with
/// <c>between_tools</c> (Mac docs/decisions/2026-12-01-thinking-and-effort.md).
/// </summary>
public static class ThinkingPolicy
{
    public enum Setting
    {
        Disabled,
        BetweenTools,
        ModelDefault,
    }

    public static Setting SettingFor(ClaudeRequest request) => request.Model switch
    {
        ClaudeModel.Haiku => Setting.Disabled,
        ClaudeModel.Sonnet => Setting.BetweenTools,
        _ => Setting.ModelDefault,
    };

    public static string? EffortFor(ClaudeRequest request) => request.Model == ClaudeModel.Haiku ? null : "low";
}
