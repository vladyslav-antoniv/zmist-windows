using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcript;

/// <summary>
/// Without headphones the other side's voice reaches the microphone and is transcribed twice:
/// once as "them", once as "me" (1.0 spec §6.3).
/// </summary>
public static class EchoDetector
{
    public static bool IsEcho(StoredMessage mine, IEnumerable<StoredMessage> messages)
    {
        var myWords = Words(mine.Text);
        if (myWords.Count < Budgets.EchoMinimumWords)
        {
            return false;
        }
        return messages.Any(theirs =>
        {
            if (theirs.Kind != MessageKind.Utterance || theirs.Speaker != Speaker.Them
                || (theirs.StartedAt - mine.StartedAt).Duration() > Budgets.EchoWindow)
            {
                return false;
            }
            var theirWords = Words(theirs.Text);
            if (theirWords.Count < Budgets.EchoMinimumWords)
            {
                return false;
            }
            var shared = myWords.Intersect(theirWords).Count();
            return (double)shared / Math.Min(myWords.Count, theirWords.Count) >= Budgets.EchoWordOverlap;
        });
    }

    /// <summary>Words as the Mac splits them: runs of letters and digits, lower case.</summary>
    public static HashSet<string> Words(string text) => [.. WordSplitter.Split(text.ToLowerInvariant())];
}

/// <summary>Splits text into runs of letters and digits, as the Mac's <c>split { !$0.isLetter &amp;&amp; !$0.isNumber }</c>.</summary>
public static class WordSplitter
{
    public static IEnumerable<string> Split(string text)
    {
        var start = -1;
        for (var index = 0; index < text.Length; index++)
        {
            var isWordCharacter = char.IsLetterOrDigit(text, index) || char.GetUnicodeCategory(text, index)
                is System.Globalization.UnicodeCategory.LetterNumber or System.Globalization.UnicodeCategory.OtherNumber
                or System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;
            if (isWordCharacter && start < 0)
            {
                start = index;
            }
            else if (!isWordCharacter && start >= 0)
            {
                yield return text[start..index];
                start = -1;
            }
        }
        if (start >= 0)
        {
            yield return text[start..];
        }
    }
}
