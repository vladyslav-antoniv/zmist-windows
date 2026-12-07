using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using Zmist.Core.Transcript;
using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Transcript;

internal static class Words
{
    public static SpeechToken Word(string text, int startMs, int endMs, bool final = true) =>
        new(text, TimeSpan.FromMilliseconds(startMs), TimeSpan.FromMilliseconds(endMs), final);

    public static List<UtteranceAssembler.Output> Stored(IEnumerable<UtteranceAssembler.Output> outputs) =>
        [.. outputs.Where(output => output is not UtteranceAssembler.Output.Live)];

    public static SpeechEvent Tokens(SpeechToken[] final, SpeechToken[]? provisional = null) => new SpeechEvent.Tokens(final, provisional ?? []);

    public static async Task<long> NewConversationAsync(AppDatabase database, DateTimeOffset start) =>
        await database.WriteAsync((db, tx) =>
        {
            var space = RecordRows.Insert(db, tx, new Space { Name = "s", Icon = SpaceIcon.Book });
            return RecordRows.Insert(db, tx, new Conversation { SpaceId = space.Id!.Value, StartedAt = start }).Id!.Value;
        });
}

public class UtteranceAssemblerTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void ProvisionalWordsAreShownButNeverStored()
    {
        var assembler = new UtteranceAssembler(Start);
        var outputs = assembler.Handle(Words.Tokens([Words.Word("А", 0, 100)], [Words.Word(" скільки", 120, 300, final: false)]), Speaker.Them);
        Assert.Equal([new UtteranceAssembler.Output.Live(new LiveUtterance(Speaker.Them, "А скільки", Start), Speaker.Them)], outputs);
        var closed = assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them);
        Assert.Equal([new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Them, "А", TimeSpan.Zero, TimeSpan.FromMilliseconds(100)))], Words.Stored(closed));
    }

    [Fact]
    public void SameChannelNeighborsWithinTheGapMerge()
    {
        var assembler = new UtteranceAssembler(Start);
        assembler.Handle(Words.Tokens([Words.Word("Перше", 0, 500)]), Speaker.Them);
        assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them);
        var gapMs = (int)Budgets.UtteranceMergeGap.TotalMilliseconds;
        assembler.Handle(Words.Tokens([Words.Word("друге", 500 + gapMs, 900 + gapMs)]), Speaker.Them);
        var outputs = Words.Stored(assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them));
        Assert.Equal([new UtteranceAssembler.Output.ExtendLast(new FinalUtterance(Speaker.Them, "Перше друге", TimeSpan.Zero, TimeSpan.FromMilliseconds(900 + gapMs)))], outputs);
    }

    [Fact]
    public void NeighborsFurtherApartThanTheGapStaySeparate()
    {
        var assembler = new UtteranceAssembler(Start);
        assembler.Handle(Words.Tokens([Words.Word("Перше", 0, 500)]), Speaker.Them);
        assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them);
        var late = 501 + (int)Budgets.UtteranceMergeGap.TotalMilliseconds;
        assembler.Handle(Words.Tokens([Words.Word("друге", late, late + 300)]), Speaker.Them);
        var outputs = Words.Stored(assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them));
        Assert.IsType<UtteranceAssembler.Output.Insert>(outputs[0]);
    }

    [Fact]
    public void TheOtherSideInBetweenPreventsAMerge()
    {
        var assembler = new UtteranceAssembler(Start);
        assembler.Handle(Words.Tokens([Words.Word("Питання", 0, 500)]), Speaker.Them);
        assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them);
        assembler.Handle(Words.Tokens([Words.Word("Так", 600, 700)]), Speaker.Me);
        assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Me);
        assembler.Handle(Words.Tokens([Words.Word("а ще", 800, 900)]), Speaker.Them);
        var outputs = Words.Stored(assembler.Handle(SpeechEvent.UtteranceEnded.Instance, Speaker.Them));
        Assert.Equal([new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Them, "а ще", TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(900)))], outputs);
    }

    [Fact]
    public void ClosingAllStoresFinalWordsAndDropsGuesses()
    {
        var assembler = new UtteranceAssembler(Start);
        assembler.Handle(Words.Tokens([Words.Word("Останнє", 0, 400)], [Words.Word(" може", 450, 600, final: false)]), Speaker.Me);
        Assert.Equal([new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Me, "Останнє", TimeSpan.Zero, TimeSpan.FromMilliseconds(400)))], Words.Stored(assembler.CloseAll()));
    }
}

public class TranscriptRecorderTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public async Task ACrashMidStreamLosesOnlyTheOpenUtterance()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var path = Path.Combine(folder, "zmist.sqlite");
        try
        {
            long conversationId;
            using (var database = AppDatabase.OnDisk(path))
            {
                conversationId = await Words.NewConversationAsync(database, Start);
                var recorder = new TranscriptRecorder(new DatabaseUtteranceStore(database), conversationId, Start, _ => { });
                var assembler = new UtteranceAssembler(Start);
                (SpeechEvent Event, Speaker Channel)[] script =
                [
                    (Words.Tokens([Words.Word("Перше питання", 0, 900)]), Speaker.Them),
                    (SpeechEvent.UtteranceEnded.Instance, Speaker.Them),
                    (Words.Tokens([Words.Word("Відповідь", 5_000, 6_000)]), Speaker.Me),
                    (SpeechEvent.UtteranceEnded.Instance, Speaker.Me),
                    (Words.Tokens([Words.Word("Відкрите", 9_000, 9_500)], [Words.Word(" речення", 9_600, 9_900, final: false)]), Speaker.Them),
                ];
                foreach (var (speechEvent, channel) in script)
                {
                    foreach (var output in assembler.Handle(speechEvent, channel))
                    {
                        await recorder.RecordAsync(output);
                    }
                }
                // The process dies here: no CloseAll, no finish.
            }
            using var reopened = AppDatabase.OnDisk(path);
            var texts = await reopened.ReadAsync(db => AppDatabase.Query(db, null,
                "SELECT text FROM messages WHERE conversation_id = $id ORDER BY started_at", row => row.GetString(0), ("$id", conversationId)));
            Assert.Equal(["Перше питання", "Відповідь"], texts);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AMergedNeighborUpdatesTheStoredRow()
    {
        using var database = AppDatabase.InMemory();
        var conversationId = await Words.NewConversationAsync(database, Start);
        var recorder = new TranscriptRecorder(new DatabaseUtteranceStore(database), conversationId, Start, _ => { });
        await recorder.RecordAsync(new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Them, "Перше", TimeSpan.Zero, TimeSpan.FromSeconds(1))));
        await recorder.RecordAsync(new UtteranceAssembler.Output.ExtendLast(new FinalUtterance(Speaker.Them, "Перше друге", TimeSpan.Zero, TimeSpan.FromSeconds(2))));
        var rows = await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM messages", RecordRows.ReadMessage));
        Assert.Equal(["Перше друге"], rows.Select(row => row.Text));
        Assert.Equal(Start.AddSeconds(2), rows[0].EndedAt);
    }

    private sealed class FlakyStore : IUtteranceStore
    {
        public EventLog<string> Written { get; } = new();

        public Task<long> InsertUtteranceAsync(StoredMessage message, CancellationToken cancellationToken = default)
        {
            if (message.Text == "boom")
            {
                throw new InvalidOperationException("disk full");
            }
            Written.Append(message.Text);
            return Task.FromResult(1L);
        }

        public Task ExtendUtteranceAsync(long id, string text, DateTimeOffset endedAt, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task AFailedWriteIsReportedAndTheNextOneStillHappens()
    {
        var store = new FlakyStore();
        var reported = new EventLog<string>();
        var recorder = new TranscriptRecorder(store, 1, DateTimeOffset.UtcNow, error => reported.Append(error.Message));
        await recorder.RecordAsync(new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Me, "boom", TimeSpan.Zero, TimeSpan.FromSeconds(1))));
        await recorder.RecordAsync(new UtteranceAssembler.Output.Insert(new FinalUtterance(Speaker.Me, "ok", TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6))));
        Assert.Single(reported.All);
        Assert.Equal(["ok"], store.Written.All);
    }
}

public class RollingSummaryTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static StoredMessage Utterance(double endingAfterSeconds) => new()
    {
        ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = ((int)endingAfterSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
        StartedAt = Start.AddSeconds(endingAfterSeconds - 1), EndedAt = Start.AddSeconds(endingAfterSeconds),
    };

    [Fact]
    public void DueEveryTenMinutesNotOnEveryUtterance()
    {
        var interval = Budgets.RollingSummaryInterval;
        Assert.False(RollingSummarySchedule.IsDue(Start + interval - TimeSpan.FromSeconds(1), null, Start));
        Assert.True(RollingSummarySchedule.IsDue(Start + interval, null, Start));
        Assert.False(RollingSummarySchedule.IsDue(Start + interval + TimeSpan.FromSeconds(60), Start + interval, Start));
    }

    [Fact]
    public void OnlyWhatLeftTheVerbatimWindowAndWasNotFoldedBeforeIsFolded()
    {
        var now = Start.AddMinutes(20);
        StoredMessage[] utterances = [Utterance(60), Utterance(9 * 60), Utterance(12 * 60), Utterance(18 * 60)];
        var fold = RollingSummarySchedule.UtterancesToFold(utterances, Start.AddMinutes(10), now);
        Assert.Equal(["720"], fold.Select(message => message.Text));
    }

    private sealed class EchoWriter : ISummaryWriter
    {
        public Task<string> WriteSummaryAsync(string previous, IReadOnlyList<StoredMessage> utterances, CancellationToken cancellationToken = default) =>
            Task.FromResult(previous + string.Join(",", utterances.Select(utterance => utterance.Text)));
    }

    [Fact]
    public async Task TheSummarizerStoresTheSummaryAndHowFarItReaches()
    {
        using var database = AppDatabase.InMemory();
        var conversationId = await Words.NewConversationAsync(database, Start);
        await database.WriteAsync((db, tx) =>
        {
            foreach (var seconds in new[] { 60.0, 7 * 60.0 })
            {
                RecordRows.Insert(db, tx, Utterance(seconds) with { ConversationId = conversationId });
            }
        });
        var summarizer = new RollingSummarizer(new EchoWriter(), database, conversationId, Start);
        await summarizer.RefreshIfDueAsync(Start.AddMinutes(10));
        var conversation = await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM conversations WHERE id = $id", RecordRows.ReadConversation, ("$id", conversationId))[0]);
        Assert.Equal("60", conversation.RollingSummary);
        Assert.Equal(Start.AddSeconds(60), conversation.SummaryCoversUntil);
    }
}

public class EchoDetectorTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static StoredMessage Line(Speaker speaker, string text, double at) => new()
    {
        ConversationId = 1, Kind = MessageKind.Utterance, Speaker = speaker, Text = text, StartedAt = Start.AddSeconds(at), EndedAt = Start.AddSeconds(at + 2),
    };

    [Fact]
    public void TheOtherSidesWordsComingBackThroughTheMicrophoneAreAnEcho()
    {
        var theirs = Line(Speaker.Them, "А скільки він пропрацює від батареї?", 10);
        var mine = Line(Speaker.Me, "скільки він пропрацює від батареї", 11);
        Assert.True(EchoDetector.IsEcho(mine, [theirs]));
    }

    [Fact]
    public void AReplyIsNotAnEcho()
    {
        var theirs = Line(Speaker.Them, "А скільки він пропрацює від батареї?", 10);
        var mine = Line(Speaker.Me, "Близько чотирьох місяців на одному заряді", 12);
        Assert.False(EchoDetector.IsEcho(mine, [theirs]));
    }

    [Fact]
    public void TheSameWordsLongAfterAreNotAnEcho()
    {
        var theirs = Line(Speaker.Them, "А скільки він пропрацює від батареї?", 10);
        var mine = Line(Speaker.Me, "скільки він пропрацює від батареї", 10 + Budgets.EchoWindow.TotalSeconds + 1);
        Assert.False(EchoDetector.IsEcho(mine, [theirs]));
    }
}
