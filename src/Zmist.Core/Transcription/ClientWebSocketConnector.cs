using System.Net.WebSockets;
using System.Text;

namespace Zmist.Core.Transcription;

/// <summary>
/// <see cref="IWebSocketConnector"/> on <see cref="ClientWebSocket"/>. Every network failure
/// becomes a <see cref="WebSocketClosedException"/>, the one failure the session handles.
/// </summary>
public sealed class ClientWebSocketConnector : IWebSocketConnector
{
    public async Task<IWebSocketConnection> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers)
    {
        var socket = new ClientWebSocket();
        foreach (var (name, value) in headers)
        {
            socket.Options.SetRequestHeader(name, value);
        }
        try
        {
            await socket.ConnectAsync(url, CancellationToken.None);
        }
        catch (Exception error) when (error is WebSocketException or HttpRequestException or IOException)
        {
            socket.Dispose();
            throw new WebSocketClosedException($"connect failed: {error.GetType().Name}");
        }
        return new ClientWebSocketConnection(socket);
    }
}

public sealed class ClientWebSocketConnection(ClientWebSocket socket) : IWebSocketConnection
{
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _abandoned = new();

    public async Task SendAsync(WebSocketMessage message)
    {
        await _sending.WaitAsync();
        try
        {
            var (bytes, type) = message switch
            {
                WebSocketMessage.Text text => (Encoding.UTF8.GetBytes(text.Value), WebSocketMessageType.Text),
                WebSocketMessage.Binary binary => (binary.Data, WebSocketMessageType.Binary),
                _ => throw new ArgumentOutOfRangeException(nameof(message)),
            };
            await socket.SendAsync(bytes, type, endOfMessage: true, _abandoned.Token);
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            throw new WebSocketClosedException($"send failed: {error.GetType().Name}");
        }
        finally
        {
            _sending.Release();
        }
    }

    public async Task<WebSocketMessage> ReceiveAsync()
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, _abandoned.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new WebSocketClosedException($"closed: {(int?)result.CloseStatus}");
                }
                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return result.MessageType == WebSocketMessageType.Text
                        ? new WebSocketMessage.Text(Encoding.UTF8.GetString(message.ToArray()))
                        : new WebSocketMessage.Binary(message.ToArray());
                }
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            throw new WebSocketClosedException($"receive failed: {error.GetType().Name}");
        }
    }

    public void Abandon()
    {
        _abandoned.Cancel();
        socket.Abort();
        socket.Dispose();
    }
}
