using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Diagnostics;
using Zmist.Core.FileIngestion;
using Zmist.Core.SearchIndex;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Text;

namespace Zmist.Core.Answers;

/// <summary>The file core behind answers: context, found pages, page selection, the safety net, the tools (1.0 spec §4.1–§4.3).</summary>
public sealed class MaterialAnswers(AppDatabase database, MaterialFolders folders, IEmbedder embedder, IAnswerProvider provider, IImageCodec images)
    : IMaterialAnswerSource
{
    private readonly PageSearch _search = new(database, embedder);

    public async Task<AnswerContext> ContextAsync(Space space, long conversationId, CancellationToken cancellationToken = default)
    {
        if (space.Id is not { } spaceId)
        {
            return new AnswerContext(space);
        }
        return MaterialContext.Context(space, await MaterialContext.LoadAsync(database, spaceId, conversationId));
    }

    public async Task<IReadOnlyList<ContentBlock>> QuickPagesAsync(string question, Space space, long conversationId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(space, conversationId);
        if (loaded.SearchedFileIds.Count == 0)
        {
            return [];
        }
        var hits = await _search.SearchAsync(question, loaded.SearchedFileIds, Budgets.QuickSearchPages, cancellationToken);
        return [.. Candidates(hits.Select(hit => hit.Tag), loaded).OrderBy(entry => entry.Key).Select(entry => (ContentBlock)new ContentBlock.Text(
            $"⟦{entry.Key}⟧ «{entry.Value.FileName}»\n" + IngestionPipeline.ReadableText(entry.Value.Page), TokenWeight.Of(entry.Value.Page.WeightTokens)))];
    }

    public async Task<DetailedPages> DetailedPagesAsync(string question, ConversationWindow window, DateTimeOffset callStart, Space space, long conversationId,
        IReadOnlyList<PageTag>? reusedTags, bool wider, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(space, conversationId);
        var allTags = loaded.AllFileIds.SelectMany(id => loaded.Pages.GetValueOrDefault(id, []).Select(page => page.Tag)).ToList();
        if (allTags.Count == 0)
        {
            return new DetailedPages([], [], [], null, 0);
        }
        var everything = Candidates(allTags, loaded);
        var totalWeight = everything.Values.Sum(PageAssembler.WeightOf);
        List<PageTag> order;
        TokenUsage? usage = null;
        var started = DateTimeOffset.UtcNow;
        if (totalWeight <= Budgets.DetailedPagesTokenCeiling)
        {
            // Everything fits: every page goes, no selection (§4.2).
            order = allTags;
        }
        else if (reusedTags is { Count: > 0 } && !wider)
        {
            order = [.. reusedTags];
        }
        else
        {
            // Not stopped with the answer: a selection sent is billed, and only one that finishes says what it cost.
            var selection = await SelectPagesAsync(question, window, callStart, space, loaded, wider);
            order = [.. selection.Tags];
            usage = selection.Usage;
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var safetyNet = await _search.SearchAsync(question, loaded.AllFileIds, Budgets.SafetyNetSearchPages, cancellationToken);
            order.AddRange(safetyNet.Select(hit => hit.Tag).Where(tag => !order.Contains(tag)));
        }
        catch (Exception error) when (usage is { } paid && error is not OutOfMemoryException)
        {
            throw new SelectionBilledException(paid, error);
        }
        var assembled = PageAssembler.Assemble(order, everything, wider);
        var pageImages = assembled.Tags.Select(tag => PageImage(tag, everything[tag].Page)).OfType<EncodedImage>().ToList();
        return new DetailedPages(assembled.Blocks, pageImages, assembled.Tags, usage, (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }

    public async Task<IReadOnlyList<ContentBlock>> OpenPagesAsync(IReadOnlyList<PageTag> tags, Space space, long conversationId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(space, conversationId);
        return PageAssembler.Assemble(tags, Candidates(tags.Take(Budgets.SelectionMaxPages), loaded), wider: false).Blocks;
    }

    public async Task<IReadOnlyList<ContentBlock>> SearchPagesAsync(string query, Space space, long conversationId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(space, conversationId);
        var hits = await _search.SearchAsync(query, loaded.AllFileIds, Budgets.SafetyNetSearchPages, cancellationToken);
        var tags = hits.Select(hit => hit.Tag).ToList();
        return PageAssembler.Assemble(tags, Candidates(tags, loaded), wider: false).Blocks;
    }

    private Task<MaterialContext.Loaded> LoadAsync(Space space, long conversationId) =>
        MaterialContext.LoadAsync(database, space.Id ?? throw new ConversationNotFoundException(-1), conversationId);

    /// <summary>Haiku names the pages, with the same cached prefix as the quick answer.</summary>
    private async Task<(IReadOnlyList<PageTag> Tags, TokenUsage Usage)> SelectPagesAsync(string question, ConversationWindow window, DateTimeOffset callStart,
        Space space, MaterialContext.Loaded loaded, bool wider)
    {
        var snippets = new List<ContentBlock>();
        if (loaded.SearchedFileIds.Count > 0)
        {
            var hits = await _search.SearchAsync(question, loaded.SearchedFileIds, Budgets.SelectionSearchSnippets, CancellationToken.None);
            snippets.Add(new ContentBlock.Text("Search snippets:\n" + string.Join("\n", hits.Select(hit => $"{hit.Tag}: {Graphemes.Prefix(hit.Snippet, Budgets.SnippetCharacters)}"))));
        }
        var request = HaikuPromptLayout.Request(RequestPurpose.PageSelection, MaterialContext.Context(space, loaded), window, callStart,
            Prompts.SelectionTask(question), snippets);
        var result = await BackgroundRequest.CollectAsync(request, provider, CancellationToken.None);
        var limit = wider ? Budgets.WiderMaxPages : Budgets.SelectionMaxPages;
        return ([.. PageTagParser.ParseList(result.Text).Take(limit)], result.Usage);
    }

    private static Dictionary<PageTag, PageAssembler.Candidate> Candidates(IEnumerable<PageTag> tags, MaterialContext.Loaded loaded)
    {
        var names = loaded.AllFiles.Where(file => file.Id is not null).ToDictionary(file => file.Id ?? 0, file => file.Name);
        var result = new Dictionary<PageTag, PageAssembler.Candidate>();
        foreach (var tag in tags.Distinct())
        {
            var page = loaded.Pages.GetValueOrDefault(tag.FileId, []).FirstOrDefault(each => each.Number == tag.PageNumber);
            if (page is not null && names.TryGetValue(tag.FileId, out var name))
            {
                result[tag] = new PageAssembler.Candidate(page, name);
            }
        }
        return result;
    }

    /// <summary>The image of a chosen visual page. An image that is gone or broken costs the page its picture, not the whole answer.</summary>
    private EncodedImage? PageImage(PageTag tag, Page page)
    {
        if (!page.IsVisual || page.ImagePath is not { } path)
        {
            return null;
        }
        try
        {
            var data = folders.Read(path);
            var (width, height) = images.Size(data);
            return new EncodedImage(data, width, height);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or IngestionException)
        {
            DebugLog.Write($"answers: the image of page {tag} cannot be read; its text goes alone");
            return null;
        }
    }
}
