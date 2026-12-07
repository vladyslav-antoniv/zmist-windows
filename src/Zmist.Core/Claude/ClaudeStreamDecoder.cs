using System.Text.Json;

namespace Zmist.Core.Claude;

/// <summary>
/// Turns the <c>data:</c> lines of a Messages API stream into <see cref="AnswerEvent"/>s and
/// rebuilds the assistant turn, block by block, for a tool round.
/// </summary>
public sealed class ClaudeStreamDecoder(ClaudeModel model)
{
    private abstract record Builder
    {
        public sealed record TextBlock(string Text) : Builder;

        public sealed record ThinkingBlock(string Text, string Signature) : Builder;

        public sealed record ToolUseBlock(string Id, string Name, string Json) : Builder;
    }

    private readonly SortedDictionary<int, Builder> _builders = [];
    private TokenUsage? _usage;
    private string _stopReason = "";

    public bool EmittedText { get; private set; }

    /// <summary>One line of the response body. Returns what to show; throws on an error event or a broken message.</summary>
    public IReadOnlyList<AnswerEvent> Consume(string line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            return [];
        }
        var payload = line[5..].Trim(' ', '\t');
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            throw new ClaudeException(new ClaudeError.MalformedResponse("unreadable stream line"));
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") is not { } type)
            {
                throw new ClaudeException(new ClaudeError.MalformedResponse("unreadable stream line"));
            }
            switch (type)
            {
                case "message_start":
                    if (Object(root, "message") is { } message && Object(message, "usage") is { } startUsage)
                    {
                        _usage = UsageFrom(startUsage, null);
                    }
                    break;
                case "content_block_start":
                    if (Int(root, "index") is not { } startIndex || Object(root, "content_block") is not { } block)
                    {
                        throw new ClaudeException(new ClaudeError.MalformedResponse("content_block_start"));
                    }
                    switch (Text(block, "type"))
                    {
                        case "text":
                            _builders[startIndex] = new Builder.TextBlock(Text(block, "text") ?? "");
                            break;
                        case "thinking":
                            _builders[startIndex] = new Builder.ThinkingBlock(Text(block, "thinking") ?? "", Text(block, "signature") ?? "");
                            break;
                        case "tool_use":
                            _builders[startIndex] = new Builder.ToolUseBlock(Text(block, "id") ?? "", Text(block, "name") ?? "", "");
                            break;
                    }
                    break;
                case "content_block_delta":
                    if (Int(root, "index") is not { } deltaIndex || Object(root, "delta") is not { } delta)
                    {
                        throw new ClaudeException(new ClaudeError.MalformedResponse("content_block_delta"));
                    }
                    return Apply(delta, deltaIndex);
                case "message_delta":
                    if (Object(root, "delta") is { } messageDelta && Text(messageDelta, "stop_reason") is { } reason)
                    {
                        _stopReason = reason;
                    }
                    if (Object(root, "usage") is { } deltaUsage)
                    {
                        _usage = UsageFrom(deltaUsage, _usage);
                    }
                    break;
                case "message_stop":
                    return [Finish()];
                case "error":
                    var error = Object(root, "error");
                    throw new ClaudeException(ClaudeErrorMapping.FromType(
                        error is { } e ? Text(e, "type") ?? "" : "", error is { } m ? Text(m, "message") ?? "" : "",
                        error is { } d ? Object(d, "details") : null));
            }
            return [];
        }
    }

    private List<AnswerEvent> Apply(JsonElement delta, int index)
    {
        _builders.TryGetValue(index, out var builder);
        switch (Text(delta, "type"), builder)
        {
            case ("text_delta", Builder.TextBlock text):
                var piece = Text(delta, "text") ?? "";
                _builders[index] = new Builder.TextBlock(text.Text + piece);
                EmittedText = EmittedText || piece.Length > 0;
                return piece.Length == 0 ? [] : [new AnswerEvent.Text(piece)];
            case ("citations_delta", _):
                if (Object(delta, "citation") is not { } raw || Text(raw, "type") != "search_result_location")
                {
                    return [];
                }
                return [new AnswerEvent.Cited(new Citation(Text(raw, "source") ?? "", Text(raw, "title") ?? "", Text(raw, "cited_text") ?? ""))];
            case ("thinking_delta", Builder.ThinkingBlock thinking):
                _builders[index] = thinking with { Text = thinking.Text + (Text(delta, "thinking") ?? "") };
                break;
            case ("signature_delta", Builder.ThinkingBlock signed):
                _builders[index] = signed with { Signature = signed.Signature + (Text(delta, "signature") ?? "") };
                break;
            case ("input_json_delta", Builder.ToolUseBlock tool):
                _builders[index] = tool with { Json = tool.Json + (Text(delta, "partial_json") ?? "") };
                break;
        }
        return [];
    }

    public AnswerEvent Finish()
    {
        if (_usage is not { } usage)
        {
            throw new ClaudeException(new ClaudeError.UsageMissing());
        }
        if (!model.AllowsCaching() && usage.CacheWriteTokens > 0)
        {
            throw new ClaudeException(new ClaudeError.CacheWriteOnDetailedModel(usage.CacheWriteTokens));
        }
        var content = _builders.Values.Select<Builder, ContentBlock>(builder => builder switch
        {
            Builder.TextBlock text => new ContentBlock.Text(text.Text),
            Builder.ThinkingBlock thinking => new ContentBlock.Thinking(thinking.Text, thinking.Signature),
            Builder.ToolUseBlock tool => new ContentBlock.ToolUse(tool.Id, tool.Name, tool.Json),
            _ => throw new InvalidOperationException("unknown builder"),
        }).ToList();
        return new AnswerEvent.Finished(_stopReason, usage, content);
    }

    /// <summary>
    /// Reads a <c>usage</c> object. A cache write without the TTL split is counted as 1-hour, the
    /// dearer price, so the meter never under-counts.
    /// </summary>
    public static TokenUsage UsageFrom(JsonElement raw, TokenUsage? previous)
    {
        var usage = previous ?? new TokenUsage();
        if (Int(raw, "input_tokens") is { } input)
        {
            usage = usage with { InputTokens = input };
        }
        if (Int(raw, "cache_read_input_tokens") is { } read)
        {
            usage = usage with { CacheReadTokens = read };
        }
        if (Int(raw, "output_tokens") is { } output)
        {
            usage = usage with { OutputTokens = output };
        }
        if (Object(raw, "cache_creation") is { } split)
        {
            usage = usage with { CacheWrite5mTokens = Int(split, "ephemeral_5m_input_tokens") ?? 0, CacheWrite1hTokens = Int(split, "ephemeral_1h_input_tokens") ?? 0 };
        }
        else if (Int(raw, "cache_creation_input_tokens") is { } total)
        {
            usage = usage with { CacheWrite5mTokens = 0, CacheWrite1hTokens = total };
        }
        return usage;
    }

    internal static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    internal static JsonElement? Object(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;
}

public static class ClaudeErrorMapping
{
    public static ClaudeError FromStatus(int status, byte[] body)
    {
        JsonElement? error = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            error = ClaudeStreamDecoder.Object(document.RootElement, "error")?.Clone();
        }
        catch (JsonException)
        {
            // A body that is not JSON (a proxy's HTML page) still has a status to go by.
        }
        var type = error is { } e ? ClaudeStreamDecoder.Text(e, "type") ?? "" : "";
        var message = error is { } m ? ClaudeStreamDecoder.Text(m, "message") ?? $"HTTP {status}" : $"HTTP {status}";
        return status switch
        {
            401 => new ClaudeError.InvalidKey(),
            402 => new ClaudeError.BalanceEmpty(),
            403 => new ClaudeError.PermissionDenied(message),
            429 => FromType("rate_limit_error", message, error is { } d ? ClaudeStreamDecoder.Object(d, "details") : null),
            529 => new ClaudeError.Overloaded(),
            >= 500 => new ClaudeError.ServerError(status),
            _ => type.Length == 0 ? new ClaudeError.BadRequest(message) : FromType(type, message, null),
        };
    }

    public static ClaudeError FromType(string type, string message, JsonElement? details) => type switch
    {
        "authentication_error" => new ClaudeError.InvalidKey(),
        "billing_error" => new ClaudeError.BalanceEmpty(),
        "permission_error" => new ClaudeError.PermissionDenied(message),
        "rate_limit_error" => details is { } d && ClaudeStreamDecoder.Text(d, "error_code") == "enforced_spend_limit_reached"
            ? new ClaudeError.SpendCapReached()
            : new ClaudeError.RateLimited(),
        "overloaded_error" => new ClaudeError.Overloaded(),
        "api_error" => new ClaudeError.ServerError(500),
        _ => new ClaudeError.BadRequest(message),
    };
}
