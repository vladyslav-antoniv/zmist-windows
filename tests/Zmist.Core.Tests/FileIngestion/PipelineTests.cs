using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.SearchIndex;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Tests.Support;
using Zmist.Core.Text;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.FileIngestion;

public class PipelineTests
{
    private static string PdfWithADiagram(string folder) => FixtureFactory.Pdf(
    [
        new(FixtureFactory.EnglishProse(1, 6)),
        new(FixtureFactory.EnglishProse(2, 2), FixtureFactory.Drawing.Diagram),
        new("", FixtureFactory.Drawing.Photo),
    ], folder);

    private static Task<T> ReadAsync<T>(AppDatabase database, Func<Microsoft.Data.Sqlite.SqliteConnection, T> read) => database.ReadAsync(read);

    private static long Count(Microsoft.Data.Sqlite.SqliteConnection db, string sql) => AppDatabase.Scalar<long>(db, null, sql);

    [Fact]
    public async Task APdfGoesThroughEveryStep()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(PdfWithADiagram(FixtureFactory.Folder())), new MaterialOwner.OfSpace(spaceId)));
        var repository = new MaterialRepository(s.Database);
        var file = await repository.MaterialAsync(fileId);
        var pages = await repository.PagesAsync(fileId);
        var (chunks, vectors) = await ReadAsync(s.Database, db => (Count(db, "SELECT count(*) FROM chunks"), Count(db, "SELECT count(*) FROM chunk_vectors")));
        Assert.Equal(MaterialStatus.Ready, file?.Status);
        Assert.Equal((int)IngestionStep.Embedded, file?.CompletedStep);
        Assert.Equal([false, true, true], pages.Select(page => page.IsVisual));
        Assert.StartsWith("Схема", pages[1].Description, StringComparison.Ordinal);
        Assert.StartsWith("Скан", pages[2].Description, StringComparison.Ordinal);
        Assert.Equal(pages.Sum(page => page.WeightTokens ?? 0), file?.WeightTokens);
        Assert.True(file?.WeightTokens > 0);
        Assert.True(chunks > 0 && vectors == chunks);
        Assert.NotNull(await repository.MapAsync(fileId));
        Assert.Equal(2, s.Fake.DescribeCalls);
        Assert.Equal(ReadingMode.ReadsInFull, file?.Mode);
    }

    [Fact]
    public async Task TheSameFileTwiceProcessesNothing()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var path = PdfWithADiagram(FixtureFactory.Folder());
        var id = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(path), new MaterialOwner.OfSpace(spaceId)));
        Assert.Equal(new AddOutcome.AlreadyPresent(id), await s.Pipeline.AddAsync(new MaterialSource.FromFile(path), new MaterialOwner.OfSpace(spaceId)));
        Assert.Equal(2, s.Fake.DescribeCalls);
        Assert.Equal(1, s.Fake.MapCalls);
    }

    [Fact]
    public async Task ResumingAfterARestartPaysNothingTwiceAndDuplicatesNothing()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(PdfWithADiagram(FixtureFactory.Folder())), new MaterialOwner.OfSpace(spaceId)));
        var before = await ReadAsync(s.Database, db => (Count(db, "SELECT count(*) FROM chunks"), Count(db, "SELECT count(*) FROM chunk_vectors")));
        // The app was killed after step 5 the first time.
        await s.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET status = 'processing', completed_step = $step WHERE id = $id",
            ("$step", (int)IngestionStep.VisualPagesDetected), ("$id", fileId)));
        await s.Pipeline.ResumeUnfinishedAsync();
        var after = await ReadAsync(s.Database, db => (Count(db, "SELECT count(*) FROM chunks"), Count(db, "SELECT count(*) FROM chunk_vectors")));
        Assert.Equal(before, after);
        Assert.Equal(2, s.Fake.DescribeCalls);
        Assert.Equal(1, s.Fake.MapCalls);
        Assert.Equal(MaterialStatus.Ready, (await new MaterialRepository(s.Database).MaterialAsync(fileId))?.Status);
    }

    [Fact]
    public async Task DeletingAFileRemovesTheCopyAndThePageImages()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(PdfWithADiagram(FixtureFactory.Folder())), new MaterialOwner.OfSpace(spaceId)));
        var copy = (await new MaterialRepository(s.Database).MaterialAsync(fileId))?.StoredPath ?? "";
        var images = await ReadAsync(s.Database, db => AppDatabase.Query(db, null, "SELECT image_path FROM pages WHERE image_path IS NOT NULL", row => row.GetString(0)));
        Assert.Equal(2, images.Count);
        await s.Pipeline.DeleteAsync(fileId);
        Assert.False(File.Exists(s.Folders.FullPath(copy)));
        Assert.All(images, image => Assert.False(File.Exists(s.Folders.FullPath(image))));
        Assert.Equal(0, await ReadAsync(s.Database, db => Count(db, "SELECT (SELECT count(*) FROM pages) + (SELECT count(*) FROM chunks) + (SELECT count(*) FROM maps)")));
    }

    [Fact]
    public async Task DeletingAFileKeepsTheCopyAnotherOwnerStillUses()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var pdf = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1))], FixtureFactory.Folder());
        var conversation = await new DatabaseConversationStore(s.Database).StartConversationAsync(spaceId, "", DateTimeOffset.UtcNow, recordOnly: false);
        var spaceFile = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(pdf), new MaterialOwner.OfSpace(spaceId)));
        var conversationFile = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(pdf), new MaterialOwner.OfConversation(conversation.Id!.Value)));
        var copy = (await new MaterialRepository(s.Database).MaterialAsync(spaceFile))?.StoredPath ?? "";
        await s.Pipeline.DeleteAsync(conversationFile);
        Assert.True(File.Exists(s.Folders.FullPath(copy)));
        await s.Pipeline.DeleteAsync(spaceFile);
        Assert.False(File.Exists(s.Folders.FullPath(copy)));
    }

    [Fact]
    public async Task PastedTextHasNoFileOnDisk()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Нотатки", FixtureFactory.Prose(3)), new MaterialOwner.OfSpace(spaceId)));
        var file = await new MaterialRepository(s.Database).MaterialAsync(fileId);
        Assert.Equal(MaterialFormat.PastedText, file?.Format);
        Assert.Equal("", file?.StoredPath);
        Assert.Equal(MaterialStatus.Ready, file?.Status);
        Assert.False(Directory.Exists(s.Folders.FullPath("files")) && Directory.EnumerateFiles(s.Folders.FullPath("files")).Any());
    }

    [Fact]
    public async Task ADeclinedPreparationSkipsThePaidStepsButKeepsTheTextSearchable()
    {
        var s = PipelineHarness.Make(new Declining());
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        // About 1.2 million characters: mapping it is estimated above $0.10.
        var book = string.Join("\n\n", Enumerable.Range(1, 4_000).Select(index => FixtureFactory.Prose(index, 1) + string.Concat(Enumerable.Repeat(" далі", 40))));
        Assert.True(PreparationEstimate.Map(Graphemes.Count(book)) > Budgets.PreparationConfirmAbove);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Підручник", book), new MaterialOwner.OfSpace(spaceId)));
        Assert.Equal(0, s.Fake.MapCalls);
        Assert.Single(await new PageSearch(s.Database, new HashingEmbedder()).SearchAsync("акумулятора", [fileId], 1));
    }

    [Fact]
    public async Task AnUnsupportedFileIsRefusedBeforeAnythingIsStored()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var path = FixtureFactory.Write("not a video", FixtureFactory.Folder(), "talk.mp4");
        await Assert.ThrowsAsync<IngestionException>(() => s.Pipeline.AddAsync(new MaterialSource.FromFile(path), new MaterialOwner.OfSpace(spaceId)));
        Assert.Equal(0, await ReadAsync(s.Database, db => Count(db, "SELECT count(*) FROM files")));
    }

    [Fact]
    public void APasswordProtectedPdfFailsWithAdvice()
    {
        Assert.Contains("password", IngestionPipeline.Describe(new IngestionException(IngestionFailure.PasswordProtected, "x")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListenersHearTheEndOfAFileThatFailedAtItsFirstStep()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var updates = s.Pipeline.Updates();
        var path = FixtureFactory.Write("not a pdf", FixtureFactory.Folder(), "broken.pdf");
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(path), new MaterialOwner.OfSpace(spaceId)));
        var heard = new List<IngestionProgress>();
        while (updates.TryRead(out var progress))
        {
            heard.Add(progress);
        }
        Assert.Equal(MaterialStatus.Failed, (await new MaterialRepository(s.Database).MaterialAsync(fileId))?.Status);
        Assert.Equal([new IngestionProgress(fileId, IngestionStep.Embedded)], heard);
    }
}

public class SearchIndexTests
{
    [Fact]
    public async Task AWordInAnotherUkrainianCaseIsFound()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        const string text = "# Живлення\nАкумулятор живить метеостанцію.\n\n# Корпус\nКорпус захищає плату від вологи.";
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(FixtureFactory.Write(text, FixtureFactory.Folder(), "n.md")), new MaterialOwner.OfSpace(spaceId)));
        var hits = await new PageSearch(s.Database, new HashingEmbedder()).SearchAsync("Як ви захищали плату від вологості?", [fileId], 1);
        Assert.Equal(new PageTag(fileId, 2), hits[0].Tag);
    }

    [Fact]
    public async Task SwitchedOffPagesAndOtherFilesAreNotFound()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("a", "Метеостанція на STM32."), new MaterialOwner.OfSpace(spaceId)));
        var index = new PageSearch(s.Database, new HashingEmbedder());
        Assert.Empty(await index.SearchAsync("STM32", [fileId + 100], 3));
        var repository = new MaterialRepository(s.Database);
        await repository.SetPageAsync((await repository.PagesAsync(fileId))[0].Id!.Value, enabled: false);
        Assert.Empty(await index.SearchAsync("STM32", [fileId], 3));
    }

    [Fact]
    public void PagesFoundByBothIndexesRankFirst()
    {
        Assert.Equal(3, RankFusion.Fuse([[1, 2, 3], [3, 4, 5]]).MaxBy(entry => entry.Value).Key);
    }

    [Fact]
    public void QuestionsBecomeStemmedTrigramQueries()
    {
        Assert.Equal("\"метеостанц\"", WordQuery.FtsExpression("Чому метеостанція?"));
        Assert.Null(WordQuery.FtsExpression("що це"));
    }

    [Fact]
    public async Task VectorSearchReturnsTheNearestChunk()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var near = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("a", "Структурна схема метеостанції"), new MaterialOwner.OfSpace(spaceId)));
        var far = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("b", "Кошторис на деталі й доставку"), new MaterialOwner.OfSpace(spaceId)));
        var hits = await new PageSearch(s.Database, new HashingEmbedder()).SearchAsync("схема метеостанції", [near, far], 1);
        Assert.Equal(near, hits[0].Tag.FileId);
    }

    [Fact]
    public void TheHashingEmbedderGivesEqualVectorsForEqualTextAndUnitLength()
    {
        var embedder = new HashingEmbedder();
        var first = embedder.Vector("Метеостанція на STM32");
        Assert.Equal(first, embedder.Vector("Метеостанція на STM32"));
        Assert.Equal(1.0, Math.Sqrt(first.Sum(value => (double)value * value)), 5);
        Assert.Equal(0.0, PageSearch.CosineDistance(first, first), 5);
    }
}
