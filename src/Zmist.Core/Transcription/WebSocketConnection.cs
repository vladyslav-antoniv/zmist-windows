namespace Zmist.Core.Transcription;

public abstract record WebSocketMessage
{
    private WebSocketMessage()
    {
    }

    public sealed record Text(string Value) : WebSocketMessage;

    public sealed record Binary(byte[] Data) : WebSocketMessage
    {
        public bool Equals(Binary? other) => other is not null && Data.AsSpan().SequenceEqual(other.Data);

        public override int GetHashCode() => Data.Length;
    }
}

/// <summary>The connection closed or failed.</summary>
public sealed class WebSocketClosedException(string detail) : Exception(detail);

/// <summary>One open WebSocket. The app uses <c>ClientWebSocket</c>; tests a fake.</summary>
public interface IWebSocketConnection
{
    Task SendAsync(WebSocketMessage message);

    /// <summary>The next message; throws when the connection closes or fails.</summary>
    Task<WebSocketMessage> ReceiveAsync();

    /// <summary>Closes without telling the server the stream is over (not 1000).</summary>
    void Abandon();
}

public interface IWebSocketConnector
{
    Task<IWebSocketConnection> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers);
}
