using Zmist.Core.Claude;

namespace Zmist.Core.Storage.Records;

public enum Speaker
{
    /// <summary>The microphone channel.</summary>
    Me,
    /// <summary>The call-audio channel.</summary>
    Them,
}

public enum MessageKind
{
    Utterance,
    TypedQuestion,
    QuickAnswer,
    DetailedAnswer,
}

public static class MessageValues
{
    public static string Stored(this Speaker speaker) => speaker == Speaker.Me ? "me" : "them";

    public static Speaker ParseSpeaker(string stored) => stored switch
    {
        "me" => Speaker.Me,
        "them" => Speaker.Them,
        _ => throw new FormatException($"Unknown speaker '{stored}'."),
    };

    public static string Stored(this MessageKind kind) => kind switch
    {
        MessageKind.Utterance => "utterance",
        MessageKind.TypedQuestion => "typed_question",
        MessageKind.QuickAnswer => "quick_answer",
        MessageKind.DetailedAnswer => "detailed_answer",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static MessageKind ParseKind(string stored) => stored switch
    {
        "utterance" => MessageKind.Utterance,
        "typed_question" => MessageKind.TypedQuestion,
        "quick_answer" => MessageKind.QuickAnswer,
        "detailed_answer" => MessageKind.DetailedAnswer,
        _ => throw new FormatException($"Unknown message kind '{stored}'."),
    };
}

/// <summary>A row of the chat: an utterance, a typed question or an answer.</summary>
public sealed record StoredMessage
{
    public long? Id { get; init; }
    public required long ConversationId { get; init; }
    public required MessageKind Kind { get; init; }
    /// <summary>Set for utterances only.</summary>
    public Speaker? Speaker { get; init; }
    public required string Text { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset EndedAt { get; init; }
    public ClaudeModel? Model { get; init; }
    public IReadOnlyList<PageTag>? Sources { get; init; }
    public long? QuestionMessageId { get; init; }

    public bool Equals(StoredMessage? other) =>
        other is not null
        && Id == other.Id && ConversationId == other.ConversationId && Kind == other.Kind && Speaker == other.Speaker
        && Text == other.Text && StartedAt == other.StartedAt && EndedAt == other.EndedAt && Model == other.Model
        && QuestionMessageId == other.QuestionMessageId
        && (Sources is null ? other.Sources is null : other.Sources is not null && Sources.SequenceEqual(other.Sources));

    public override int GetHashCode() => HashCode.Combine(Id, ConversationId, Kind, Speaker, Text, StartedAt, EndedAt);
}
