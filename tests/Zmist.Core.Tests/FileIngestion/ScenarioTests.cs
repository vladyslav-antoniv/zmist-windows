using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.SearchIndex;
using Zmist.Core.Spaces;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.FileIngestion;

/// <summary>Every upload scenario of the plan, generated in code, with the weight class and mode 1.0 spec §3.5 promises for it.</summary>
public class ScenarioTests
{
    public static TheoryData<string> Scenarios => ["small PDF", "40 slides", "150 pages", "1,200 pages", "photos only", "a scan", "text files", "a spreadsheet over 2,000 rows", "pasted text"];

    private static (List<MaterialSource> Sources, FileModePlanner.WeightClass Class, ReadingMode Mode) Scenario(string name, string folder) => name switch
    {
        "small PDF" => ([new MaterialSource.FromFile(FixtureFactory.Pdf([.. Enumerable.Range(1, 5).Select(page => new FixtureFactory.PdfPageSpec(FixtureFactory.EnglishProse(page)))], folder))],
            FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "40 slides" => ([new MaterialSource.FromFile(FixtureFactory.Pptx([.. Enumerable.Range(1, 40).Select(slide => ($"Слайд {slide}: STM32, BME280, ESP32", "", slide % 10 == 0))], folder))],
            FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "150 pages" => ([new MaterialSource.FromFile(FixtureFactory.Pdf([.. Enumerable.Range(1, 150).Select(page => new FixtureFactory.PdfPageSpec(FixtureFactory.EnglishProse(page, 4)))], folder))],
            FileModePlanner.WeightClass.Medium, ReadingMode.ReadsInFull),
        "1,200 pages" => ([new MaterialSource.FromFile(FixtureFactory.Pdf([.. Enumerable.Range(1, 1_200).Select(page => new FixtureFactory.PdfPageSpec(FixtureFactory.EnglishProse(page, 3)))], folder, "textbook.pdf"))],
            FileModePlanner.WeightClass.Heavy, ReadingMode.Searched),
        "photos only" => ([new MaterialSource.FromFile(WriteBytes(FixtureFactory.Image(), folder, "board.jpg"))], FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "a scan" => ([new MaterialSource.FromFile(FixtureFactory.Pdf([.. Enumerable.Range(1, 3).Select(_ => new FixtureFactory.PdfPageSpec("", FixtureFactory.Drawing.Photo))], folder, "scan.pdf"))],
            FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "text files" => ([new MaterialSource.FromFile(FixtureFactory.Write(FixtureFactory.Prose(1, 20), folder, "notes.md"))], FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "a spreadsheet over 2,000 rows" => ([new MaterialSource.FromFile(XlsxFixture.Xlsx([XlsxFixture.Readings("Заміри", 2_999)], folder))], FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        "pasted text" => ([new MaterialSource.PastedText("Вимоги", FixtureFactory.Prose(7, 10))], FileModePlanner.WeightClass.Light, ReadingMode.ReadsInFull),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static string WriteBytes(byte[] data, string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task EachScenarioGetsItsWeightClassAndMode(string name)
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var (sources, weightClass, mode) = Scenario(name, FixtureFactory.Folder());
        foreach (var source in sources)
        {
            await s.Pipeline.AddAsync(source, new MaterialOwner.OfSpace(spaceId));
        }
        var file = (await new MaterialRepository(s.Database).MaterialsAsync(new MaterialOwner.OfSpace(spaceId)))[0];
        Assert.True(file.Status == MaterialStatus.Ready, file.Failure);
        var weight = file.WeightTokens ?? throw new InvalidOperationException("not counted");
        Assert.True(FileModePlanner.WeightClassOf(weight) == weightClass, $"weight {weight}");
        Assert.Equal(mode, file.Mode);
    }

    [Fact]
    public async Task AFileMidCallJoinsTheConversationAndIsSearchedWhenTheSpaceLeftNoRoom()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var folder = FixtureFactory.Folder();
        await s.Pipeline.AddAsync(new MaterialSource.FromFile(FixtureFactory.Pdf([.. Enumerable.Range(1, 150).Select(page => new FixtureFactory.PdfPageSpec(FixtureFactory.EnglishProse(page, 6)))], folder)),
            new MaterialOwner.OfSpace(spaceId));
        var repository = new MaterialRepository(s.Database);
        var spaceBefore = await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId));
        var conversation = await new DatabaseConversationStore(s.Database).StartConversationAsync(spaceId, "", DateTimeOffset.UtcNow, recordOnly: false);
        var slides = FixtureFactory.Pdf([.. Enumerable.Range(1, 60).Select(page => new FixtureFactory.PdfPageSpec(FixtureFactory.EnglishProse(page, 8)))], folder, "mid-call.pdf");
        await s.Pipeline.AddAsync(new MaterialSource.FromFile(slides), new MaterialOwner.OfConversation(conversation.Id!.Value));
        var midCall = (await repository.MaterialsAsync(new MaterialOwner.OfConversation(conversation.Id!.Value)))[0];
        var left = Budgets.ReadsInFullTokens - (spaceBefore[0].WeightTokens ?? 0);
        Assert.Equal(ReadingMode.ReadsInFull, spaceBefore[0].Mode);
        Assert.True((midCall.WeightTokens ?? 0) > left, $"mid-call {midCall.WeightTokens}, left {left}");
        Assert.Equal(ReadingMode.Searched, midCall.Mode);
        Assert.Equal(spaceBefore.Select(file => file.Mode), (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId))).Select(file => file.Mode));
    }

    [Fact]
    public async Task ATableKeepsItsRowCountSoACutCanBeShown()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var folder = FixtureFactory.Folder();
        await s.Pipeline.AddAsync(new MaterialSource.FromFile(XlsxFixture.Xlsx([XlsxFixture.Readings("Заміри", 2_999)], folder)), new MaterialOwner.OfSpace(spaceId));
        var csv = "id,значення\n" + string.Join("\n", Enumerable.Range(1, 9).Select(index => $"{index},{index * 3}"));
        await s.Pipeline.AddAsync(new MaterialSource.FromFile(FixtureFactory.Write(csv, folder, "small.csv")), new MaterialOwner.OfSpace(spaceId));
        await s.Pipeline.AddAsync(new MaterialSource.FromFile(FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1))], folder)), new MaterialOwner.OfSpace(spaceId));
        var files = await new MaterialRepository(s.Database).MaterialsAsync(new MaterialOwner.OfSpace(spaceId));
        Assert.Equal([3_000, 10, null], files.Select(file => file.TableRowCount));
        Assert.Equal([true, false, false], files.Select(file => file.IsTableCut));
    }

    [Fact]
    public void ASwitchThatDoesNotFitIsRefusedWithTheAmountToFree()
    {
        FileModePlanner.Candidate[] candidates = [new(1, 50_000, null), new(2, 30_000, null)];
        Assert.Equal(new Dictionary<long, ReadingMode> { [1] = ReadingMode.ReadsInFull, [2] = ReadingMode.Searched }, FileModePlanner.Plan(candidates, Budgets.ReadsInFullTokens));
        Assert.Equal(new FileModePlanner.SwitchCheck.Refused(10_000), FileModePlanner.CheckSwitchToFull(2, candidates, Budgets.ReadsInFullTokens));
    }

    [Fact]
    public void TheUsersSwitchWinsOverTheOrderAdded()
    {
        FileModePlanner.Candidate[] candidates = [new(1, 50_000, null), new(2, 30_000, ReadingMode.ReadsInFull)];
        Assert.Equal(new Dictionary<long, ReadingMode> { [1] = ReadingMode.Searched, [2] = ReadingMode.ReadsInFull }, FileModePlanner.Plan(candidates, Budgets.ReadsInFullTokens));
    }

    [Fact]
    public async Task ASwitchedOffPageLeavesTheBudget()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("a", FixtureFactory.Prose(1, 30)), new MaterialOwner.OfSpace(spaceId)));
        var repository = new MaterialRepository(s.Database);
        var before = (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId)))[0].WeightTokens ?? 0;
        var first = (await repository.PagesAsync(fileId))[0];
        await repository.SetPageAsync(first.Id!.Value, enabled: false);
        Assert.Equal(before - (first.WeightTokens ?? 0), (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId)))[0].WeightTokens);
    }

    [Fact]
    public async Task AFixedDescriptionIsReweighedAndSearchable()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var pdf = FixtureFactory.Pdf([new("", FixtureFactory.Drawing.Photo)], FixtureFactory.Folder());
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.FromFile(pdf), new MaterialOwner.OfSpace(spaceId)));
        var repository = new MaterialRepository(s.Database);
        var page = (await repository.PagesAsync(fileId))[0];
        var longer = string.Concat(Enumerable.Repeat("Структурна схема: BME280 → STM32 → ESP32. ", 20));
        await s.Pipeline.UpdateDescriptionAsync(page.Id!.Value, longer);
        var after = (await repository.PagesAsync(fileId))[0];
        Assert.Equal(longer, after.Description);
        Assert.True((after.WeightTokens ?? 0) > (page.WeightTokens ?? 0));
        Assert.Equal(after.WeightTokens, (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId)))[0].WeightTokens);
        Assert.Single(await new PageSearch(s.Database, new HashingEmbedder()).SearchAsync("ESP32", [fileId], 1));
        await s.Pipeline.RedescribeAsync(page.Id!.Value);
        Assert.Equal(2, s.Fake.DescribeCalls);
    }

    [Fact]
    public async Task AConversationFileJoinsItsSpaceAndTheModesAreReplanned()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var conversation = await new DatabaseConversationStore(s.Database).StartConversationAsync(spaceId, "", DateTimeOffset.UtcNow, recordOnly: false);
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(new MaterialSource.PastedText("Вимоги", FixtureFactory.Prose(1)), new MaterialOwner.OfConversation(conversation.Id!.Value)));
        var repository = new MaterialRepository(s.Database);
        Assert.Equal(MoveToSpaceOutcome.Moved, await repository.MoveToSpaceAsync(fileId));
        Assert.Equal([fileId], (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId))).Select(file => file.Id!.Value));
        Assert.Empty(await repository.MaterialsAsync(new MaterialOwner.OfConversation(conversation.Id!.Value)));
        Assert.NotEmpty(await repository.PagesAsync(fileId));
        Assert.Equal(ReadingMode.ReadsInFull, (await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId)))[0].Mode);
    }

    [Fact]
    public async Task AFileAlreadyInTheSpaceIsNotAddedTwice()
    {
        var s = PipelineHarness.Make();
        var spaceId = await PipelineHarness.SpaceAsync(s.Database);
        var conversation = await new DatabaseConversationStore(s.Database).StartConversationAsync(spaceId, "", DateTimeOffset.UtcNow, recordOnly: false);
        var text = new MaterialSource.PastedText("Вимоги", FixtureFactory.Prose(1));
        await s.Pipeline.AddAsync(text, new MaterialOwner.OfSpace(spaceId));
        var fileId = PipelineHarness.Added(await s.Pipeline.AddAsync(text, new MaterialOwner.OfConversation(conversation.Id!.Value)));
        var repository = new MaterialRepository(s.Database);
        Assert.Equal(MoveToSpaceOutcome.AlreadyInSpace, await repository.MoveToSpaceAsync(fileId));
        Assert.Single(await repository.MaterialsAsync(new MaterialOwner.OfSpace(spaceId)));
        Assert.Single(await repository.MaterialsAsync(new MaterialOwner.OfConversation(conversation.Id!.Value)));
    }
}
