using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Tests.Spaces;

public class SpaceStoreTests
{
    [Fact]
    public async Task SummariesCountFilesAndConversationsPerSpace()
    {
        using var database = AppDatabase.InMemory();
        var store = new DatabaseSpaceStore(database);
        var study = await store.InsertSpaceAsync(new Space { Name = "Study", Icon = SpaceIcon.Book });
        await store.InsertSpaceAsync(new Space { Name = "Work", Icon = SpaceIcon.Briefcase });
        await database.WriteAsync((db, tx) =>
        {
            RecordRows.Insert(db, tx, new Conversation { SpaceId = study.Id!.Value });
            RecordRows.Insert(db, tx, Material.Create(new MaterialOwner.OfSpace(study.Id.Value), "a.pdf", MaterialFormat.Pdf, "h", 1, "p"));
        });
        var summaries = await store.SpaceSummariesAsync();
        Assert.Equal(["Study", "Work"], summaries.Select(summary => summary.Space.Name));
        Assert.Equal(1, summaries[0].FileCount);
        Assert.Equal(1, summaries[0].ConversationCount);
        Assert.Equal(0, summaries[1].FileCount);
    }

    [Fact]
    public async Task ASpaceWithABlankNameIsRefused()
    {
        using var database = AppDatabase.InMemory();
        var error = await Assert.ThrowsAsync<SpaceValidationException>(() => new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "  ", Icon = SpaceIcon.Star }));
        Assert.Equal("name", error.Field);
    }

    [Fact]
    public async Task ADescriptionOverTheLimitIsRefused()
    {
        using var database = AppDatabase.InMemory();
        var error = await Assert.ThrowsAsync<SpaceValidationException>(() => new DatabaseSpaceStore(database).InsertSpaceAsync(
            new Space { Name = "x", Icon = SpaceIcon.Star, Description = new string('я', Budgets.SpaceTextMaxCharacters + 1) }));
        Assert.Equal(("description", Budgets.SpaceTextMaxCharacters), (error.Field, error.Limit!.Value));
    }

    [Fact]
    public async Task ANewSpaceAnswersInDetailWithSonnet()
    {
        using var database = AppDatabase.InMemory();
        var store = new DatabaseSpaceStore(database);
        var space = await store.InsertSpaceAsync(new Space { Name = "x", Icon = SpaceIcon.Star });
        Assert.Equal(DetailedModel.Sonnet, (await store.SpaceAsync(space.Id!.Value))!.DetailedModel);
    }

    [Fact]
    public async Task TheOtherSideNameIsSavedWithTheSpace()
    {
        using var database = AppDatabase.InMemory();
        var store = new DatabaseSpaceStore(database);
        var space = await store.InsertSpaceAsync(new Space { Name = "x", Icon = SpaceIcon.Star, OtherSideName = "Викладач" });
        Assert.Equal("Викладач", (await store.SpaceAsync(space.Id!.Value))!.OtherSideLabel("Them"));
    }

    [Fact]
    public void ABlankOtherSideNameFallsBackToTheDefault()
    {
        Assert.Equal("Them", new Space { Name = "x", Icon = SpaceIcon.Star, OtherSideName = "  " }.OtherSideLabel("Them"));
    }

    [Fact]
    public async Task AnOtherSideNameOverTheLimitIsRefused()
    {
        using var database = AppDatabase.InMemory();
        var error = await Assert.ThrowsAsync<SpaceValidationException>(() => new DatabaseSpaceStore(database).InsertSpaceAsync(
            new Space { Name = "x", Icon = SpaceIcon.Star, OtherSideName = new string('я', Budgets.OtherSideNameMaxCharacters + 1) }));
        Assert.Equal("otherSideName", error.Field);
    }

    [Fact]
    public async Task DeletingASpaceDeletesItsConversations()
    {
        using var database = AppDatabase.InMemory();
        var store = new DatabaseSpaceStore(database);
        var space = await store.InsertSpaceAsync(new Space { Name = "x", Icon = SpaceIcon.Star });
        await database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, new Conversation { SpaceId = space.Id!.Value }));
        await store.DeleteSpaceAsync(space.Id!.Value);
        Assert.Equal(0, await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT count(*) FROM conversations")));
    }

    [Fact]
    public async Task AnUpdatedSpaceKeepsItsNewValues()
    {
        using var database = AppDatabase.InMemory();
        var store = new DatabaseSpaceStore(database);
        var space = await store.InsertSpaceAsync(new Space { Name = "x", Icon = SpaceIcon.Star });
        await store.UpdateSpaceAsync(space with { Name = "y", DetailedModel = DetailedModel.Opus, WorkTools = true });
        var read = await store.SpaceAsync(space.Id!.Value);
        Assert.Equal(("y", DetailedModel.Opus, true), (read!.Name, read.DetailedModel, read.WorkTools));
    }
}
