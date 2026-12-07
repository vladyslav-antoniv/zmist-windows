using System.Globalization;
using System.Threading.Channels;
using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Diagnostics;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcription;

namespace Zmist.Core.Transcript;

/// <summary>
/// Runs one recording: two channels → gate → speech → utterances → database.
/// <code>
///  IAudioSource ─▶ VoiceActivityGate ─▶ ISpeechStream ─▶ events ─▶ UtteranceAssembler ─▶ TranscriptRecorder
/// </code>
/// </summary>
public sealed class RecordingSession
{
    /// <param name="SuppressesEcho">
    /// True while the computer plays through loudspeakers: without echo cancellation the microphone
    /// hears the other side, so it is muted while they sound. Asked for every chunk, because the
    /// playback device can change during the call (Windows 1.0 spec §2.1). Null: headphones.
    /// </param>
    public sealed record Dependencies(
        IReadOnlyList<IAudioSource> Sources, ISpeechProvider Speech, IUtteranceStore Utterances, IUsageRecorder Usage,
        Func<bool>? SuppressesEcho = null, TimeSpan? AudioArrivalDeadline = null);

    private bool IsSuppressingEcho => _dependencies.SuppressesEcho is { } suppressesEcho && suppressesEcho();

    private readonly SerialExecutor _actor = new();
    private readonly Channel<RecordingUpdate> _updates = Channel.CreateUnbounded<RecordingUpdate>();
    private readonly Dependencies _dependencies;
    private readonly long _conversationId;
    private readonly DateTimeOffset _recordingStart;
    private readonly SpeechContext _context;
    private readonly UtteranceAssembler _assembler;
    private TranscriptRecorder? _recorder;
    private readonly Dictionary<Speaker, ISpeechStream> _streams = [];
    private readonly List<Task> _tasks = [];
    private readonly CancellationTokenSource _watchdogs = new();
    private readonly HashSet<Speaker> _heardFrom = [];
    /// <summary>Until when the other side's sound is coming out of the loudspeakers.</summary>
    private TimeSpan _otherSideSoundsUntil;
    /// <summary>«Stop» can run while <see cref="StartAsync"/> waits; a channel that opens after it is closed again.</summary>
    private bool _isStopped;

    public RecordingSession(Dependencies dependencies, long conversationId, DateTimeOffset recordingStart, SpeechContext context)
    {
        _dependencies = dependencies;
        _conversationId = conversationId;
        _recordingStart = recordingStart;
        _context = context;
        _assembler = new UtteranceAssembler(recordingStart);
    }

    public IAsyncEnumerable<RecordingUpdate> Updates => _updates.Reader.ReadAllAsync(CancellationToken.None);

    private void Yield(RecordingUpdate update) => _updates.Writer.TryWrite(update);

    /// <summary>
    /// Starts every channel. A channel that cannot start is a problem shown in the chat; the other
    /// channel keeps going. Throws only when none starts.
    /// </summary>
    public Task StartAsync() => _actor.RunAsync(async () =>
    {
        _recorder = new TranscriptRecorder(_dependencies.Utterances, _conversationId, _recordingStart,
            error => Yield(new RecordingUpdate.Problem(new RecordingProblem.Storage(error.Message))));
        if (IsSuppressingEcho)
        {
            DebugLog.Write("recording: loudspeakers — the microphone is muted while the other side sounds");
        }
        Exception? lastError = null;
        foreach (var source in _dependencies.Sources)
        {
            if (_isStopped)
            {
                break;
            }
            try
            {
                await StartChannelAsync(source);
            }
            catch (Exception error) when (error is SpeechException or AudioCaptureException)
            {
                lastError = error;
                DebugLog.Write($"recording: channel {source.Channel} did not start: {error.GetType().Name}");
                Yield(new RecordingUpdate.Problem(ProblemFor(error, source.Channel)));
            }
        }
        if (_streams.Count == 0 && !_isStopped && lastError is not null)
        {
            throw lastError;
        }
    });

    private async Task StartChannelAsync(IAudioSource source)
    {
        var speech = await _dependencies.Speech.OpenStreamAsync(source.Channel, _context);
        if (_isStopped)
        {
            await speech.FinishAsync();
            return;
        }
        IAsyncEnumerable<AudioChunk> audio;
        try
        {
            audio = await source.StartAsync();
        }
        catch
        {
            // The stream is open and billed for every minute it stays open: without sound to send
            // it must be closed, not left running.
            await speech.FinishAsync();
            throw;
        }
        if (_isStopped)
        {
            await source.StopAsync();
            await speech.FinishAsync();
            return;
        }
        _streams[source.Channel] = speech;
        var channel = source.Channel;
        _tasks.Add(_actor.RunAsync(() => PumpAudioAsync(channel, audio, speech)));
        // A source that starts without an error and then delivers nothing would otherwise look
        // like a quiet room.
        if (source is not SilentAudioSource)
        {
            _ = _actor.RunAsync(() => ReportIfSilentAsync(channel, _watchdogs.Token));
        }
        _tasks.Add(_actor.RunAsync(async () =>
        {
            await foreach (var speechEvent in speech.Events)
            {
                await HandleAsync(speechEvent, channel);
            }
        }));
    }

    private async Task PumpAudioAsync(Speaker channel, IAsyncEnumerable<AudioChunk> audio, ISpeechStream speech)
    {
        var gate = new VoiceActivityGate(channel);
        var meter = new ChannelMeter(channel);
        await foreach (var chunk in audio)
        {
            if (meter.IsFirst)
            {
                AudioArrived(channel);
            }
            var heard = chunk;
            if (IsSuppressingEcho)
            {
                if (channel == Speaker.Them && VoiceActivityGate.IsVoiced(chunk.Samples))
                {
                    var until = chunk.CapturedAt + chunk.Duration + Budgets.LoudspeakerEchoTail;
                    _otherSideSoundsUntil = until > _otherSideSoundsUntil ? until : _otherSideSoundsUntil;
                }
                else if (channel == Speaker.Me && chunk.CapturedAt < _otherSideSoundsUntil)
                {
                    // Their voice from the loudspeakers, not the user's: silence instead.
                    heard = chunk with { Samples = new short[chunk.Samples.Length] };
                }
            }
            var sent = 0;
            foreach (var output in gate.Process(heard))
            {
                switch (output)
                {
                    case VoiceActivityGate.Output.Audio piece:
                        sent += piece.Chunk.Samples.Length;
                        await speech.SendAsync(piece.Chunk);
                        break;
                    case VoiceActivityGate.Output.SpeechEnded:
                        await speech.FinalizePendingAsync();
                        break;
                }
            }
            meter.Note(chunk, sent);
        }
        AudioEnded(channel);
    }

    private void AudioArrived(Speaker channel)
    {
        _heardFrom.Add(channel);
        DebugLog.Write($"audio {channel}: first chunk arrived");
    }

    /// <summary>A source ends its stream on «Stop», or when it gave up for good.</summary>
    private void AudioEnded(Speaker channel)
    {
        if (_isStopped)
        {
            return;
        }
        DebugLog.Write($"audio {channel}: the source stopped during the recording");
        Yield(new RecordingUpdate.Problem(channel == Speaker.Me ? new RecordingProblem.MicrophoneStopped() : new RecordingProblem.CallAudioStopped()));
    }

    private async Task ReportIfSilentAsync(Speaker channel, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_dependencies.AudioArrivalDeadline ?? Budgets.AudioArrivalDeadline, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_heardFrom.Contains(channel))
        {
            return;
        }
        DebugLog.Write($"audio {channel}: nothing arrived in {Budgets.AudioArrivalDeadline.TotalSeconds} s");
        Yield(new RecordingUpdate.Problem(new RecordingProblem.AudioCapture(channel, "No sound arrives from this source.")));
    }

    private async Task HandleAsync(SpeechEvent speechEvent, Speaker channel)
    {
        switch (speechEvent)
        {
            case SpeechEvent.Reconnecting:
                Yield(new RecordingUpdate.Problem(new RecordingProblem.TranscriptionReconnecting(channel)));
                break;
            case SpeechEvent.Reconnected:
                Yield(new RecordingUpdate.ProblemSolved(new RecordingProblem.TranscriptionReconnecting(channel)));
                break;
            case SpeechEvent.Failed failed:
                DebugLog.Write($"speech {channel}: failed: {failed.Error.GetType().Name}");
                Yield(new RecordingUpdate.Problem(new RecordingProblem.Transcription(failed.Error)));
                break;
            case SpeechEvent.AudioLost:
                Yield(new RecordingUpdate.Problem(new RecordingProblem.AudioLost(channel)));
                break;
            case SpeechEvent.StreamClosed closed:
                await RecordTranscriptionUsageAsync(closed.BilledDuration);
                break;
        }
        foreach (var output in _assembler.Handle(speechEvent, channel))
        {
            await ApplyAsync(output);
        }
    }

    private async Task ApplyAsync(UtteranceAssembler.Output output)
    {
        switch (output)
        {
            case UtteranceAssembler.Output.Live live:
                Yield(new RecordingUpdate.Live(live.Line, live.Channel));
                break;
            case UtteranceAssembler.Output.Insert or UtteranceAssembler.Output.ExtendLast:
                var utterance = output is UtteranceAssembler.Output.Insert insert ? insert.Utterance : ((UtteranceAssembler.Output.ExtendLast)output).Utterance;
                if (_recorder is not null)
                {
                    await _recorder.RecordAsync(output);
                }
                var message = new StoredMessage
                {
                    ConversationId = _conversationId,
                    Kind = MessageKind.Utterance,
                    Speaker = utterance.Speaker,
                    Text = utterance.Text,
                    StartedAt = _recordingStart + utterance.Start,
                    EndedAt = _recordingStart + utterance.End,
                };
                Yield(new RecordingUpdate.Stored(message, ReplacesLast: output is UtteranceAssembler.Output.ExtendLast));
                break;
        }
    }

    private async Task RecordTranscriptionUsageAsync(TimeSpan billed)
    {
        var milliseconds = billed.WholeMilliseconds();
        var entry = UsageEntry.Create(UsageStep.Transcription, SonioxEndpoints.RealtimeModel, DateTimeOffset.UtcNow, milliseconds,
            Pricing.TranscriptionPrice(milliseconds), audioMilliseconds: milliseconds, conversationId: _conversationId);
        try
        {
            await _dependencies.Usage.RecordUsageAsync(entry);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // An unlogged cost is a banner, never a silent zero (CLAUDE.md «Unknown ≠ zero»).
            Yield(new RecordingUpdate.Problem(new RecordingProblem.Storage(error.Message)));
        }
    }

    /// <summary>Stops capture, waits for the last words, stores the open utterances.</summary>
    public Task StopAsync() => _actor.RunAsync(async () =>
    {
        _isStopped = true;
        await _watchdogs.CancelAsync();
        foreach (var source in _dependencies.Sources)
        {
            await source.StopAsync();
        }
        foreach (var stream in _streams.Values.ToList())
        {
            await stream.FinishAsync();
        }
        foreach (var task in _tasks.ToList())
        {
            await task;
        }
        foreach (var output in _assembler.CloseAll())
        {
            await ApplyAsync(output);
        }
        _updates.Writer.TryComplete();
    });

    private static RecordingProblem ProblemFor(Exception error, Speaker channel) => error is SpeechException speech
        ? new RecordingProblem.Transcription(speech.Error)
        : new RecordingProblem.AudioCapture(channel, error.Message);

    /// <summary>Counts what one channel delivers, for the debug log. No sound is kept.</summary>
    private sealed class ChannelMeter(Speaker channel)
    {
        private int _chunks;
        private long _samples;
        private long _sentSamples;
        private int _peak;
        private TimeSpan _lastReport;

        public bool IsFirst => _chunks == 0;

        public void Note(AudioChunk chunk, int sent)
        {
            _chunks += 1;
            _samples += chunk.Samples.Length;
            _sentSamples += sent;
            foreach (var sample in chunk.Samples)
            {
                _peak = Math.Max(_peak, Math.Abs((int)sample));
            }
            if (chunk.CapturedAt - _lastReport < Budgets.DebugMeterInterval)
            {
                return;
            }
            _lastReport = chunk.CapturedAt;
            var level = _peak > 0 ? (int)(20 * Math.Log10((double)_peak / short.MaxValue)) : -120;
            DebugLog.Write(string.Create(CultureInfo.InvariantCulture,
                $"audio {channel}: {_chunks} chunks, {_samples / Budgets.AudioSampleRate} s captured, {_sentSamples / Budgets.AudioSampleRate} s sent to speech, loudest {level} dBFS"));
            _peak = 0;
        }
    }
}
