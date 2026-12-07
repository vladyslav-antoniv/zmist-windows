using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

public enum AnswerKind
{
    Quick,
    Detailed,
}

/// <summary>Where a key press came from.</summary>
public abstract record KeyPressOrigin
{
    private KeyPressOrigin()
    {
    }

    public sealed record Hotkey : KeyPressOrigin
    {
        public static Hotkey Instance { get; } = new();
    }

    /// <summary>A typed question; its text is the question.</summary>
    public sealed record Typed(string Text) : KeyPressOrigin;

    /// <summary>«Try again» or «Answer with Sonnet» on a failed card: its question once more.</summary>
    public sealed record Again(string Question, long? QuestionId) : KeyPressOrigin;
}

/// <summary>
/// The user asked for an answer: a hotkey, a button, or Enter / Ctrl+Enter. Every answer request is
/// built from one; nothing generates without it (CLAUDE.md «Core guardrails»).
/// </summary>
/// <param name="DetailedModel">«Answer with Sonnet»: a detailed answer on this model instead of the space's.</param>
public sealed record KeyPress(AnswerKind Kind, KeyPressOrigin Origin, DateTimeOffset PressedAt, DetailedModel? DetailedModel = null);

/// <summary>An image waiting for the next answer (1.0 spec §4.7): the original for the detailed model, a 1,280-pixel copy for the quick one.</summary>
public sealed record PendingImage(EncodedImage Original, EncodedImage Reduced, long? AttachmentId = null);

public enum AnswerState
{
    Streaming,
    Finished,
    Stopped,
    Failed,
}

/// <summary>Why an answer did not come. Recording goes on in every case.</summary>
public abstract record AnswerFailure
{
    private AnswerFailure()
    {
    }

    public sealed record NoQuestion : AnswerFailure;

    public sealed record DailyLimitReached : AnswerFailure;

    public sealed record Claude(ClaudeError Error) : AnswerFailure;

    public sealed record Refused(ClaudeRequestRefusal Refusal) : AnswerFailure;

    public sealed record Storage(string Detail) : AnswerFailure;

    /// <summary>The request ended without answer text: <c>pause_turn</c>, a tool asked for after the last tool round, or an empty reply.</summary>
    public sealed record NoAnswer(string StopReason) : AnswerFailure;
}

/// <summary>What the card says about money (1.0 spec §7.3; unknown is not zero).</summary>
public abstract record AnswerPrice
{
    private AnswerPrice()
    {
    }

    /// <summary>Streaming, or nothing was sent.</summary>
    public sealed record None : AnswerPrice;

    public sealed record Known(Money Amount) : AnswerPrice;

    /// <summary>A request went out and no <c>usage</c> came back: Anthropic may bill it.</summary>
    public sealed record Unknown : AnswerPrice;
}

/// <summary>One answer card in the chat (screen 7).</summary>
public sealed record AnswerCard
{
    public required Guid Id { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required AnswerKind Kind { get; init; }
    public required ClaudeModel Model { get; init; }
    public required string Question { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<PageTag> Sources { get; init; } = [];
    public IReadOnlyList<Citation> Citations { get; init; } = [];
    public AnswerState State { get; init; } = AnswerState.Streaming;
    /// <summary>Set when <see cref="State"/> is <see cref="AnswerState.Failed"/>.</summary>
    public AnswerFailure? Failure { get; init; }
    public TimeSpan? Elapsed { get; init; }
    public Money? Cost { get; init; }
    /// <summary>The model hit <c>max_tokens</c>: the text is kept and saved, but it stops mid-way.</summary>
    public bool IsCutShort { get; init; }
    /// <summary>The stored answer row, once saved: "How the answer was built" reads it.</summary>
    public long? MessageId { get; init; }
    /// <summary>The utterance or typed question it answers.</summary>
    public long? QuestionId { get; init; }
    /// <summary>The image this answer was asked with; «Try again» sends it once more.</summary>
    public PendingImage? Screenshot { get; init; }

    public AnswerPrice Price => Cost is { } cost
        ? new AnswerPrice.Known(cost)
        : State == AnswerState.Stopped || Failure is AnswerFailure.Claude ? new AnswerPrice.Unknown() : new AnswerPrice.None();

    /// <summary>«Try again», or «Answer with Sonnet» with a model: a new key press for the same question.</summary>
    public KeyPress AgainPress(DateTimeOffset now, DetailedModel? detailedModel = null) =>
        new(Kind, new KeyPressOrigin.Again(Question, QuestionId), now, detailedModel);

    public AnswerCard Failing(AnswerFailure failure) => this with { State = AnswerState.Failed, Failure = failure };
}

/// <summary>How a streamed answer ended, read from the last <c>stop_reason</c> and its text.</summary>
public abstract record AnswerEnding
{
    private AnswerEnding()
    {
    }

    public sealed record Complete : AnswerEnding;

    public sealed record CutShort : AnswerEnding;

    public sealed record Failed(AnswerFailure Failure) : AnswerEnding;

    public static AnswerEnding Of(string stopReason, string text)
    {
        if (stopReason == "refusal")
        {
            return new Failed(new AnswerFailure.Refused(new ClaudeRequestRefusal.DeclinedByClaude()));
        }
        if (text.Length == 0)
        {
            return new Failed(new AnswerFailure.NoAnswer(stopReason));
        }
        return stopReason switch
        {
            "end_turn" or "stop_sequence" => new Complete(),
            "max_tokens" => new CutShort(),
            _ => new Failed(new AnswerFailure.NoAnswer(stopReason)),
        };
    }
}
