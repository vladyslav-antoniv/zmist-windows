using Zmist.Core.Answers;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Tests.Answers;

/// <summary>Which line a hotkey answers, what the files are searched for, and how lines still being said join the stored ones.</summary>
public class QuestionSelectionTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly double LookBack = Budgets.QuestionLookBack.TotalSeconds;

    private static StoredMessage Line(double second, Speaker speaker, string text) => new()
    {
        ConversationId = 1, Kind = MessageKind.Utterance, Speaker = speaker, Text = text, StartedAt = Start.AddSeconds(second), EndedAt = Start.AddSeconds(second + 2),
    };

    [Fact]
    public void AnEmptyConversationHasNoQuestionAndNothingToSearch()
    {
        Assert.Null(ConversationWindow.LastQuestion([]));
        Assert.Equal("", ConversationWindow.RecentLines([]));
    }

    [Fact]
    public void WithOnlyMyLinesMyLastLineOfRealLengthIsTheQuestion()
    {
        Assert.Equal("Я розповім про живлення схеми.", ConversationWindow.LastQuestion([Line(0, Speaker.Me, "Я розповім про живлення схеми."), Line(5, Speaker.Me, "Угу.")])?.Text);
    }

    [Fact]
    public void AReactionGivesWayToTheLastLineOfRealLengthWithinTheMinute()
    {
        Assert.Equal("Яка напруга живлення схеми?", ConversationWindow.LastQuestion(
            [Line(0, Speaker.Them, "Яка напруга живлення схеми?"), Line(10, Speaker.Me, "Секунду."), Line(20, Speaker.Them, "Так, так.")])?.Text);
    }

    [Fact]
    public void ALineOlderThanTheLookBackIsNotTaken()
    {
        Assert.Equal("Так.", ConversationWindow.LastQuestion([Line(0, Speaker.Them, "Яка напруга живлення схеми?"), Line(LookBack + 1, Speaker.Them, "Так.")])?.Text);
    }

    [Fact]
    public void OneShortLineIsItsOwnQuestion()
    {
        Assert.Equal("Чому?", ConversationWindow.LastQuestion([Line(0, Speaker.Them, "Чому?")])?.Text);
    }

    [Fact]
    public void TheFilesAreSearchedForTheLastLinesOfTheMinuteOnly()
    {
        var lines = new List<StoredMessage> { Line(0, Speaker.Them, "стара") };
        lines.AddRange(Enumerable.Range(1, Budgets.RetrievalLines + 1).Select(index => Line(LookBack + index, Speaker.Them, $"рядок {index}")));
        var expected = string.Join("\n", Enumerable.Range(2, Budgets.RetrievalLines).Select(index => $"рядок {index}"));
        Assert.Equal(expected, ConversationWindow.RecentLines(lines));
    }

    [Fact]
    public void ALiveLineAlreadyStoredIsDroppedAndTheRestIsInTimeOrder()
    {
        var merged = ConversationWindow.Merging([Line(5, Speaker.Them, "А яке живлення?"), Line(10, Speaker.Me, "Угу")], [Line(0, Speaker.Them, "Добрий день."), Line(10, Speaker.Me, "Угу.")]);
        Assert.Equal(["Добрий день.", "А яке живлення?", "Угу."], merged.Select(message => message.Text));
    }

    [Fact]
    public void AnotherSpeakersLaterLineDoesNotDropALiveLine()
    {
        Assert.Equal(["А живлення?", "Так."], ConversationWindow.Merging([Line(5, Speaker.Them, "А живлення?")], [Line(8, Speaker.Me, "Так.")]).Select(message => message.Text));
    }

    [Fact]
    public void LinesThatStartTogetherKeepTheirOrder()
    {
        Assert.Equal(["перша", "друга"], ConversationWindow.Merging([Line(3, Speaker.Me, "третя")], [Line(3, Speaker.Them, "перша"), Line(3, Speaker.Me, "друга")]).Select(message => message.Text));
        Assert.Equal(["раніше", "друга", "жива"], ConversationWindow.Merging([Line(3, Speaker.Them, "жива")], [Line(3, Speaker.Me, "друга"), Line(1, Speaker.Them, "раніше")]).Select(message => message.Text));
    }

    [Fact]
    public void AnOldLineOfTheOtherSideGivesWayToTheUsersRecentQuestion()
    {
        Assert.Equal("А яка напруга живлення схеми?", ConversationWindow.LastQuestion(
            [Line(0, Speaker.Them, "Розкажіть про вашу роботу."), Line(LookBack + 30, Speaker.Me, "А яка напруга живлення схеми?")])?.Text);
    }

    [Fact]
    public void ALineOfExactlyTheMinimumWordsIsAQuestionAndOneWordLessIsAReaction()
    {
        Assert.Equal("Чому саме так?", ConversationWindow.LastQuestion([Line(0, Speaker.Them, "Розкажіть про живлення схеми."), Line(10, Speaker.Them, "Чому саме так?")])?.Text);
        Assert.Equal("Розкажіть про живлення схеми.", ConversationWindow.LastQuestion([Line(0, Speaker.Them, "Розкажіть про живлення схеми."), Line(10, Speaker.Them, "Так, так.")])?.Text);
    }

    [Fact]
    public void LinesOlderThanTheLookBackAreNotSearchedEvenWhenThereAreFewLines()
    {
        Assert.Equal("нова 1\nнова 2", ConversationWindow.RecentLines([Line(0, Speaker.Them, "стара"), Line(LookBack + 5, Speaker.Them, "нова 1"), Line(LookBack + 10, Speaker.Me, "нова 2")]));
    }

    [Fact]
    public void ALiveLineMergedIntoTheSpeakersStoredLineIsNotSentTwice()
    {
        var merged = new StoredMessage { ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = "Яка напруга? А струм який?", StartedAt = Start, EndedAt = Start.AddSeconds(4) };
        Assert.Equal(["Яка напруга? А струм який?"], ConversationWindow.Merging([Line(3, Speaker.Them, "А струм який?")], [merged]).Select(message => message.Text));
    }
}

public class ConversationWindowTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static StoredMessage Utterance(double minute, Speaker speaker = Speaker.Them) => new()
    {
        ConversationId = 1, Kind = MessageKind.Utterance, Speaker = speaker, Text = ((int)minute).ToString(System.Globalization.CultureInfo.InvariantCulture),
        StartedAt = Start.AddSeconds(minute * 60 - 5), EndedAt = Start.AddSeconds(minute * 60),
    };

    [Fact]
    public void EverythingTheSummaryDoesNotCoverIsSentVerbatim()
    {
        var conversation = new Conversation { SpaceId = 1, StartedAt = Start, RollingSummary = "s", SummaryCoversUntil = Start.AddMinutes(10) };
        var window = ConversationWindow.Select(conversation, new[] { 9.0, 11, 14, 16, 19 }.Select(minute => Utterance(minute)), Budgets.QuickConversationWindow, Start.AddMinutes(20));
        Assert.Equal(["11", "14", "16", "19"], window.Utterances.Select(message => message.Text));
    }

    [Fact]
    public void WithoutASummaryTheWindowGoesBackOneIntervalAtMost()
    {
        var conversation = new Conversation { SpaceId = 1, StartedAt = Start };
        var window = ConversationWindow.Select(conversation, new[] { 10.0, 44, 46, 58 }.Select(minute => Utterance(minute)), Budgets.QuickConversationWindow, Start.AddMinutes(60));
        Assert.Equal(["46", "58"], window.Utterances.Select(message => message.Text));
    }

    [Fact]
    public void TheQuestionIsTheOtherSidesLastUtterance()
    {
        Assert.Equal("1", ConversationWindow.LastQuestion([Utterance(1), Utterance(2, Speaker.Me)])?.Text);
    }
}

public class PageTagParserTests
{
    [Fact]
    public void TagsAreCutFromTheAnswerAndKeptInOrderOnce()
    {
        var (text, tags) = PageTagParser.SplitAnswer("За розрахунком — кілька місяців. ⟦f1:15⟧⟦f2:4⟧⟦f1:15⟧");
        Assert.Equal("За розрахунком — кілька місяців.", text);
        Assert.Equal([new PageTag(1, 15), new PageTag(2, 4)], tags);
    }

    [Fact]
    public void SelectionOutputIsReadLoosely()
    {
        Assert.Equal([new PageTag(1, 12), new PageTag(1, 15), new PageTag(2, 4)], PageTagParser.ParseList("f1:12, f1:15,f2:4."));
    }

    [Fact]
    public void FinishedTagsAreDroppedAndAHalfWrittenOneIsCut()
    {
        Assert.Equal("Дванадцять вольт.", PageTagParser.VisibleText("Дванадцять вольт. ⟦f1:2⟧⟦f1:"));
        Assert.Equal("Дванадцять \nSAY: Так.", PageTagParser.VisibleText("Дванадцять ⟦f1:2⟧\nSAY: Так."));
    }

    [Fact]
    public void ACitationSourceIsReadBackAsItsPage()
    {
        Assert.Equal(new PageTag(1, 15), PageSources.TagFromSource(PageSources.Source(new PageTag(1, 15))));
    }
}

public class SpokenPartTests
{
    [Fact]
    public void BothPartsAreSplitAtTheMarkerLine()
    {
        var (main, spoken) = SpokenPart.Split("Живлення від мережі 12 В.\nSAY: Схема живиться від дванадцяти вольт.");
        Assert.Equal("Живлення від мережі 12 В.", main);
        Assert.Equal("Схема живиться від дванадцяти вольт.", spoken);
    }

    [Theory]
    [InlineData("Живлення 12 В.\nS")]
    [InlineData("Живлення 12 В.\nSA")]
    [InlineData("Живлення 12 В.\nSAY")]
    [InlineData("Живлення 12 В.\n**SA")]
    [InlineData("Живлення 12 В.\n  *")]
    public void AMarkerCutAtAChunkBorderIsHeldBack(string text)
    {
        Assert.Equal(("Живлення 12 В.", (string?)null), SpokenPart.Split(text));
    }

    [Fact]
    public void AMarkerWithNothingAfterItYetShowsNoSecondPart()
    {
        Assert.Equal(("Живлення 12 В.", (string?)null), SpokenPart.Split("Живлення 12 В.\nSAY:"));
    }

    [Theory]
    [InlineData("Write an ESSAY: about power.")]
    [InlineData("Він сказав SAY: так.")]
    [InlineData("Перший рядок.\nESSAY: другий.")]
    public void TheMarkerInsideAWordOrMidLineDoesNotSplit(string text)
    {
        Assert.Equal((text, (string?)null), SpokenPart.Split(text));
    }

    [Theory]
    [InlineData("Живлення 12 В.\n**SAY:** Дванадцять вольт.")]
    [InlineData("Живлення 12 В.\n**SAY: Дванадцять вольт.**")]
    [InlineData("Живлення 12 В.\n  SAY:   Дванадцять вольт.  ")]
    public void BoldAndSpacesAroundTheMarkerAreDropped(string text)
    {
        Assert.Equal(("Живлення 12 В.", (string?)"Дванадцять вольт."), SpokenPart.Split(text));
    }

    [Fact]
    public void BoldInsideTheFirstPartIsKept()
    {
        Assert.Equal(("Відповідь: **12 В**", (string?)"Дванадцять."), SpokenPart.Split("Відповідь: **12 В**\n**SAY:** Дванадцять."));
    }

    [Fact]
    public void WithoutAMarkerTheWholeTextIsTheFirstPart()
    {
        const string text = "Живлення 12 В.\nДругий рядок.";
        Assert.Equal((text, (string?)null), SpokenPart.Split(text));
    }
}
