using Zmist.Core.Claude;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>Pages for the detailed answer, with what page selection cost.</summary>
/// <param name="SelectionUsage">Null when selection was skipped (everything fits, or a quick answer's tags were reused).</param>
public sealed record DetailedPages(
    IReadOnlyList<ContentBlock> Blocks, IReadOnlyList<EncodedImage> Images, IReadOnlyList<PageTag> Tags,
    TokenUsage? SelectionUsage, long SelectionMilliseconds);

/// <summary>A step after page selection failed. The selection was billed all the same, and this is what it cost.</summary>
public sealed class SelectionBilledException(TokenUsage usage, Exception reason) : Exception(reason.Message, reason)
{
    public TokenUsage Usage { get; } = usage;
}

/// <summary>What answers need from the file core (1.0 spec §4.1–§4.3).</summary>
public interface IMaterialAnswerSource
{
    Task<AnswerContext> ContextAsync(Space space, long conversationId, CancellationToken cancellationToken = default);

    /// <summary>For the quick answer: the 4 best pages of «searched» files, original text.</summary>
    Task<IReadOnlyList<ContentBlock>> QuickPagesAsync(string question, Space space, long conversationId, CancellationToken cancellationToken = default);

    Task<DetailedPages> DetailedPagesAsync(string question, ConversationWindow window, DateTimeOffset callStart, Space space, long conversationId,
        IReadOnlyList<PageTag>? reusedTags, bool wider, CancellationToken cancellationToken = default);

    /// <summary>The <c>open_pages</c> tool: pages by tag.</summary>
    Task<IReadOnlyList<ContentBlock>> OpenPagesAsync(IReadOnlyList<PageTag> tags, Space space, long conversationId, CancellationToken cancellationToken = default);

    /// <summary>The <c>search</c> tool: local search, best pages.</summary>
    Task<IReadOnlyList<ContentBlock>> SearchPagesAsync(string query, Space space, long conversationId, CancellationToken cancellationToken = default);
}

/// <summary>Where a page lives for the model: <c>zmist://f1/15</c>.</summary>
public static class PageSources
{
    public static string Source(PageTag tag) => $"zmist://f{tag.FileId}/{tag.PageNumber}";

    /// <summary><c>zmist://f1/15</c> back to a tag, for citations.</summary>
    public static PageTag? TagFromSource(string source)
    {
        var tags = PageTagParser.ParseList(source.Replace("zmist://", "", StringComparison.Ordinal).Replace('/', ':'));
        return tags.Count > 0 ? tags[0] : null;
    }
}
