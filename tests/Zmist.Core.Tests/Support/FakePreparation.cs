using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.SearchIndex;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Text;

namespace Zmist.Core.Tests.Support;

/// <summary>Haiku's paid steps, answered locally and counted.</summary>
public sealed class FakePreparation : IPageDescriber, IMapWriter, ITokenCounter
{
    private int _descriptions;
    private int _maps;

    public int DescribeCalls => Volatile.Read(ref _descriptions);
    public int MapCalls => Volatile.Read(ref _maps);

    public Task<string> DescribeAsync(ExtractedPage page, EncodedImage image, bool isScan, long fileId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _descriptions);
        return Task.FromResult(isScan ? $"Скан сторінки {page.Number}: текст." : $"Схема на сторінці {page.Number}: блоки й стрілки.");
    }

    public Task<FileMap> WriteMapAsync(string fileName, IReadOnlyList<Page> pages, long fileId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _maps);
        return Task.FromResult(new FileMap
        {
            FileId = fileId, FileLine = $"{fileName}, {pages.Count} pages", SectionLines = $"p. 1–{pages.Count} · усе",
            PageLines = string.Join("\n", pages.Select(page => $"p. {page.Number} · сторінка {page.Number}")),
        });
    }

    /// <summary>Four characters a token: deterministic, so weights are predictable.</summary>
    public Task<int> CountTokensAsync(ClaudeRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(request.AllBlocks.OfType<ContentBlock.Text>().Sum(text => Graphemes.Count(text.Value) / 4));
}

public sealed class Declining : IPreparationApproval
{
    public Task<bool> ApproveAsync(string fileName, Money estimatedCost) => Task.FromResult(false);
}

public sealed record PipelineSetup(IngestionPipeline Pipeline, AppDatabase Database, FakePreparation Fake, MaterialFolders Folders);

public static class PipelineHarness
{
    public static PipelineSetup Make(IPreparationApproval? approval = null)
    {
        var database = AppDatabase.InMemory();
        var folders = new MaterialFolders(FixtureFactory.Folder());
        var fake = new FakePreparation();
        var pipeline = new IngestionPipeline(new IngestionPipeline.Dependencies(database, folders, fake, fake, fake, new HashingEmbedder(), new FakeImageCodec(), new RasterPdfRenderer())
        {
            Approval = approval ?? new AlwaysApprove(),
        });
        return new PipelineSetup(pipeline, database, fake, folders);
    }

    public static async Task<long> SpaceAsync(AppDatabase database) =>
        (await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "Навчання", Icon = SpaceIcon.Book })).Id!.Value;

    public static long Added(AddOutcome outcome) => outcome is AddOutcome.Added added ? added.FileId : throw new InvalidOperationException($"not added: {outcome}");
}
