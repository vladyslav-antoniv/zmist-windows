using System.Globalization;

namespace Zmist.Core.Text;

/// <summary>Counts and cuts text by what a reader sees as one character, as Swift's <c>String.count</c> does.</summary>
public static class Graphemes
{
    public static int Count(string text) => new StringInfo(text).LengthInTextElements;

    public static string Prefix(string text, int count)
    {
        if (count <= 0)
        {
            return "";
        }
        var info = new StringInfo(text);
        return count >= info.LengthInTextElements ? text : info.SubstringByTextElements(0, count);
    }
}
