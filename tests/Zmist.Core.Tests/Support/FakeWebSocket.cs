using Zmist.Core.Transcription;

namespace Zmist.Core.Tests.Support;

/// <summary>A WebSocket whose server side is the test: it pushes replies and reads what the client sent.</summary>
public sealed class FakeWebSocketConnection(Uri url, IReadOnlyDictionary<string, string> headers) : IWebSocketConnection
{
    private readonly Lock _lock = new();
    private readonly Queue<WebSocketMessage> _queue = new();
    private TaskCompletionSource<WebSocketMessage>? _waiter;
    private bool _isClosed;
    private bool _sendsFail;
    private readonly List<WebSocketMessage> _sent = [];

    public Uri Url { get; } = url;
    public IReadOnlyDictionary<string, string> Headers { get; } = headers;
    public Action<WebSocketMessage, FakeWebSocketConnection>? OnSend { get; set; }

    public IReadOnlyList<WebSocketMessage> Sent
    {
        get
        {
            lock (_lock)
            {
                return [.. _sent];
            }
        }
    }

    public IReadOnlyList<string> SentTexts => [.. Sent.OfType<WebSocketMessage.Text>().Select(text => text.Value)];

    public IReadOnlyList<byte[]> SentAudio => [.. Sent.OfType<WebSocketMessage.Binary>().Select(binary => binary.Data)];

    public bool Closed
    {
        get
        {
            lock (_lock)
            {
                return _isClosed;
            }
        }
    }

    public Task SendAsync(WebSocketMessage message)
    {
        Action<WebSocketMessage, FakeWebSocketConnection>? handler;
        lock (_lock)
        {
            if (_isClosed || _sendsFail)
            {
                throw new WebSocketClosedException("closed: 1006");
            }
            _sent.Add(message);
            handler = OnSend;
        }
        handler?.Invoke(message, this);
        return Task.CompletedTask;
    }

    public Task<WebSocketMessage> ReceiveAsync()
    {
        lock (_lock)
        {
            if (_queue.Count > 0)
            {
                return Task.FromResult(_queue.Dequeue());
            }
            if (_isClosed)
            {
                return Task.FromException<WebSocketMessage>(new WebSocketClosedException("closed: 1006"));
            }
            _waiter = new TaskCompletionSource<WebSocketMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _waiter.Task;
        }
    }

    /// <summary>The server sends a text message.</summary>
    public void Push(string text)
    {
        TaskCompletionSource<WebSocketMessage>? waiter;
        lock (_lock)
        {
            waiter = _waiter;
            _waiter = null;
            if (waiter is null)
            {
                _queue.Enqueue(new WebSocketMessage.Text(text));
            }
        }
        waiter?.TrySetResult(new WebSocketMessage.Text(text));
    }

    /// <summary>The network drops: the next receive fails.</summary>
    public void Drop()
    {
        TaskCompletionSource<WebSocketMessage>? waiter;
        lock (_lock)
        {
            _isClosed = true;
            waiter = _waiter;
            _waiter = null;
        }
        waiter?.TrySetException(new WebSocketClosedException("closed: 1006"));
    }

    public void Abandon() => Drop();

    /// <summary>The connection died and nothing has noticed yet: the next send fails, a receive still waits.</summary>
    public void FailSends()
    {
        lock (_lock)
        {
            _sendsFail = true;
        }
    }
}

public sealed class FakeWebSocketConnector : IWebSocketConnector
{
    private readonly Lock _lock = new();
    private readonly List<FakeWebSocketConnection> _opened = [];
    private int _failingConnects;

    /// <summary>Runs on every new connection before it is returned, to script the server.</summary>
    public Action<FakeWebSocketConnection, int>? Configure { get; set; }

    /// <summary>Awaited before a connection is made: a slow network the test controls.</summary>
    public Func<Task>? BeforeConnect { get; set; }

    public int FailingConnects
    {
        set
        {
            lock (_lock)
            {
                _failingConnects = value;
            }
        }
    }

    public IReadOnlyList<FakeWebSocketConnection> Connections
    {
        get
        {
            lock (_lock)
            {
                return [.. _opened];
            }
        }
    }

    public async Task<IWebSocketConnection> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers)
    {
        if (BeforeConnect is { } before)
        {
            await before();
        }
        var connection = new FakeWebSocketConnection(url, headers);
        int index;
        lock (_lock)
        {
            if (_failingConnects > 0)
            {
                _failingConnects -= 1;
                throw new WebSocketClosedException("refused");
            }
            _opened.Add(connection);
            index = _opened.Count - 1;
        }
        Configure?.Invoke(connection, index);
        return connection;
    }
}
