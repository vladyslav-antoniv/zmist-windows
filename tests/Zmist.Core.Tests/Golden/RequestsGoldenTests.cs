using System.Text;
using System.Text.Json.Nodes;
using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Golden;

/// <summary>
/// The same inputs as tests/Golden/GoldenFilesTests.swift.txt on the Mac. The Haiku requests must
/// match byte for byte: their shared prefix is what the cache keys on.
/// </summary>
public class RequestsGoldenTests
{
    private static readonly DateTimeOffset CallStart = DateTimeOffset.Parse("2026-12-01T09:30:00Z", System.Globalization.CultureInfo.InvariantCulture);
    private const string Tricky = "Він сказав: \"12 В\" / 5\tA\\B\u0001 😀 \u2028кінець <a&b>";

    private static readonly Space TestSpace = new()
    {
        Id = 1, Name = "Навчання", Icon = SpaceIcon.Book,
        Description = "Курсовий проєкт «Метеостанція на STM32».\nВикладач: Іваненко І. І.",
        AboutMe = "Студент 4 курсу, \"КН-41\". Шлях: C:\\Users\\me / docs",
        CreatedAt = CallStart, OtherSideName = "Викладач",
    };

    private static readonly AnswerContext Context = new(TestSpace,
        [new ContentBlock.Text("⟦f1⟧ Пояснювальна записка, 38 pages\np. 13 · block diagram BME280–STM32–ESP32", new TokenWeight.Counted(40))],
        [new ContentBlock.Text("⟦f1:1⟧ Титульна сторінка\n⟦f1:2⟧ Вступ: " + Tricky, new TokenWeight.Counted(1_200))],
        [new ContentBlock.Text("⟦f2:1⟧ Вимоги 2026", new TokenWeight.Counted(30))],
        ["p. 10–15 · Hardware: STM32, schematic, power", "p. 16–20 · Software"]);

    private static readonly StoredMessage[] Messages =
    [
        new() { Id = 1, ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = "А скільки він пропрацює?", StartedAt = CallStart.AddSeconds(62), EndedAt = CallStart.AddSeconds(64) },
        new() { Id = 2, ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Me, Text = Tricky, StartedAt = CallStart.AddSeconds(65), EndedAt = CallStart.AddSeconds(66) },
        new() { Id = 3, ConversationId = 1, Kind = MessageKind.TypedQuestion, Text = "Яка напруга?", StartedAt = CallStart.AddSeconds(125), EndedAt = CallStart.AddSeconds(125) },
    ];

    private static readonly ConversationWindow Window = new("Обговорили живлення: 12 В.", Messages);

    private static readonly EncodedImage Image = new([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01], 1280, 720);

    private static readonly ContentBlock FoundPage = new ContentBlock.SearchResult("zmist://f1/13", "Пояснювальна записка.pdf, p. 13", "⟦f1:13⟧ Схема живлення: " + Tricky, new TokenWeight.Counted(300));

    private static void AssertBytes(string golden, byte[] windows) =>
        Assert.True(GoldenFiles.Bytes(golden).AsSpan().SequenceEqual(windows), $"{golden} differs:\n{Encoding.UTF8.GetString(windows)}");

    [Fact]
    public void TheQuickAnswerRequestIsTheMacsByteForByte()
    {
        var quick = HaikuPromptLayout.Request(RequestPurpose.QuickAnswer, Context, Window, CallStart, Prompts.QuickTask("А скільки він пропрацює?"), [FoundPage], Image);
        AssertBytes("requests/haiku-quick.json", ClaudeRequestEncoder.Body(quick, stream: true));
    }

    [Fact]
    public void ThePageSelectionRequestIsTheMacsByteForByte()
    {
        var selection = HaikuPromptLayout.Request(RequestPurpose.PageSelection, Context, Window, CallStart, Prompts.SelectionTask(ConversationWindow.RecentLines(Messages)), [FoundPage]);
        AssertBytes("requests/haiku-selection.json", ClaudeRequestEncoder.Body(selection, stream: true));
    }

    [Fact]
    public void TheWarmUpAndItsCountRequestAreTheMacsByteForByte()
    {
        var warm = HaikuPromptLayout.WarmRequest(Context);
        AssertBytes("requests/haiku-warm.json", ClaudeRequestEncoder.Body(warm, stream: false));
        AssertBytes("requests/haiku-warm-count.json", ClaudeRequestEncoder.CountBody(warm));
    }

    [Theory]
    [InlineData(DetailedModel.Sonnet, "requests/detailed-sonnet.json")]
    [InlineData(DetailedModel.Opus, "requests/detailed-opus.json")]
    public void TheDetailedRequestsAreTheMacsByteForByte(DetailedModel model, string golden)
    {
        var detailed = DetailedPromptLayout.Request(model, Context, Window, CallStart, "А скільки він пропрацює?", [FoundPage], [Image], Image, AnswerTools.All);
        AssertBytes(golden, ClaudeRequestEncoder.Body(detailed, stream: true));
    }

    [Fact]
    public void AToolRoundIsTheMacsByteForByte()
    {
        var round = new ClaudeRequest(RequestPurpose.DetailedAnswer, ClaudeModel.Sonnet, 1_000, [new ContentBlock.Text(Prompts.DetailedInstruction)],
        [
            new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("Питання / question")]),
            new ClaudeMessage(MessageRole.Assistant,
            [
                new ContentBlock.Thinking("Need page 14.", "c2lnbmF0dXJl+/="),
                new ContentBlock.ToolUse("toolu_01", "open_pages", """{"pages":"f1:14"}"""),
                new ContentBlock.ToolUse("toolu_02", "search", ""),
            ]),
            new ClaudeMessage(MessageRole.User,
            [
                new ContentBlock.ToolResult("toolu_01", [FoundPage], IsError: false),
                new ContentBlock.ToolResult("toolu_02", [new ContentBlock.Text("The tool failed: x")], IsError: true),
                new ContentBlock.Text(AnswerTools.NoMoreTools),
            ]),
        ])
        {
            Tools = AnswerTools.All,
        };
        AssertBytes("requests/detailed-tool-round.json", ClaudeRequestEncoder.Body(round, stream: true));
    }

    [Fact]
    public void TheSharedPrefixOfQuickAndSelectionIsIdenticalOnTheMacToo()
    {
        static string Prefix(string golden)
        {
            var json = JsonNode.Parse(GoldenFiles.Text(golden))!;
            return json["model"]!.ToJsonString() + json["system"]!.ToJsonString();
        }
        Assert.Equal(Prefix("requests/haiku-quick.json"), Prefix("requests/haiku-selection.json"));
        Assert.Equal(Prefix("requests/haiku-quick.json"), Prefix("requests/haiku-warm.json"));
    }
}

public class PromptsGoldenTests
{
    private static readonly Space TestSpace = new()
    {
        Id = 1, Name = "Навчання", Icon = SpaceIcon.Book,
        Description = "Курсовий проєкт «Метеостанція на STM32».\nВикладач: Іваненко І. І.",
        AboutMe = "Студент 4 курсу, \"КН-41\". Шлях: C:\\Users\\me / docs",
    };

    public static TheoryData<string, string> Texts()
    {
        var start = DateTimeOffset.Parse("2026-12-01T09:30:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var tricky = "Він сказав: \"12 В\" / 5\tA\\B\u0001 😀 \u2028кінець <a&b>";
        StoredMessage[] messages =
        [
            new() { Id = 1, ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Them, Text = "А скільки він пропрацює?", StartedAt = start.AddSeconds(62), EndedAt = start.AddSeconds(64) },
            new() { Id = 2, ConversationId = 1, Kind = MessageKind.Utterance, Speaker = Speaker.Me, Text = tricky, StartedAt = start.AddSeconds(65), EndedAt = start.AddSeconds(66) },
            new() { Id = 3, ConversationId = 1, Kind = MessageKind.TypedQuestion, Text = "Яка напруга?", StartedAt = start.AddSeconds(125), EndedAt = start.AddSeconds(125) },
        ];
        return new TheoryData<string, string>
        {
            { "shared-haiku-instruction", Prompts.SharedHaikuInstruction },
            { "space", Prompts.SpaceText(TestSpace) },
            { "quick-task", Prompts.QuickTask("А скільки він пропрацює?") },
            { "selection-task", Prompts.SelectionTask("line one\nline two") },
            { "work-tools-instruction", Prompts.WorkToolsInstruction },
            { "detailed-instruction", Prompts.DetailedInstruction },
            { "detailed-question", Prompts.DetailedQuestion("А скільки він пропрацює?") },
            { "earlier-screenshot", Prompts.EarlierScreenshot },
            { "summary-instruction", Prompts.SummaryInstruction },
            { "after-call-summary-instruction", Prompts.AfterCallSummaryInstruction },
            { "after-call-summary-task-without-earlier", Prompts.AfterCallSummaryTask("", "[00:01] Me: Так.") },
            { "after-call-summary-task-with-earlier", Prompts.AfterCallSummaryTask("Раніше.", "[00:01] Me: Так.") },
            { "summary-task-first", Prompts.SummaryTask("", "[00:01] Me: Так.") },
            { "summary-task-next", Prompts.SummaryTask("Раніше.", "[00:01] Me: Так.") },
            { "summary-header", Prompts.SummaryHeader("Підсумок.") },
            { "transcript-header", Prompts.TranscriptHeader("[00:01] Me: Так.") },
            { "transcript", new ConversationWindow("", messages).Transcript(start) },
            { "no-more-tools", AnswerTools.NoMoreTools },
            { "preparation-describe", PreparationPrompts.Describe },
            { "preparation-transcribe", PreparationPrompts.Transcribe },
            { "preparation-map", PreparationPrompts.Map },
        };
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void EveryPromptIsTheMacsWordForWord(string name, string windows)
    {
        Assert.Equal(GoldenFiles.Text($"prompts/{name}.txt"), windows);
    }

    [Fact]
    public void TheToolDefinitionsAreTheMacs()
    {
        var mac = GoldenFiles.Json("prompts/tools.json").AsArray();
        Assert.Equal(mac.Select(tool => (tool!["name"]!.GetValue<string>(), tool["description"]!.GetValue<string>(), tool["input_schema"]!.GetValue<string>())),
            AnswerTools.All.Select(tool => (tool.Name, tool.Description, tool.InputSchemaJson)));
    }
}
