using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

namespace Zmist.Core.Networking;

/// <summary>One HTTP request as Zmist sends it: always a POST with a JSON body, or a GET.</summary>
public sealed record HttpCall(Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, byte[]? Body);

/// <summary>A response read whole.</summary>
public sealed record HttpReply(int Status, byte[] Body);

/// <summary>A response read line by line, for server-sent events.</summary>
public sealed record HttpLineReply(int Status, IAsyncEnumerable<string> Lines);

/// <summary>No connection, DNS failure, timeout: the request never got an answer.</summary>
public sealed class HttpUnreachableException(string detail) : Exception(detail);

/// <summary>Sends one HTTP request. The app uses <see cref="HttpClient"/>; tests replay fixtures.</summary>
public interface IHttpTransport
{
    Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken);

    /// <summary>The response body as it arrives, for server-sent events.</summary>
    Task<HttpLineReply> StreamLinesAsync(HttpCall call, CancellationToken cancellationToken);
}

public sealed class HttpClientTransport(HttpClient client) : IHttpTransport
{
    public async Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken)
    {
        using var request = Build(call);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            return new HttpReply((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (HttpRequestException error)
        {
            throw new HttpUnreachableException(error.HttpRequestError.ToString());
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpUnreachableException("timeout");
        }
    }

    public async Task<HttpLineReply> StreamLinesAsync(HttpCall call, CancellationToken cancellationToken)
    {
        var request = Build(call);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            request.Dispose();
            throw new HttpUnreachableException(error.HttpRequestError.ToString());
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            request.Dispose();
            throw new HttpUnreachableException("timeout");
        }
        return new HttpLineReply((int)response.StatusCode, ReadLinesAsync(request, response, cancellationToken));
    }

    private static async IAsyncEnumerable<string> ReadLinesAsync(HttpRequestMessage request, HttpResponseMessage response, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (request)
        using (response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);
            while (true)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken);
                }
                catch (IOException error)
                {
                    throw new HttpUnreachableException("stream broke: " + error.GetType().Name);
                }
                if (line is null)
                {
                    yield break;
                }
                yield return line;
            }
        }
    }

    private static HttpRequestMessage Build(HttpCall call)
    {
        var request = new HttpRequestMessage(new HttpMethod(call.Method), call.Url);
        if (call.Body is not null)
        {
            request.Content = new ByteArrayContent(call.Body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        foreach (var (name, value) in call.Headers)
        {
            if (!string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
        return request;
    }
}
