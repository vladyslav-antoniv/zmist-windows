using Zmist.Core.Export;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Export;

public class ConversationExportTests
{
    [Fact]
    public async Task TheSimpleFormatIsTheMacsByteForByte()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        Assert.Equal(GoldenFiles.Bytes("export/simple.json"), await new ConversationExport(database, MessageLabels.English).JsonAsync(id, JsonExportFormat.Simple));
    }

    [Fact]
    public async Task TheFullFormatIsTheMacsByteForByte()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        Assert.Equal(GoldenFiles.Bytes("export/full.json"), await new ConversationExport(database, MessageLabels.English).JsonAsync(id, JsonExportFormat.Full));
    }

    [Fact]
    public async Task AConversationThatIsGoneIsAnErrorNotAnEmptyFile()
    {
        var (database, _) = await ExportFixture.MakeAsync();
        await Assert.ThrowsAsync<ConversationNotFoundException>(() => new ConversationExport(database, MessageLabels.English).JsonAsync(999, JsonExportFormat.Full));
    }

    [Fact]
    public async Task ThePlainCopyHasOnlyWhatWasSaid()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        var messages = await new DatabaseConversationStore(database).MessagesAsync(id);
        Assert.Equal("[09:31] Викладач: А скільки він пропрацює?\n[09:31] Me: Хвилинку.",
            ConversationText.Plain(messages, "Викладач", includeAnswers: false, MessageLabels.English, TimeZoneInfo.Utc));
    }

    [Fact]
    public async Task TheCopyWithAnswersAddsTypedQuestionsAndAnswersInTimeOrder()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        var messages = await new DatabaseConversationStore(database).MessagesAsync(id);
        var lines = ConversationText.Plain(messages, "Викладач", includeAnswers: true, MessageLabels.English, TimeZoneInfo.Utc).Split('\n');
        Assert.Equal(["[09:31] Викладач: А скільки він пропрацює?", "[09:31] Me: Хвилинку.", "[09:31] Typed question: Яка напруга?", "[09:31] Quick answer: Близько чотирьох місяців."], lines);
    }
}
