using System.Text.Json;
using Zmist.Core.Costs;
using Zmist.Core.Json;
using Zmist.Core.Text;

namespace Zmist.Core.Transcription;

/// <summary>
/// The start request of a Soniox real-time stream. The API key travels in the connection's
/// <c>Authorization</c> header, never in this body.
/// </summary>
public static class SonioxStartRequest
{
    /// <summary>Zmist users speak Ukrainian and English, often mixed.</summary>
    public static readonly IReadOnlyList<string> LanguageHints = ["uk", "en"];

    public static string Encode(SpeechContext context, string model = SonioxEndpoints.RealtimeModel)
    {
        var members = new List<(string, JsonValue)>
        {
            ("model", JsonValue.Of(model)),
            ("audio_format", JsonValue.Of("pcm_s16le")),
            ("sample_rate", JsonValue.Of(Budgets.AudioSampleRate)),
            ("num_channels", JsonValue.Of(1)),
            ("language_hints", JsonValue.ArrayOf(LanguageHints.Select(JsonValue.Of))),
        };
        if (TrimmedContext(context) is { } trimmed)
        {
            members.Add(("context", trimmed));
        }
        members.Add(("enable_endpoint_detection", JsonValue.Of(true)));
        members.Add(("enable_reconnect", JsonValue.Of(true)));
        return SwiftJsonWriter.Write(JsonValue.ObjectOf([.. members]), SwiftJsonFormatting.None);
    }

    /// <summary>
    /// Fits the context under <see cref="Budgets.SonioxContextMaxCharacters"/>: the topic first, then terms
    /// in the order given, then as much description as fits. <c>null</c> when nothing is left.
    /// </summary>
    public static JsonValue? TrimmedContext(SpeechContext context)
    {
        var left = Budgets.SonioxContextMaxCharacters;
        var topic = Graphemes.Prefix(context.Topic, left);
        left -= Graphemes.Count(topic);
        var terms = new List<string>();
        foreach (var term in context.Terms)
        {
            var length = Graphemes.Count(term);
            if (term.Length > 0 && length <= left)
            {
                terms.Add(term);
                left -= length;
            }
        }
        var text = Graphemes.Prefix(context.Description, left);
        if (topic.Length == 0 && terms.Count == 0 && text.Length == 0)
        {
            return null;
        }
        var members = new List<(string, JsonValue)>();
        if (topic.Length > 0)
        {
            members.Add(("general", JsonValue.ArrayOf([JsonValue.ObjectOf(("key", JsonValue.Of("topic")), ("value", JsonValue.Of(topic)))])));
        }
        if (text.Length > 0)
        {
            members.Add(("text", JsonValue.Of(text)));
        }
        if (terms.Count > 0)
        {
            members.Add(("terms", JsonValue.ArrayOf(terms.Select(JsonValue.Of))));
        }
        return JsonValue.ObjectOf([.. members]);
    }
}

/// <summary>Messages Zmist sends besides audio. Pings are not numbered by Soniox.</summary>
public static class SonioxControl
{
    public static string Ping(int id) =>
        SwiftJsonWriter.Write(JsonValue.ObjectOf(("type", JsonValue.Of("ping")), ("id", JsonValue.Of(id))), SwiftJsonFormatting.None);

    public static string Finalize() =>
        SwiftJsonWriter.Write(JsonValue.ObjectOf(("type", JsonValue.Of("finalize"))), SwiftJsonFormatting.None);

    public static string Reconnect(string token, int lastSeq) =>
        SwiftJsonWriter.Write(JsonValue.ObjectOf(
            ("type", JsonValue.Of("reconnect")), ("reconnect_token", JsonValue.Of(token)), ("last_seq", JsonValue.Of(lastSeq))),
            SwiftJsonFormatting.None);
}

public sealed record SonioxToken(string Text, int StartMs, int EndMs, bool IsFinal)
{
    /// <summary><c>&lt;end&gt;</c> — endpoint detected; <c>&lt;fin&gt;</c> — a <c>finalize</c> was honored.</summary>
    public bool IsUtteranceBoundary => Text is "<end>" or "<fin>";
}

public abstract record SonioxServerMessage
{
    private SonioxServerMessage()
    {
    }

    public sealed record ReconnectInfo(string Token, Uri Url) : SonioxServerMessage;

    public sealed record Reconnected(string Token, int LastRequest) : SonioxServerMessage;

    public sealed record Pong(int? Id) : SonioxServerMessage;

    public sealed record Transcription(int? Seq, IReadOnlyList<SonioxToken> Tokens, int FinalAudioMs, bool Finished) : SonioxServerMessage
    {
        public bool Equals(Transcription? other) =>
            other is not null && Seq == other.Seq && FinalAudioMs == other.FinalAudioMs && Finished == other.Finished && Tokens.SequenceEqual(other.Tokens);

        public override int GetHashCode() => HashCode.Combine(Seq, FinalAudioMs, Finished, Tokens.Count);
    }

    public sealed record Error(int Code, string Type, string Message) : SonioxServerMessage;
}

public sealed class SonioxParseException(string detail) : Exception(detail);

public static class SonioxMessageParser
{
    public static SonioxServerMessage Parse(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new SonioxParseException("not JSON");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new SonioxParseException("not JSON");
            }
            try
            {
                return ParseObject(root);
            }
            catch (InvalidOperationException error)
            {
                throw new SonioxParseException("not JSON: " + error.Message);
            }
        }
    }

    private static SonioxServerMessage ParseObject(JsonElement root)
    {
        if (Int(root, "error_code") is { } code)
        {
            return new SonioxServerMessage.Error(code, Text(root, "error_type") ?? "", Text(root, "error_message") ?? "");
        }
        var type = Text(root, "type");
        switch (type)
        {
            case "reconnect":
                var token = Text(root, "reconnect_token");
                var url = Text(root, "reconnect_url");
                if (token is null || url is null || !Uri.TryCreate(url, UriKind.Absolute, out var parsed))
                {
                    throw new SonioxParseException("reconnect without token or url");
                }
                return new SonioxServerMessage.ReconnectInfo(token, parsed);
            case "reconnected":
                var newToken = Text(root, "reconnect_token");
                if (newToken is null || Int(root, "last_request") is not { } lastRequest)
                {
                    throw new SonioxParseException("reconnected without token or last_request");
                }
                return new SonioxServerMessage.Reconnected(newToken, lastRequest);
            case "pong":
                return new SonioxServerMessage.Pong(Int(root, "id"));
            case null:
                if (!root.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Array)
                {
                    throw new SonioxParseException("no tokens, no type");
                }
                var parsedTokens = tokens.EnumerateArray().Select(token => new SonioxToken(
                    Text(token, "text") ?? throw new SonioxParseException("a token without text"),
                    Int(token, "start_ms") ?? 0, Int(token, "end_ms") ?? 0, Bool(token, "is_final") ?? false)).ToList();
                return new SonioxServerMessage.Transcription(Int(root, "seq"), parsedTokens, Int(root, "final_audio_proc_ms") ?? 0, Bool(root, "finished") ?? false);
            default:
                throw new SonioxParseException($"type {type}");
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;

    private static bool? Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetBoolean() : null;
}
