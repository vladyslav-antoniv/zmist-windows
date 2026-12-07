using System.Threading.Channels;
using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcription;

/// <summary>
/// Replays a written conversation as if two people were speaking: words appear as guesses, then
/// become final. For the demo mode and UI tests; it ignores the audio it is sent.
/// </summary>
public sealed class ScriptedSpeechProvider(IReadOnlyList<ScriptedSpeechProvider.Line> lines, ITimeSource? time = null, TimeSpan? wordInterval = null)
    : ISpeechProvider
{
    public sealed record Line(Speaker Speaker, string Text)
    {
        public TimeSpan PauseBefore { get; init; } = TimeSpan.FromSeconds(2);
    }

    private readonly ITimeSource _time = time ?? new ContinuousTimeSource();
    private readonly TimeSpan _wordInterval = wordInterval ?? TimeSpan.FromMilliseconds(250);

    public Task<ISpeechStream> OpenStreamAsync(Speaker channel, SpeechContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<ISpeechStream>(new ScriptedSpeechStream(lines, channel, _time, _wordInterval));
}

public sealed class ScriptedSpeechStream : ISpeechStream
{
    private readonly Channel<SpeechEvent> _events = Channel.CreateUnbounded<SpeechEvent>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _player;

    public ScriptedSpeechStream(IReadOnlyList<ScriptedSpeechProvider.Line> lines, Speaker channel, ITimeSource time, TimeSpan wordInterval)
    {
        _player = Task.Run(() => PlayAsync(lines, channel, time, wordInterval, _stop.Token));
    }

    public IAsyncEnumerable<SpeechEvent> Events => _events.Reader.ReadAllAsync(CancellationToken.None);

    private async Task PlayAsync(IReadOnlyList<ScriptedSpeechProvider.Line> lines, Speaker channel, ITimeSource time, TimeSpan wordInterval, CancellationToken stop)
    {
        try
        {
            foreach (var line in lines)
            {
                await time.SleepAsync(line.PauseBefore, stop);
                var words = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (line.Speaker != channel)
                {
                    await time.SleepAsync(wordInterval * words.Length, stop);
                    continue;
                }
                var spoken = new List<SpeechToken>();
                foreach (var word in words)
                {
                    var at = time.Now();
                    spoken.Add(new SpeechToken((spoken.Count == 0 ? "" : " ") + word, at, at + wordInterval, IsFinal: false));
                    _events.Writer.TryWrite(new SpeechEvent.Tokens([], [.. spoken]));
                    await time.SleepAsync(wordInterval, stop);
                }
                _events.Writer.TryWrite(new SpeechEvent.Tokens([.. spoken.Select(token => token with { IsFinal = true })], []));
                _events.Writer.TryWrite(SpeechEvent.UtteranceEnded.Instance);
            }
        }
        catch (OperationCanceledException)
        {
            // «Stop» ends the script early.
        }
        finally
        {
            _events.Writer.TryComplete();
        }
    }

    public Task SendAsync(AudioChunk chunk) => Task.CompletedTask;

    public Task FinalizePendingAsync() => Task.CompletedTask;

    public async Task FinishAsync()
    {
        await _stop.CancelAsync();
        await _player;
    }
}
