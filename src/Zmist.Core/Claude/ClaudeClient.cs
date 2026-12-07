using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Keys;
using Zmist.Core.Networking;

namespace Zmist.Core.Claude;

/// <summary><see cref="IAnswerProvider"/> and <see cref="ITokenCounter"/> on the Messages API, over <see cref="IHttpTransport"/>.</summary>
public sealed class ClaudeClient(IKeyVault vault, IHttpTransport transport, ITimeSource? time = null) : IAnswerProvider, ITokenCounter
{
    private readonly ITimeSource _time = time ?? new ContinuousTimeSource();

    public async IAsyncEnumerable<AnswerEvent> StreamAnswerAsync(ClaudeRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        RequestGuard.Check(request);
        var key = ApiKey();
        if (request.Purpose == RequestPurpose.CacheWarm)
        {
            yield return await WarmAsync(request, key, cancellationToken);
            yield break;
        }
        // One automatic retry, and only while no text reached the user: a retry after that
        // would repeat words (1.0 spec §6.3 «Model overloaded»).
        var attempt = 0;
        while (true)
        {
            var decoder = new ClaudeStreamDecoder(request.Model);
            var events = StreamOnceAsync(request, key, decoder, cancellationToken).GetAsyncEnumerator(cancellationToken);
            ClaudeError? retryable = null;
            try
            {
                while (true)
                {
                    AnswerEvent current;
                    try
                    {
                        if (!await events.MoveNextAsync())
                        {
                            break;
                        }
                        current = events.Current;
                    }
                    catch (ClaudeException error) when (error.Error.IsRetryable && !decoder.EmittedText && attempt < Budgets.AutomaticRetries)
                    {
                        retryable = error.Error;
                        break;
                    }
                    yield return current;
                }
            }
            finally
            {
                await events.DisposeAsync();
            }
            if (retryable is null)
            {
                yield break;
            }
            attempt += 1;
            await _time.SleepAsync(Budgets.AutomaticRetryDelay, cancellationToken);
        }
    }

    public async Task<int> CountTokensAsync(ClaudeRequest request, CancellationToken cancellationToken = default)
    {
        var key = ApiKey();
        var reply = await SendAsync(MakeCall(ClaudeEndpoints.CountTokens, key, ClaudeRequestEncoder.CountBody(request)), cancellationToken);
        if (reply.Status != 200)
        {
            throw new ClaudeException(ClaudeErrorMapping.FromStatus(reply.Status, reply.Body));
        }
        try
        {
            using var document = JsonDocument.Parse(reply.Body);
            return ClaudeStreamDecoder.Int(document.RootElement, "input_tokens")
                ?? throw new ClaudeException(new ClaudeError.MalformedResponse("count_tokens without input_tokens"));
        }
        catch (JsonException)
        {
            throw new ClaudeException(new ClaudeError.MalformedResponse("count_tokens without input_tokens"));
        }
    }

    private string ApiKey() => vault.ReadSecret(SecretKind.ClaudeApiKey) ?? throw new ClaudeException(new ClaudeError.MissingKey());

    private async IAsyncEnumerable<AnswerEvent> StreamOnceAsync(ClaudeRequest request, string key, ClaudeStreamDecoder decoder, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        HttpLineReply reply;
        try
        {
            reply = await transport.StreamLinesAsync(MakeCall(ClaudeEndpoints.Messages, key, ClaudeRequestEncoder.Body(request, stream: true)), cancellationToken);
        }
        catch (HttpUnreachableException error)
        {
            throw new ClaudeException(new ClaudeError.Unreachable(error.Message));
        }
        if (reply.Status != 200)
        {
            var body = new StringBuilder();
            await foreach (var line in ReadLinesAsync(reply.Lines, cancellationToken))
            {
                body.Append(line);
            }
            throw new ClaudeException(ClaudeErrorMapping.FromStatus(reply.Status, Encoding.UTF8.GetBytes(body.ToString())));
        }
        var finished = false;
        await foreach (var line in ReadLinesAsync(reply.Lines, cancellationToken))
        {
            foreach (var answerEvent in decoder.Consume(line))
            {
                finished = finished || answerEvent is AnswerEvent.Finished;
                yield return answerEvent;
            }
        }
        if (!finished)
        {
            throw new ClaudeException(new ClaudeError.Unreachable("stream ended before message_stop"));
        }
    }

    /// <summary>A broken connection mid-stream is "unreachable", the error the retry understands.</summary>
    private static async IAsyncEnumerable<string> ReadLinesAsync(IAsyncEnumerable<string> lines, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var enumerator = lines.GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync())
                    {
                        yield break;
                    }
                }
                catch (HttpUnreachableException error)
                {
                    throw new ClaudeException(new ClaudeError.Unreachable(error.Message));
                }
                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    /// <summary><c>max_tokens: 0</c>, not streamed: writes the cache and returns its usage.</summary>
    private async Task<AnswerEvent> WarmAsync(ClaudeRequest request, string key, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(MakeCall(ClaudeEndpoints.Messages, key, ClaudeRequestEncoder.Body(request, stream: false)), cancellationToken);
        if (reply.Status != 200)
        {
            throw new ClaudeException(ClaudeErrorMapping.FromStatus(reply.Status, reply.Body));
        }
        try
        {
            using var document = JsonDocument.Parse(reply.Body);
            var root = document.RootElement;
            if (ClaudeStreamDecoder.Object(root, "usage") is not { } usage)
            {
                throw new ClaudeException(new ClaudeError.UsageMissing());
            }
            return new AnswerEvent.Finished(ClaudeStreamDecoder.Text(root, "stop_reason") ?? "", ClaudeStreamDecoder.UsageFrom(usage, null), []);
        }
        catch (JsonException)
        {
            throw new ClaudeException(new ClaudeError.UsageMissing());
        }
    }

    private async Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken)
    {
        try
        {
            return await transport.SendAsync(call, cancellationToken);
        }
        catch (HttpUnreachableException error)
        {
            throw new ClaudeException(new ClaudeError.Unreachable(error.Message));
        }
    }

    private static HttpCall MakeCall(Uri url, string key, byte[] body) => new(url, "POST", new Dictionary<string, string>
    {
        ["Content-Type"] = "application/json",
        ["x-api-key"] = key,
        ["anthropic-version"] = ClaudeEndpoints.ApiVersion,
    }, body);
}
