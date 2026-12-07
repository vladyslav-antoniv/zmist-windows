using System.Globalization;
using System.Text;
using Zmist.Core.Costs;

namespace Zmist.Core.FileIngestion;

/// <summary>
/// Cuts text without pages into ~600-token parts that never cross a section (1.0 spec §3.3
/// step 3). Paragraphs stay whole unless one alone is too long. Lengths are counted in
/// characters as a reader sees them, as on the Mac.
/// </summary>
public static class TextSplitter
{
    public sealed record Section(string Title, IReadOnlyList<string> Paragraphs);

    public static List<ExtractedPage> Pages(IEnumerable<Section> sections, int firstNumber = 1)
    {
        var limit = Budgets.TextPartTokens * Budgets.SplitCharactersPerToken;
        var pages = new List<ExtractedPage>();
        foreach (var section in sections)
        {
            var current = new List<string>();
            var size = 0;
            void Flush()
            {
                var text = string.Join("\n\n", current).Trim();
                if (text.Length > 0)
                {
                    pages.Add(new ExtractedPage(firstNumber + pages.Count, section.Title, text));
                }
                current.Clear();
                size = 0;
            }
            foreach (var paragraph in section.Paragraphs.SelectMany(each => Split(each, limit)))
            {
                var length = Text.Graphemes.Count(paragraph);
                if (size + length > limit && current.Count > 0)
                {
                    Flush();
                }
                current.Add(paragraph);
                size += length;
            }
            Flush();
        }
        return pages;
    }

    /// <summary>A paragraph longer than a part is cut at sentence ends, then at spaces.</summary>
    public static List<string> Split(string paragraph, int limit)
    {
        var characters = TextElements(paragraph);
        if (characters.Count <= limit)
        {
            return [paragraph];
        }
        var parts = new List<string>();
        var start = 0;
        while (characters.Count - start > limit)
        {
            var windowEnd = start + limit;
            var cut = -1;
            for (var index = windowEnd - 1; index >= start; index--)
            {
                if (characters[index] is "." or "!" or "?" or "\n")
                {
                    cut = index + 1;
                    break;
                }
            }
            if (cut < 0)
            {
                // Not at the window's first character: the previous cut may have left a space there,
                // and cutting before it would make no progress (an endless loop on the Mac).
                for (var index = windowEnd - 1; index > start; index--)
                {
                    if (characters[index] == " ")
                    {
                        cut = index;
                        break;
                    }
                }
            }
            if (cut < 0)
            {
                cut = windowEnd;
            }
            parts.Add(TrimSpaces(Join(characters, start, cut)));
            start = cut;
        }
        var rest = TrimSpaces(Join(characters, start, characters.Count));
        if (rest.Length > 0)
        {
            parts.Add(rest);
        }
        return parts;
    }

    /// <summary>Trims spaces and tabs but not line breaks, as the Mac's <c>.whitespaces</c>.</summary>
    public static string TrimSpaces(string text)
    {
        static bool IsSpace(char character) => character == '\t' || char.GetUnicodeCategory(character) == UnicodeCategory.SpaceSeparator;
        var start = 0;
        var end = text.Length;
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }
        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }
        return text[start..end];
    }

    /// <summary>Paragraphs of plain text: blank lines separate them.</summary>
    public static List<string> Paragraphs(string text) =>
        [.. text.Split("\n\n").Select(paragraph => paragraph.Trim()).Where(paragraph => paragraph.Length > 0)];

    private static List<string> TextElements(string text)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            elements.Add(enumerator.GetTextElement());
        }
        return elements;
    }

    private static string Join(List<string> characters, int start, int end)
    {
        var builder = new StringBuilder();
        for (var index = start; index < end; index++)
        {
            builder.Append(characters[index]);
        }
        return builder.ToString();
    }
}

/// <summary>Reads a text file as UTF-8, or as Windows-1251 when it is not valid UTF-8.</summary>
public static class TextFile
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static TextFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string Read(string path)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw IngestionException.Unreadable(error.Message);
        }
        return Decode(data);
    }

    public static string Decode(byte[] data)
    {
        try
        {
            var text = StrictUtf8.GetString(data);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1251).GetString(data);
        }
    }
}

/// <summary>TXT, code and pasted text: one untitled section.</summary>
public sealed class PlainTextExtractor : IPageExtractor
{
    public Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new Extraction(PagesFrom(TextFile.Read(path))));

    public static List<ExtractedPage> PagesFrom(string text) => TextSplitter.Pages([new TextSplitter.Section("", TextSplitter.Paragraphs(Normalized(text)))]);

    /// <summary>Line ends as one character, as the Mac reads text.</summary>
    public static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}

/// <summary>Markdown: every <c>#</c> heading starts a section.</summary>
public sealed class MarkdownExtractor : IPageExtractor
{
    public Task<Extraction> ExtractAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new Extraction(PagesFrom(TextFile.Read(path))));

    public static List<ExtractedPage> PagesFrom(string text)
    {
        var sections = new List<TextSplitter.Section>();
        var title = "";
        var body = new List<string>();
        void Close()
        {
            var paragraphs = TextSplitter.Paragraphs(string.Join("\n", body));
            if (paragraphs.Count > 0)
            {
                sections.Add(new TextSplitter.Section(title, paragraphs));
            }
            body.Clear();
        }
        foreach (var line in PlainTextExtractor.Normalized(text).Split('\n'))
        {
            if (line.StartsWith('#'))
            {
                Close();
                title = TextSplitter.TrimSpaces(line.TrimStart('#'));
            }
            else
            {
                body.Add(line);
            }
        }
        Close();
        return TextSplitter.Pages(sections);
    }
}
