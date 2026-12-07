using System.Globalization;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcript;

namespace Zmist.Core.Answers;

/// <summary>
/// The part of the conversation an answer sees (1.0 spec §4.6): the rolling summary, then every
/// utterance it does not cover, at least the window.
/// </summary>
public sealed record ConversationWindow(string Summary, IReadOnlyList<StoredMessage> Utterances)
{
    public static ConversationWindow Select(Conversation conversation, IEnumerable<StoredMessage> messages, TimeSpan window, DateTimeOffset now)
    {
        var windowStart = now - window;
        var covered = conversation.SummaryCoversUntil ?? conversation.StartedAt;
        // Never further back than one summary interval before the window: a summary that failed
        // or was skipped must not pull in the whole call.
        var floor = windowStart - Budgets.RollingSummaryInterval;
        var start = Max(Min(covered, windowStart), floor);
        var spoken = messages.Where(message => message.Kind is MessageKind.Utterance or MessageKind.TypedQuestion && message.EndedAt > start).ToList();
        return new ConversationWindow(conversation.RollingSummary, spoken);
    }

    /// <summary>
    /// The line a hotkey answers, among the lines of the last <see cref="Budgets.QuestionLookBack"/>:
    /// the other side's last line of real length; else the last line of real length by either side;
    /// else the other side's last line; else the last line.
    /// </summary>
    public static StoredMessage? LastQuestion(IEnumerable<StoredMessage> messages)
    {
        var spoken = messages.Where(message => message.Kind == MessageKind.Utterance).ToList();
        if (spoken.Count == 0)
        {
            return null;
        }
        var newest = spoken[^1];
        var earliest = newest.StartedAt - Budgets.QuestionLookBack;
        var recent = spoken.Where(message => message.StartedAt >= earliest).ToList();
        var theirs = recent.LastOrDefault(message => message.Speaker == Speaker.Them);
        if (theirs is not null && IsRealLine(theirs))
        {
            return theirs;
        }
        return recent.LastOrDefault(IsRealLine) ?? theirs ?? newest;
    }

    /// <summary>
    /// Stored messages with the lines still being said, in time order. A live line is dropped once
    /// its speaker has a stored line that starts no earlier or that runs past its start.
    /// </summary>
    public static List<StoredMessage> Merging(IEnumerable<StoredMessage> live, IReadOnlyList<StoredMessage> stored)
    {
        var pending = live.Where(line => !stored.Any(message =>
            message.Kind == MessageKind.Utterance && message.Speaker == line.Speaker
            && (message.StartedAt >= line.StartedAt || message.EndedAt > line.StartedAt)));
        return [.. stored.Concat(pending).OrderBy(message => message.StartedAt)];
    }

    /// <summary>What the files are searched for when a hotkey is pressed: the last few lines by either side.</summary>
    public static string RecentLines(IEnumerable<StoredMessage> messages)
    {
        var spoken = messages.Where(message => message.Kind == MessageKind.Utterance).ToList();
        if (spoken.Count == 0)
        {
            return "";
        }
        var earliest = spoken[^1].StartedAt - Budgets.QuestionLookBack;
        var recent = spoken.Where(message => message.StartedAt >= earliest).ToList();
        return string.Join("\n", recent.Skip(Math.Max(0, recent.Count - Budgets.RetrievalLines)).Select(message => message.Text));
    }

    private static bool IsRealLine(StoredMessage message) => WordSplitter.Split(message.Text).Count() >= Budgets.QuestionMinimumWords;

    /// <summary><c>[12:03] Them: …</c> — one line per utterance, times from the call start.</summary>
    public string Transcript(DateTimeOffset since) => string.Join("\n", Utterances.Select(message =>
    {
        var offset = (int)Math.Max(0, (message.StartedAt - since).TotalSeconds);
        var who = message.Kind == MessageKind.TypedQuestion ? "Typed question" : message.Speaker == Speaker.Me ? "Me" : "Them";
        return string.Create(CultureInfo.InvariantCulture, $"[{offset / 60:00}:{offset % 60:00}] ") + who + ": " + message.Text;
    }));

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;

    public bool Equals(ConversationWindow? other) => other is not null && Summary == other.Summary && Utterances.SequenceEqual(other.Utterances);

    public override int GetHashCode() => HashCode.Combine(Summary, Utterances.Count);
}
