using Zmist.Core.AudioCapture;
using Zmist.Core.Storage.Records;

namespace Zmist.Probe;

/// <summary>Passes a source's chunks on, and measures them on the way.</summary>
internal sealed class MeteredSource(IAudioSource source, LevelMeter meter) : IAudioSource
{
    public Speaker Channel => source.Channel;

    public async Task<IAsyncEnumerable<AudioChunk>> StartAsync(CancellationToken cancellationToken = default) =>
        Measure(await source.StartAsync(cancellationToken));

    public Task StopAsync() => source.StopAsync();

    private async IAsyncEnumerable<AudioChunk> Measure(IAsyncEnumerable<AudioChunk> chunks)
    {
        await foreach (var chunk in chunks)
        {
            meter.Add(chunk);
            yield return chunk;
        }
    }
}
