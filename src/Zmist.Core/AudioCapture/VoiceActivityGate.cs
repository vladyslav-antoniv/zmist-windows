using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.AudioCapture;

/// <summary>
/// Decides which audio is worth sending: voice, with a little before and after it. Silence
/// stays on the computer (1.0 spec §2.3 «Soniox»).
/// <code>
///  closed ──voice──▶ opening ──voice ≥ minimum──▶ open ──silence ≥ hangover──▶ closed
///    ▲                  │ silence (a click)          (emits SpeechEnded)
///    └──────────────────┘
/// </code>
/// </summary>
public sealed class VoiceActivityGate
{
    public abstract record Output
    {
        private Output()
        {
        }

        public sealed record Audio(AudioChunk Chunk) : Output;

        /// <summary>Voice stopped and the hangover passed: a good moment to finalize.</summary>
        public sealed record SpeechEnded : Output
        {
            public static SpeechEnded Instance { get; } = new();
        }
    }

    private sealed record Frame(short[] Samples, TimeSpan CapturedAt);

    private enum State
    {
        Closed,
        Opening,
        Open,
    }

    private readonly Speaker _channel;
    private readonly int _frameSamples;
    private readonly int _minimumVoiceFrames;
    private readonly int _preRollFrames;
    private readonly int _hangoverFrames;
    private State _state = State.Closed;
    private List<Frame> _opening = [];
    private int _silentFrames;
    private readonly List<Frame> _preRoll = [];
    private readonly List<short> _residual = [];
    private TimeSpan _residualStart;

    public VoiceActivityGate(Speaker channel)
    {
        _channel = channel;
        var frame = Budgets.GateFrameDuration.WholeMilliseconds();
        _frameSamples = (int)(Budgets.AudioSampleRate * frame / 1_000);
        _minimumVoiceFrames = (int)(Budgets.GateMinimumVoice.WholeMilliseconds() / frame);
        _preRollFrames = (int)(Budgets.GatePreRoll.WholeMilliseconds() / frame);
        _hangoverFrames = (int)(Budgets.GateHangover.WholeMilliseconds() / frame);
    }

    /// <summary>Feeds captured audio; returns what to send, in order.</summary>
    public IReadOnlyList<Output> Process(AudioChunk chunk)
    {
        if (_residual.Count == 0)
        {
            _residualStart = chunk.CapturedAt;
        }
        _residual.AddRange(chunk.Samples);
        var sent = new List<Frame>();
        var outputs = new List<Output>();
        while (_residual.Count >= _frameSamples)
        {
            var frame = new Frame([.. _residual.GetRange(0, _frameSamples)], _residualStart);
            _residual.RemoveRange(0, _frameSamples);
            _residualStart += Budgets.GateFrameDuration;
            if (Step(frame, sent))
            {
                outputs.AddRange(Merged(sent));
                sent.Clear();
                outputs.Add(Output.SpeechEnded.Instance);
            }
        }
        outputs.AddRange(Merged(sent));
        return outputs;
    }

    /// <summary>Advances the state by one frame. Returns true when speech just ended.</summary>
    private bool Step(Frame frame, List<Frame> sent)
    {
        var voiced = IsVoiced(frame.Samples);
        switch (_state)
        {
            case State.Closed:
                if (voiced)
                {
                    _state = State.Opening;
                    _opening = [frame];
                    if (_minimumVoiceFrames <= 1)
                    {
                        Open(_opening, sent);
                    }
                }
                else
                {
                    Remember(frame);
                }
                break;
            case State.Opening:
                _opening.Add(frame);
                if (!voiced)
                {
                    _opening.ForEach(Remember);
                    _opening = [];
                    _state = State.Closed;
                }
                else if (_opening.Count >= _minimumVoiceFrames)
                {
                    Open(_opening, sent);
                }
                break;
            case State.Open:
                sent.Add(frame);
                _silentFrames = voiced ? 0 : _silentFrames + 1;
                if (_silentFrames >= _hangoverFrames)
                {
                    _state = State.Closed;
                    return true;
                }
                break;
        }
        return false;
    }

    private void Open(List<Frame> frames, List<Frame> sent)
    {
        sent.AddRange(_preRoll);
        sent.AddRange(frames);
        _preRoll.Clear();
        _opening = [];
        _silentFrames = 0;
        _state = State.Open;
    }

    private void Remember(Frame frame)
    {
        _preRoll.Add(frame);
        if (_preRoll.Count > _preRollFrames)
        {
            _preRoll.RemoveRange(0, _preRoll.Count - _preRollFrames);
        }
    }

    /// <summary>Consecutive frames become one chunk; a gap starts a new one.</summary>
    private List<Output> Merged(List<Frame> frames)
    {
        var outputs = new List<Output>();
        var samples = new List<short>();
        TimeSpan? start = null;
        TimeSpan? expectedNext = null;
        foreach (var frame in frames)
        {
            if (expectedNext is { } expected && frame.CapturedAt != expected && start is { } begin)
            {
                outputs.Add(new Output.Audio(new AudioChunk(_channel, [.. samples], begin)));
                samples.Clear();
                start = null;
            }
            start ??= frame.CapturedAt;
            samples.AddRange(frame.Samples);
            expectedNext = frame.CapturedAt + Budgets.GateFrameDuration;
        }
        if (start is { } first && samples.Count > 0)
        {
            outputs.Add(new Output.Audio(new AudioChunk(_channel, [.. samples], first)));
        }
        return outputs;
    }

    public static bool IsVoiced(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty)
        {
            return false;
        }
        var sumOfSquares = 0.0;
        foreach (var sample in samples)
        {
            sumOfSquares += (double)sample * sample;
        }
        var rms = Math.Sqrt(sumOfSquares / samples.Length);
        if (rms <= 0)
        {
            return false;
        }
        var dbfs = 20 * Math.Log10(rms / short.MaxValue);
        return dbfs > Budgets.GateVoiceThresholdDbfs;
    }
}
