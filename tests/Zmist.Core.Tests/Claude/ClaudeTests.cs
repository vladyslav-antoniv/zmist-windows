using System.Text;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Keys;
using Zmist.Core.Networking;
using Zmist.Core.Tests.Support;

namespace Zmist.Core.Tests.Claude;

public class RequestGuardTests
{
    private static ClaudeRequest Detailed(IReadOnlyList<ContentBlock> system, IReadOnlyList<ClaudeMessage>? messages = null) =>
        new(RequestPurpose.DetailedAnswer, ClaudeModel.Opus, Budgets.DetailedAnswerMaxTokens(ClaudeModel.Opus), system,
            messages ?? [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("q")])]);

    [Fact]
    public void ADetailedRequestWithABreakpointAnywhereIsRefused()
    {
        var inMessage = Assert.Throws<ClaudeRequestRefusedException>(() => RequestGuard.Check(Detailed([new ContentBlock.Text("a")],
            [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("q", TokenWeight.Estimated.Instance, CacheBreakpoint.OneHour)])])));
        Assert.IsType<ClaudeRequestRefusal.CacheOnDetailedModel>(inMessage.Refusal);
        var inSystem = Assert.Throws<ClaudeRequestRefusedException>(() => RequestGuard.Check(Detailed([new ContentBlock.Text("a", TokenWeight.Estimated.Instance, CacheBreakpoint.OneHour)])));
        Assert.IsType<ClaudeRequestRefusal.CacheOnDetailedModel>(inSystem.Refusal);
    }

    [Fact]
    public async Task AHaikuRequestAboveTheCeilingIsRefusedBeforeSending()
    {
        var pages = new ContentBlock.Text("x", new TokenWeight.Counted(Budgets.HaikuMaxInputTokens), CacheBreakpoint.OneHour);
        var request = new ClaudeRequest(RequestPurpose.QuickAnswer, ClaudeModel.Haiku, 120, [pages], [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("питання")])]);
        Assert.Throws<ClaudeRequestRefusedException>(() => RequestGuard.Check(request));
        var transport = new FakeHttpTransport([]);
        var client = new ClaudeClient(new InMemoryKeyVault(new Dictionary<SecretKind, string> { [SecretKind.ClaudeApiKey] = "k" }), transport);
        await Assert.ThrowsAsync<ClaudeRequestRefusedException>(async () =>
        {
            await foreach (var _ in client.StreamAnswerAsync(request))
            {
            }
        });
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void CountedWeightsAreUsedWhereKnownNotTheCharacterEstimate()
    {
        var request = new ClaudeRequest(RequestPurpose.QuickAnswer, ClaudeModel.Haiku, 120,
            [new ContentBlock.Text(new string('ї', 150_000), new TokenWeight.Counted(60_000))], []);
        Assert.Equal(60_000, RequestGuard.EstimatedInputTokens(request));
    }
}

public class ClaudeRequestEncoderTests
{
    private static string Json(ClaudeRequest request) => Encoding.UTF8.GetString(ClaudeRequestEncoder.Body(request, stream: true));

    [Fact]
    public void NoDetailedRequestEverContainsCacheControl()
    {
        var request = new ClaudeRequest(RequestPurpose.DetailedAnswer, ClaudeModel.Sonnet, 600,
            [new ContentBlock.Text("instruction"), new ContentBlock.Text("space")],
            [new ClaudeMessage(MessageRole.User,
            [
                new ContentBlock.SearchResult("zmist://f1/15", "Note, p. 15", "page", new TokenWeight.Counted(500)),
                new ContentBlock.Image([1, 2, 3], 10, 10), new ContentBlock.Text("question"),
            ])]);
        var json = Json(request);
        Assert.DoesNotContain("cache_control", json, StringComparison.Ordinal);
        Assert.Contains("\"citations\":{\"enabled\":true}", json, StringComparison.Ordinal);
        Assert.Contains("\"thinking\":{\"type\":\"between_tools\"}", json, StringComparison.Ordinal);
        Assert.DoesNotContain("temperature", json, StringComparison.Ordinal);
    }

    [Fact]
    public void HaikuBreakpointsCarryTheOneHourTtlAndThinkingIsOff()
    {
        var request = new ClaudeRequest(RequestPurpose.QuickAnswer, ClaudeModel.Haiku, 120,
            [new ContentBlock.Text("prefix", TokenWeight.Estimated.Instance, CacheBreakpoint.OneHour)], [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("q")])]);
        var json = Json(request);
        Assert.Contains("\"cache_control\":{\"ttl\":\"1h\",\"type\":\"ephemeral\"}", json, StringComparison.Ordinal);
        Assert.Contains("\"thinking\":{\"type\":\"disabled\"}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameRequestEncodesToTheSameBytes()
    {
        var tool = new ToolDefinition("open_pages", "d", """{"type":"object","properties":{"pages":{"type":"string"},"a":{"type":"string"}}}""");
        var request = new ClaudeRequest(RequestPurpose.DetailedAnswer, ClaudeModel.Opus, 600, [new ContentBlock.Text("s")],
            [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("q")])]) { Tools = [tool] };
        Assert.Equal(ClaudeRequestEncoder.Body(request, stream: true), ClaudeRequestEncoder.Body(request, stream: true));
    }
}

public class ClaudeStreamDecoderTests
{
    private static List<AnswerEvent> Decode(IEnumerable<string> lines, ClaudeModel model = ClaudeModel.Haiku)
    {
        var decoder = new ClaudeStreamDecoder(model);
        return [.. lines.SelectMany(decoder.Consume)];
    }

    [Fact]
    public void TextAndUsageSplitByTtlAreRead()
    {
        var events = Decode([Sse.Start(input: 300, cacheRead: 50_000, write5m: 0, write1h: 2_000), .. Sse.Text("Кілька місяців."), .. Sse.End(output: 31)]);
        Assert.Equal(new AnswerEvent.Text("Кілька місяців."), events[0]);
        var finished = Assert.IsType<AnswerEvent.Finished>(events[^1]);
        Assert.Equal("end_turn", finished.StopReason);
        Assert.Equal(new TokenUsage(300, 0, 2_000, 50_000, 31), finished.Usage);
        Assert.Equal([new ContentBlock.Text("Кілька місяців.")], finished.Content);
    }

    [Fact]
    public void AStreamWithoutUsageIsAnErrorNotZero()
    {
        var error = Assert.Throws<ClaudeException>(() => Decode([.. Sse.Text("a"), """data: {"type":"message_stop"}"""]));
        Assert.IsType<ClaudeError.UsageMissing>(error.Error);
    }

    [Fact]
    public void ADetailedAnswerThatWroteToTheCacheFails()
    {
        var error = Assert.Throws<ClaudeException>(() => Decode([Sse.Start(write5m: 1), .. Sse.Text("a"), .. Sse.End()], ClaudeModel.Opus));
        Assert.Equal(new ClaudeError.CacheWriteOnDetailedModel(1), error.Error);
    }

    [Fact]
    public void ACacheWriteWithoutTheTtlSplitIsCountedAtTheDearerOneHourPrice()
    {
        var events = Decode([
            """data: {"type":"message_start","message":{"usage":{"input_tokens":5,"cache_creation_input_tokens":700,"output_tokens":1}}}""",
            .. Sse.Text("a"), .. Sse.End()]);
        var finished = Assert.IsType<AnswerEvent.Finished>(events[^1]);
        Assert.Equal((0, 700), (finished.Usage.CacheWrite5mTokens, finished.Usage.CacheWrite1hTokens));
    }

    [Fact]
    public void CitationsThinkingAndToolUseAreKept()
    {
        var events = Decode([
            Sse.Start(),
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hm"}}""",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig"}}""",
            """data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"citations_delta","citation":{"type":"search_result_location","cited_text":"12-бітний АЦП","source":"zmist://f1/12","title":"Note, p. 12","search_result_index":0,"start_block_index":0,"end_block_index":1}}}""",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"АЦП"}}""",
            """data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"tu_1","name":"open_pages","input":{}}}""",
            """data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"pages\":"}}""",
            """data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"f1:13\"}"}}""",
            .. Sse.End(reason: "tool_use")], ClaudeModel.Opus);
        Assert.Contains(new AnswerEvent.Cited(new Citation("zmist://f1/12", "Note, p. 12", "12-бітний АЦП")), events);
        var finished = Assert.IsType<AnswerEvent.Finished>(events[^1]);
        Assert.Equal([new ContentBlock.Thinking("hm", "sig"), new ContentBlock.Text("АЦП"), new ContentBlock.ToolUse("tu_1", "open_pages", """{"pages":"f1:13"}""")], finished.Content);
    }

    [Fact]
    public void AMidStreamOverloadIsTyped()
    {
        var error = Assert.Throws<ClaudeException>(() => Decode([Sse.Start(), """data: {"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}"""]));
        Assert.IsType<ClaudeError.Overloaded>(error.Error);
    }
}

public class ClaudeClientTests
{
    private static readonly ClaudeRequest Request = new(RequestPurpose.QuickAnswer, ClaudeModel.Haiku, 120, [new ContentBlock.Text("s")],
        [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("q")])]);

    private static async Task<(List<AnswerEvent>? Events, Exception? Error, FakeHttpTransport Transport)> RunAsync(params FakeHttpTransport.Reply[] replies)
    {
        var transport = new FakeHttpTransport(replies);
        var time = new ManualTimeSource();
        var client = new ClaudeClient(new InMemoryKeyVault(new Dictionary<SecretKind, string> { [SecretKind.ClaudeApiKey] = "sk-ant-key" }), transport, time);
        using var advancing = new CancellationTokenSource();
        var advancer = Task.Run(async () =>
        {
            while (!advancing.IsCancellationRequested)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(1);
            }
        });
        try
        {
            var events = new List<AnswerEvent>();
            await foreach (var answerEvent in client.StreamAnswerAsync(Request))
            {
                events.Add(answerEvent);
            }
            return (events, null, transport);
        }
        catch (Exception error) when (error is ClaudeException or ClaudeRequestRefusedException)
        {
            return (null, error, transport);
        }
        finally
        {
            await advancing.CancelAsync();
            await advancer;
        }
    }

    private static FakeHttpTransport.Reply Error(int status, string type, string details = "") =>
        new FakeHttpTransport.Reply.Body(status, "{\"type\":\"error\",\"error\":{\"type\":\"" + type + "\",\"message\":\"m\"" + details + "}}");

    public static TheoryData<int, string, ClaudeError> Refusals => new()
    {
        { 401, "authentication_error", new ClaudeError.InvalidKey() },
        { 402, "billing_error", new ClaudeError.BalanceEmpty() },
        { 400, "invalid_request_error", new ClaudeError.BadRequest("m") },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task RefusalsAreTypedAndNotRetried(int status, string type, ClaudeError expected)
    {
        var (_, error, transport) = await RunAsync(Error(status, type), new FakeHttpTransport.Reply.Lines(200, Sse.Answer("x")));
        Assert.Equal(expected, Assert.IsType<ClaudeException>(error).Error);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task ASpendCapIsNotARateLimitAndIsNotRetried()
    {
        var (_, error, transport) = await RunAsync(Error(429, "rate_limit_error", ""","details":{"error_code":"enforced_spend_limit_reached"}"""));
        Assert.IsType<ClaudeError.SpendCapReached>(Assert.IsType<ClaudeException>(error).Error);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task AnOverloadIsRetriedOnceBeforeAnyText()
    {
        var (events, _, transport) = await RunAsync(Error(529, "overloaded_error"), new FakeHttpTransport.Reply.Lines(200, Sse.Answer("Так.")));
        Assert.Equal(new AnswerEvent.Text("Так."), events![0]);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Fact]
    public async Task OnlyOneRetry()
    {
        var (_, error, transport) = await RunAsync(Error(529, "overloaded_error"), Error(529, "overloaded_error"), new FakeHttpTransport.Reply.Lines(200, Sse.Answer("x")));
        Assert.IsType<ClaudeError.Overloaded>(Assert.IsType<ClaudeException>(error).Error);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Fact]
    public async Task NoRetryAfterTextReachedTheUser()
    {
        string[] broken = [Sse.Start(), .. Sse.Text("Пів"), """data: {"type":"error","error":{"type":"overloaded_error","message":"x"}}"""];
        var (_, error, transport) = await RunAsync(new FakeHttpTransport.Reply.Lines(200, broken), new FakeHttpTransport.Reply.Lines(200, Sse.Answer("x")));
        Assert.IsType<ClaudeError.Overloaded>(Assert.IsType<ClaudeException>(error).Error);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task AStreamThatBreaksOffIsUnreachableNotAFinishedAnswer()
    {
        string[] cut = [Sse.Start(), .. Sse.Text("Пів")];
        var (_, error, _) = await RunAsync(new FakeHttpTransport.Reply.Lines(200, cut));
        Assert.IsType<ClaudeError.Unreachable>(Assert.IsType<ClaudeException>(error).Error);
    }

    [Fact]
    public async Task TheKeyAndVersionTravelInHeaders()
    {
        var (_, _, transport) = await RunAsync(new FakeHttpTransport.Reply.Lines(200, Sse.Answer("x")));
        var sent = transport.Requests[0];
        Assert.Equal("sk-ant-key", sent.Headers["x-api-key"]);
        Assert.Equal("2026-10-21", sent.Headers["anthropic-version"]);
        Assert.DoesNotContain("sk-ant-key", Encoding.UTF8.GetString(sent.Body!), StringComparison.Ordinal);
        Assert.DoesNotContain("sk-ant-key", sent.Url.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingKeySendsNothing()
    {
        var transport = new FakeHttpTransport([]);
        var client = new ClaudeClient(new InMemoryKeyVault(), transport);
        var error = await Assert.ThrowsAsync<ClaudeException>(async () =>
        {
            await foreach (var _ in client.StreamAnswerAsync(Request))
            {
            }
        });
        Assert.IsType<ClaudeError.MissingKey>(error.Error);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task CountTokensReadsInputTokens()
    {
        var transport = new FakeHttpTransport([new FakeHttpTransport.Reply.Body(200, """{"input_tokens":4321}""")]);
        var client = new ClaudeClient(new InMemoryKeyVault(new Dictionary<SecretKind, string> { [SecretKind.ClaudeApiKey] = "k" }), transport);
        Assert.Equal(4_321, await client.CountTokensAsync(Request));
        Assert.DoesNotContain("max_tokens", Encoding.UTF8.GetString(transport.Requests[0].Body!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoConnectionIsUnreachableNotAnEmptyAnswer()
    {
        var (_, error, _) = await RunAsync(new FakeHttpTransport.Reply.Failure(new HttpUnreachableException("dns")), new FakeHttpTransport.Reply.Failure(new HttpUnreachableException("dns")));
        Assert.IsType<ClaudeError.Unreachable>(Assert.IsType<ClaudeException>(error).Error);
    }
}
