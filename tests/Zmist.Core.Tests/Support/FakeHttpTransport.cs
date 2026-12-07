using System.Runtime.CompilerServices;
using System.Text;
using Zmist.Core.Networking;

namespace Zmist.Core.Tests.Support;

/// <summary>Answers each request from a script, in order, and remembers what was sent.</summary>
public sealed class FakeHttpTransport(IEnumerable<FakeHttpTransport.Reply> replies) : IHttpTransport
{
    public abstract record Reply
    {
        public sealed record Body(int Status, string Text) : Reply;

        public sealed record Lines(int Status, IReadOnlyList<string> Values) : Reply;

        public sealed record Failure(Exception Error) : Reply;
    }

    private readonly Lock _lock = new();
    private readonly Queue<Reply> _replies = new(replies);
    private readonly List<HttpCall> _sent = [];

    public IReadOnlyList<HttpCall> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _sent];
            }
        }
    }

    private Reply Next(HttpCall call)
    {
        lock (_lock)
        {
            _sent.Add(call);
            return _replies.Count == 0 ? new Reply.Failure(new HttpUnreachableException("no scripted reply")) : _replies.Dequeue();
        }
    }

    public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken) => Next(call) switch
    {
        Reply.Body body => Task.FromResult(new HttpReply(body.Status, Encoding.UTF8.GetBytes(body.Text))),
        Reply.Lines lines => Task.FromResult(new HttpReply(lines.Status, Encoding.UTF8.GetBytes(string.Join("\n", lines.Values)))),
        Reply.Failure failure => Task.FromException<HttpReply>(failure.Error),
        _ => throw new InvalidOperationException(),
    };

    public Task<HttpLineReply> StreamLinesAsync(HttpCall call, CancellationToken cancellationToken) => Next(call) switch
    {
        Reply.Body body => Task.FromResult(new HttpLineReply(body.Status, Stream(body.Text.Split('\n')))),
        Reply.Lines lines => Task.FromResult(new HttpLineReply(lines.Status, Stream(lines.Values))),
        Reply.Failure failure => Task.FromException<HttpLineReply>(failure.Error),
        _ => throw new InvalidOperationException(),
    };

    private static async IAsyncEnumerable<string> Stream(IEnumerable<string> lines, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var line in lines)
        {
            await Task.Yield();
            yield return line;
        }
    }
}

/// <summary>Server-sent events of the Messages API, for scripted replies.</summary>
public static class Sse
{
    public static string Start(int input = 900, int cacheRead = 0, int write5m = 0, int write1h = 0) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"data: {{\"type\":\"message_start\",\"message\":{{\"id\":\"msg_1\",\"usage\":{{\"input_tokens\":{input},\"cache_creation_input_tokens\":{write5m + write1h},\"cache_read_input_tokens\":{cacheRead},\"cache_creation\":{{\"ephemeral_5m_input_tokens\":{write5m},\"ephemeral_1h_input_tokens\":{write1h}}},\"output_tokens\":1}}}}}}");

    public static string[] Text(string text, int index = 0) =>
    [
        "data: {\"type\":\"content_block_start\",\"index\":" + index + ",\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
        "data: {\"type\":\"content_block_delta\",\"index\":" + index + ",\"delta\":{\"type\":\"text_delta\",\"text\":\"" + text + "\"}}",
        "data: {\"type\":\"content_block_stop\",\"index\":" + index + "}",
    ];

    public static string[] End(int output = 40, string reason = "end_turn") =>
    [
        "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"" + reason + "\"},\"usage\":{\"output_tokens\":" + output + "}}",
        "data: {\"type\":\"message_stop\"}",
    ];

    public static string[] Answer(string text) => [Start(), .. Text(text), .. End()];
}
