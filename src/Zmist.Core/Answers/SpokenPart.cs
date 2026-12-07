namespace Zmist.Core.Answers;

/// <summary>
/// An answer has two parts: what the materials say, with its sources, and the same thing the
/// way the user would say it out loud. The model writes the second part after a line that starts
/// with <see cref="Marker"/>, sometimes in bold.
/// </summary>
public static class SpokenPart
{
    public const string Marker = "SAY:";

    /// <summary>
    /// The answer split at the first line that starts with the marker. <c>Spoken</c> is null until
    /// the model has written it; a half-written marker at the end is not shown.
    /// </summary>
    public static (string Main, string? Spoken) Split(string text)
    {
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }
            if (MarkerOpening(text, lineStart, lineEnd) is { } opening)
            {
                var spoken = SpokenText(text[opening.End..], opening.Bold);
                return (MainText(text[..lineStart]), spoken.Length == 0 ? null : spoken);
            }
            lineStart = lineEnd + 1;
        }
        return (WithoutHalfMarker(text), null);
    }

    /// <summary><c>SAY:</c> or <c>**SAY:</c> at the start of the line, after spaces.</summary>
    private static (int End, bool Bold)? MarkerOpening(string text, int start, int end)
    {
        var position = start;
        while (position < end && text[position] == ' ')
        {
            position++;
        }
        var bold = string.CompareOrdinal(text, position, "**", 0, 2) == 0 && position + 2 <= end;
        if (bold)
        {
            position += 2;
        }
        if (position + Marker.Length > end || string.CompareOrdinal(text, position, Marker, 0, Marker.Length) != 0)
        {
            return null;
        }
        return (position + Marker.Length, bold);
    }

    private static string MainText(string text)
    {
        var main = text.Trim();
        if (main != "**" && !main.EndsWith("\n**", StringComparison.Ordinal))
        {
            return main;
        }
        return main[..^2].Trim();
    }

    /// <summary><c>**SAY:** words</c> and <c>**SAY: words**</c> both give <c>words</c>.</summary>
    private static string SpokenText(string text, bool bold)
    {
        var spoken = text.Trim();
        if (spoken.StartsWith("**", StringComparison.Ordinal))
        {
            spoken = spoken[2..];
        }
        else if (bold && spoken.EndsWith("**", StringComparison.Ordinal))
        {
            spoken = spoken[..^2];
        }
        return spoken.Trim();
    }

    /// <summary>While streaming, a last line that may still become the marker (<c>S</c>, <c>SA</c>, <c>**SA</c>) is held back.</summary>
    private static string WithoutHalfMarker(string text)
    {
        var newline = text.LastIndexOf('\n');
        if (newline < 0)
        {
            return text;
        }
        var core = text[(newline + 1)..].TrimStart(' ');
        var stars = core.TakeWhile(character => character == '*').Count();
        if (stars > 2)
        {
            return text;
        }
        core = core[stars..];
        if ((stars == 0 && core.Length == 0) || core.Length >= Marker.Length || !Marker.StartsWith(core, StringComparison.Ordinal))
        {
            return text;
        }
        return text[..newline].Trim();
    }
}
