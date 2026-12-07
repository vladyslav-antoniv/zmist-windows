using System.Globalization;
using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Text;

namespace Zmist.Core.FileIngestion;

/// <summary>Descriptions and maps, the two paid steps of 1.0 spec §3.3. Each request is written to <c>usage_log</c> against its file.</summary>
public sealed class HaikuPreparation(IAnswerProvider provider, IUsageRecorder usage) : IPageDescriber, IMapWriter
{
    public Task<string> DescribeAsync(ExtractedPage page, EncodedImage image, bool isScan, long fileId, CancellationToken cancellationToken = default)
    {
        var task = isScan ? PreparationPrompts.Transcribe : PreparationPrompts.Describe;
        var request = new ClaudeRequest(RequestPurpose.PageDescription, ClaudeModel.Haiku, Budgets.DescriptionMaxTokens, [],
        [
            new ClaudeMessage(MessageRole.User,
            [
                image.Block,
                new ContentBlock.Text(page.Text.Length == 0 ? task : task + "\n\nText found on the page:\n" + page.Text),
            ]),
        ]);
        return RunAsync(request, fileId, cancellationToken);
    }

    public async Task<FileMap> WriteMapAsync(string fileName, IReadOnlyList<Page> pages, long fileId, CancellationToken cancellationToken = default)
    {
        var fileLine = "";
        var sections = new List<string>();
        var pageLines = new List<string>();
        foreach (var part in MapParts.Split(pages))
        {
            var body = string.Join("\n\n", part.Select(page =>
                string.Create(CultureInfo.InvariantCulture, $"⟦p. {page.Number}⟧") + (page.Section.Length == 0 ? "" : $" [{page.Section}]") + "\n" + page.Text + "\n" + (page.Description ?? "")));
            var request = new ClaudeRequest(RequestPurpose.FileMap, ClaudeModel.Haiku, Budgets.MapMaxTokens(part.Count), [new ContentBlock.Text(PreparationPrompts.Map)],
                [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text(string.Create(CultureInfo.InvariantCulture, $"File: {fileName}, {pages.Count} pages.\n\n") + body)])]);
            var parsed = MapParts.Parse(await RunAsync(request, fileId, cancellationToken));
            if (fileLine.Length == 0)
            {
                fileLine = parsed.File;
            }
            sections.AddRange(parsed.Sections);
            pageLines.AddRange(parsed.Pages);
        }
        return new FileMap { FileId = fileId, FileLine = fileLine, SectionLines = string.Join("\n", sections), PageLines = string.Join("\n", pageLines) };
    }

    private async Task<string> RunAsync(ClaudeRequest request, long fileId, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var result = await BackgroundRequest.CollectAsync(request, provider, cancellationToken);
        await usage.RecordUsageAsync(UsageModels.Entry(request.Purpose.UsageStep(), request.Model, result.Usage, started,
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds, fileId: fileId), CancellationToken.None);
        return result.Text.Trim();
    }
}

public static class MapParts
{
    /// <summary>Parts of at most <see cref="Budgets.MapPartMaxTokens"/>, by counted page weights.</summary>
    public static List<List<Page>> Split(IEnumerable<Page> pages)
    {
        var parts = new List<List<Page>>();
        var current = new List<Page>();
        var size = 0;
        foreach (var page in pages)
        {
            var weight = page.WeightTokens ?? Graphemes.Count(page.Text) / Budgets.ConservativeCharactersPerToken;
            if (size + weight > Budgets.MapPartMaxTokens && current.Count > 0)
            {
                parts.Add(current);
                current = [];
                size = 0;
            }
            current.Add(page);
            size += weight;
        }
        if (current.Count > 0)
        {
            parts.Add(current);
        }
        return parts;
    }

    /// <summary><c>FILE: …</c>, <c>SECTION: p. 10–15 · …</c>, <c>PAGE: p. 13 · …</c>; other lines are ignored.</summary>
    public static (string File, List<string> Sections, List<string> Pages) Parse(string text)
    {
        var file = "";
        var sections = new List<string>();
        var pages = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = TextSplitter.TrimSpaces(line);
            if (trimmed.StartsWith("FILE:", StringComparison.Ordinal))
            {
                file = TextSplitter.TrimSpaces(trimmed[5..]);
            }
            else if (trimmed.StartsWith("SECTION:", StringComparison.Ordinal))
            {
                sections.Add(TextSplitter.TrimSpaces(trimmed[8..]));
            }
            else if (trimmed.StartsWith("PAGE:", StringComparison.Ordinal))
            {
                pages.Add(TextSplitter.TrimSpaces(trimmed[5..]));
            }
        }
        return (file, sections, pages);
    }
}

/// <summary>What preparation will cost before it is paid (1.0 spec §3.3).</summary>
public static class PreparationEstimate
{
    public static Money Descriptions(int count) => Pricing.PriceOf(
        new TokenUsage(InputTokens: Budgets.DescriptionEstimateInputTokens * count, OutputTokens: Budgets.DescriptionEstimateOutputTokens * count), ClaudeModel.Haiku);

    public static Money Map(int characters) => Pricing.PriceOf(new TokenUsage(InputTokens: characters / Budgets.ConservativeCharactersPerToken), ClaudeModel.Haiku);
}
