using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>
/// Reads page tags the models write: <c>⟦f1:12⟧</c> at the end of a quick answer,
/// <c>f1:12,f1:15,f2:4</c> from page selection (1.0 spec §4.1, §4.2).
/// </summary>
public static partial class PageTagParser
{
    private const char Open = '⟦';
    private const char Close = '⟧';

    [GeneratedRegex(@"f(\d+):(\d+)")]
    private static partial Regex TagPattern();

    /// <summary>The answer without its bracketed tags, and the tags in order, once each.</summary>
    public static (string Text, IReadOnlyList<PageTag> Tags) SplitAnswer(string text)
    {
        var tags = new List<PageTag>();
        var clean = new StringBuilder();
        var rest = 0;
        while (rest < text.Length && text.IndexOf(Open, rest) is var open && open >= 0)
        {
            clean.Append(text, rest, open - rest);
            var close = text.IndexOf(Close, open);
            if (close < 0)
            {
                rest = open;
                break;
            }
            tags.AddRange(ParseList(text[(open + 1)..close]));
            rest = close + 1;
        }
        clean.Append(text, rest, text.Length - rest);
        return (clean.ToString().Trim(), Unique(tags));
    }

    /// <summary>The answer as it may be shown before it is saved clean: finished tags dropped, a half-written one cut off.</summary>
    public static string VisibleText(string text)
    {
        var clean = SplitAnswer(text).Text;
        var open = clean.IndexOf(Open);
        return open < 0 ? clean : clean[..open].Trim();
    }

    /// <summary><c>f1:12, f1:15</c> → tags; anything else in the text is ignored.</summary>
    public static IReadOnlyList<PageTag> ParseList(string text)
    {
        var tags = new List<PageTag>();
        foreach (Match match in TagPattern().Matches(text))
        {
            if (long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var file)
                && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var page))
            {
                tags.Add(new PageTag(file, page));
            }
        }
        return Unique(tags);
    }

    private static List<PageTag> Unique(IEnumerable<PageTag> tags)
    {
        var seen = new HashSet<PageTag>();
        return [.. tags.Where(seen.Add)];
    }
}
