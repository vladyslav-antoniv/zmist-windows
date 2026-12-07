using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Answers;

public class AfterCallSummaryTests
{
    private static AnswerEnvironment Environment(AppDatabase database, FakeAnswerProvider provider, AppSettings? settings = null) =>
        new(provider, new DatabaseUsageRecorder(database), new DatabaseCostLedger(database), new InMemorySettingsStore(settings), new DatabaseConversationStore(database), database)
        {
            Zone = TimeZoneInfo.Utc,
        };

    [Fact]
    public async Task TheSummaryIsWrittenStoredAndBilledOnRequest()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        var usage = new TokenUsage(InputTokens: 1_200, OutputTokens: 40);
        var provider = new FakeAnswerProvider([new FakeAnswerProvider.Script.Answer("• Захист пройшов.", usage)]);
        var summary = await new AfterCallSummarizer(Environment(database, provider)).WriteSummaryAsync(id);
        Assert.Equal("• Захист пройшов.", summary);
        Assert.Equal([RequestPurpose.AfterCallSummary], provider.Requests.Select(request => request.Purpose));
        Assert.Equal(ClaudeModel.Haiku, provider.Requests[0].Model);
        var stored = await database.ReadAsync(db => AppDatabase.Scalar<string>(db, null, "SELECT after_call_summary FROM conversations WHERE id = $id", ("$id", id)));
        var prices = await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM usage_log WHERE step = 'after_call_summary'", RecordRows.ReadUsage));
        Assert.Equal("• Захист пройшов.", stored);
        Assert.Equal([Pricing.PriceOf(usage, ClaudeModel.Haiku)], prices.Select(entry => entry.Price));
    }

    [Fact]
    public async Task OverTheDailyLimitTheSummaryIsNotSent()
    {
        var (database, id) = await ExportFixture.MakeAsync();
        await new DatabaseUsageRecorder(database).RecordUsageAsync(UsageEntry.Create(UsageStep.DetailedAnswer, "claude-sonnet-5-5", DateTimeOffset.UtcNow, 1, Money.FromDollars(50), conversationId: id));
        var provider = new FakeAnswerProvider([new FakeAnswerProvider.Script.Answer("x", new TokenUsage(OutputTokens: 1))]);
        await Assert.ThrowsAsync<AfterCallSummaryException>(() => new AfterCallSummarizer(Environment(database, provider)).WriteSummaryAsync(id));
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task ASilentCallHasNothingToSummarize()
    {
        using var database = AppDatabase.InMemory();
        var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "s", Icon = SpaceIcon.Book });
        var conversation = await new DatabaseConversationStore(database).StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
        var provider = new FakeAnswerProvider([]);
        await Assert.ThrowsAsync<AfterCallSummaryException>(() => new AfterCallSummarizer(Environment(database, provider)).WriteSummaryAsync(conversation.Id!.Value));
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public void ALongCallSendsItsNewestPartAndTheRollingSummaryForTheRest()
    {
        var start = DateTimeOffset.UnixEpoch;
        var messages = Enumerable.Range(0, 10).Select(index => new StoredMessage
        {
            ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = new string('я', 100), StartedAt = start.AddSeconds(index), EndedAt = start.AddSeconds(index),
        }).ToList();
        var kept = AfterCallSummarizer.NewestPart(messages, 350);
        Assert.Equal(messages.TakeLast(3).Select(message => message.StartedAt), kept.Select(message => message.StartedAt));
    }
}
