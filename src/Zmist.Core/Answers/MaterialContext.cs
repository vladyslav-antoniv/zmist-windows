using Zmist.Core.Claude;
using Zmist.Core.FileIngestion;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>
/// Builds the Haiku context of 1.0 spec §4.5 from a space's and a conversation's materials: maps,
/// «reads in full» text with page tags, and visual pages as descriptions — never images in the
/// quick model's cache.
/// </summary>
public static class MaterialContext
{
    public sealed record Loaded(IReadOnlyList<Material> SpaceFiles, IReadOnlyList<Material> ConversationFiles,
        IReadOnlyDictionary<long, List<Page>> Pages, IReadOnlyDictionary<long, FileMap> Maps)
    {
        public IEnumerable<Material> AllFiles => SpaceFiles.Concat(ConversationFiles);

        public IReadOnlyList<long> SearchedFileIds => [.. AllFiles.Where(file => file.Mode == ReadingMode.Searched).Select(file => file.Id ?? 0)];

        public IReadOnlyList<long> AllFileIds => [.. AllFiles.Select(file => file.Id ?? 0)];
    }

    public static Task<Loaded> LoadAsync(AppDatabase database, long spaceId, long conversationId) => database.ReadAsync(db =>
    {
        var space = MaterialRepository.Materials(db, null, new MaterialOwner.OfSpace(spaceId));
        var conversation = MaterialRepository.Materials(db, null, new MaterialOwner.OfConversation(conversationId));
        var ids = space.Concat(conversation).Select(file => file.Id ?? 0).ToList();
        var inList = ids.Count == 0 ? "NULL" : string.Join(",", ids);
        var pages = AppDatabase.Query(db, null, $"SELECT * FROM pages WHERE file_id IN ({inList}) AND enabled = 1 ORDER BY number", RecordRows.ReadPage);
        var maps = AppDatabase.Query(db, null, $"SELECT * FROM maps WHERE file_id IN ({inList})", RecordRows.ReadMap);
        return new Loaded(
            [.. space.Where(file => file.Status != MaterialStatus.Failed)], [.. conversation.Where(file => file.Status != MaterialStatus.Failed)],
            pages.GroupBy(page => page.FileId).ToDictionary(group => group.Key, group => group.ToList()),
            maps.ToDictionary(map => map.FileId));
    });

    public static AnswerContext Context(Space space, Loaded loaded)
    {
        var mapped = loaded.AllFiles.Select(file =>
        {
            if (file.Id is not { } id || !loaded.Maps.TryGetValue(id, out var map) || map.PageLines.Length == 0)
            {
                return null;
            }
            var lines = string.Join("\n", map.PageLines.Split('\n').Select(line => $"f{id} " + line));
            return (ContentBlock)new ContentBlock.Text($"File f{id} «{file.Name}»: {map.FileLine}\n{lines}");
        }).OfType<ContentBlock>().ToList();
        var full = loaded.SpaceFiles.Where(file => file.Mode == ReadingMode.ReadsInFull && file.Status == MaterialStatus.Ready).SelectMany(file => FullText(file, loaded)).ToList();
        // A file mid-call: its raw text joins at once if it fits (1.0 spec §3.9).
        var conversation = loaded.ConversationFiles.Where(file => file.Mode == ReadingMode.ReadsInFull || file.Status == MaterialStatus.Processing)
            .SelectMany(file => FullText(file, loaded)).ToList();
        var sections = loaded.AllFiles.Select(file =>
            file.Id is { } id && loaded.Maps.TryGetValue(id, out var map) && map.SectionLines.Length > 0
                ? $"File f{id} «{file.Name}»: {map.FileLine}\n" + map.SectionLines
                : null).OfType<string>().ToList();
        return new AnswerContext(space, mapped, full, conversation, sections);
    }

    private static IEnumerable<ContentBlock> FullText(Material file, Loaded loaded)
    {
        if (file.Id is not { } id)
        {
            return [];
        }
        return loaded.Pages.GetValueOrDefault(id, []).Select(page => (ContentBlock)new ContentBlock.Text(
            $"⟦f{id}:{page.Number}⟧ «{file.Name}»\n" + IngestionPipeline.ReadableText(page), TokenWeight.Of(page.WeightTokens)));
    }
}

/// <summary>
/// Original pages for the detailed model (1.0 spec §4.3 step 3): the chosen pages, the next page
/// when the text stops mid-sentence or mid-table, up to the token ceiling.
/// </summary>
public static class PageAssembler
{
    public sealed record Candidate(Page Page, string FileName);

    public sealed record Assembled(IReadOnlyList<ContentBlock> Blocks, IReadOnlyList<PageTag> Tags);

    public static Assembled Assemble(IReadOnlyList<PageTag> order, IReadOnlyDictionary<PageTag, Candidate> pages, bool wider)
    {
        var maxPages = wider ? Costs.Budgets.WiderMaxPages : Costs.Budgets.SelectionMaxPages + Costs.Budgets.SafetyNetSearchPages + Costs.Budgets.NeighborPagesAllowance;
        var ceiling = wider ? Costs.Budgets.DetailedPagesTokenCeiling * 2 : Costs.Budgets.DetailedPagesTokenCeiling;
        var chosen = new List<PageTag>();
        var used = 0;
        bool Take(PageTag tag)
        {
            if (chosen.Contains(tag) || chosen.Count >= maxPages || !pages.TryGetValue(tag, out var candidate))
            {
                return false;
            }
            var weight = WeightOf(candidate);
            if (used + weight > ceiling && chosen.Count > 0)
            {
                return false;
            }
            chosen.Add(tag);
            used += weight;
            return true;
        }
        foreach (var tag in order)
        {
            if (Take(tag) && pages.TryGetValue(tag, out var candidate) && EndsMidway(candidate.Page.Text))
            {
                Take(tag with { PageNumber = tag.PageNumber + 1 });
            }
        }
        var blocks = chosen.Select(tag =>
        {
            var candidate = pages[tag];
            var text = IngestionPipeline.ReadableText(candidate.Page);
            return (ContentBlock)new ContentBlock.SearchResult(PageSources.Source(tag), $"{candidate.FileName}, p. {tag.PageNumber}",
                text.Length == 0 ? "(picture only)" : text, TokenWeight.Of(candidate.Page.WeightTokens));
        }).ToList();
        return new Assembled(blocks, chosen);
    }

    /// <summary>Images are read only for the pages chosen, so a visual page is weighed as its largest possible render.</summary>
    public static int WeightOf(Candidate candidate)
    {
        var text = candidate.Page.WeightTokens ?? Text.Graphemes.Count(IngestionPipeline.ReadableText(candidate.Page)) / Costs.Budgets.ConservativeCharactersPerToken;
        var image = candidate.Page.IsVisual ? Costs.Budgets.ImageLongSidePixels * Costs.Budgets.ImageLongSidePixels / Costs.Budgets.ImagePixelsPerToken : 0;
        return text + image;
    }

    /// <summary>Text that stops without a sentence end, or inside a table row.</summary>
    public static bool EndsMidway(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }
        if (trimmed.Split('\n')[^1].Contains('|', StringComparison.Ordinal))
        {
            return true;
        }
        return !".!?…»\")".Contains(trimmed[^1], StringComparison.Ordinal);
    }
}
