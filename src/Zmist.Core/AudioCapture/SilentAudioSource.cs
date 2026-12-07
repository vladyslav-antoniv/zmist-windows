using System.Threading.Channels;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.AudioCapture;

/// <summary>An audio source that delivers nothing, for the demo mode.</summary>
public sealed class SilentAudioSource(Speaker channel) : IAudioSource
{
    private readonly Lock _lock = new();
    private Channel<AudioChunk>? _chunks;

    public Speaker Channel { get; } = channel;

    public Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default)
    {
        var chunks = System.Threading.Channels.Channel.CreateUnbounded<AudioChunk>();
        lock (_lock)
        {
            _chunks = chunks;
        }
        return Task.FromResult(chunks.Reader.ReadAllAsync(CancellationToken.None));
    }

    public Task StopAsync()
    {
        lock (_lock)
        {
            _chunks?.Writer.TryComplete();
            _chunks = null;
        }
        return Task.CompletedTask;
    }
}
