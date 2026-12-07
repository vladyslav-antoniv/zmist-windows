using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcription;

namespace Zmist.Core.Transcript;

/// <summary>A finished utterance, ready to store. <c>Start</c> and <c>End</c> are on the recording's clock.</summary>
public sealed record FinalUtterance(Speaker Speaker, string Text, TimeSpan Start, TimeSpan End);

/// <summary>
/// Turns both channels' speech events into chat rows (1.0 spec §2.4). Final words collect into
/// the open utterance of their channel; an endpoint closes it. A closed utterance that follows the
/// previous one of the same channel within <see cref="Budgets.UtteranceMergeGap"/>, with nobody
/// else in between, is merged into it instead of starting a new bubble. Provisional words are
/// shown live and never stored.
/// </summary>
public sealed class UtteranceAssembler(DateTimeOffset recordingStart)
{
    public abstract record Output
    {
        private Output()
        {
        }

        public sealed record Live(LiveUtterance? Line, Speaker Channel) : Output;

        public sealed record Insert(FinalUtterance Utterance) : Output;

        /// <summary>Replace the last stored utterance with this longer one.</summary>
        public sealed record ExtendLast(FinalUtterance Utterance) : Output;
    }

    private sealed class OpenUtterance
    {
        public List<SpeechToken> Finals { get; } = [];
        public IReadOnlyList<SpeechToken> Provisional { get; set; } = [];
    }

    private readonly Dictionary<Speaker, OpenUtterance> _open = [];
    private FinalUtterance? _lastStored;

    public IReadOnlyList<Output> Handle(SpeechEvent speechEvent, Speaker channel)
    {
        switch (speechEvent)
        {
            case SpeechEvent.Tokens tokens:
                if (!_open.TryGetValue(channel, out var utterance))
                {
                    utterance = new OpenUtterance();
                    _open[channel] = utterance;
                }
                utterance.Finals.AddRange(tokens.Final);
                utterance.Provisional = tokens.Provisional;
                return [new Output.Live(LiveLine(channel), channel)];
            case SpeechEvent.UtteranceEnded:
                return Close(channel);
            default:
                return [];
        }
    }

    /// <summary>The stream ended: what is final is stored, guesses are dropped.</summary>
    public IReadOnlyList<Output> CloseAll() => [.. Close(Speaker.Them), .. Close(Speaker.Me)];

    private List<Output> Close(Speaker channel)
    {
        _open.Remove(channel, out var utterance);
        var finals = utterance?.Finals ?? [];
        var text = Joined(finals);
        if (text.Length == 0 || finals.Count == 0)
        {
            return [new Output.Live(null, channel)];
        }
        var finished = new FinalUtterance(channel, text, finals[0].Start, finals[^1].End);
        if (_lastStored is { } previous && previous.Speaker == channel && finished.Start - previous.End <= Budgets.UtteranceMergeGap)
        {
            var merged = new FinalUtterance(channel, previous.Text + " " + text, previous.Start, finished.End);
            _lastStored = merged;
            return [new Output.ExtendLast(merged), new Output.Live(null, channel)];
        }
        _lastStored = finished;
        return [new Output.Insert(finished), new Output.Live(null, channel)];
    }

    private LiveUtterance? LiveLine(Speaker channel)
    {
        if (!_open.TryGetValue(channel, out var utterance))
        {
            return null;
        }
        var all = utterance.Finals.Concat(utterance.Provisional).ToList();
        var text = Joined(all);
        if (text.Length == 0 || all.Count == 0)
        {
            return null;
        }
        return new LiveUtterance(channel, text, recordingStart + all[0].Start);
    }

    public static string Joined(IEnumerable<SpeechToken> tokens) => string.Concat(tokens.Select(token => token.Text)).Trim();
}
