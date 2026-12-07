using Zmist.Core.Answers;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.Spaces;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcript;

/// <summary>
/// Screen 6 «During a call»: the chat, the live lines, the problems. State is read through
/// snapshots; <see cref="Changed"/> tells the window to read again (it may fire on any thread).
/// </summary>
public sealed class ConversationModel(Conversation conversation, IConversationStore store, string otherSideLabel, bool recordOnly = false)
{
    private readonly Lock _state = new();
    private readonly List<StoredMessage> _messages = [];
    private readonly Dictionary<Speaker, LiveUtterance> _live = [];
    private readonly List<RecordingProblem> _problems = [];
    private RecordingSession? _session;
    private Task? _listener;
    private int _channels;
    private bool _isRecording;
    private bool _heardOtherSide;
    private PendingImage? _pendingImage;

    public Conversation Conversation { get; } = conversation;
    /// <summary>"Record only": no automatic paid requests, keys still answer.</summary>
    public bool RecordOnly { get; } = recordOnly;
    /// <summary>The space's name for the other side, shown above their lines.</summary>
    public string OtherSideLabel { get; } = otherSideLabel;
    /// <summary>Quick and detailed answers for this conversation.</summary>
    public AnswerCoordinator? Answers { get; set; }
    public string? LoadError { get; private set; }

    public event Action? Changed;

    public IReadOnlyList<StoredMessage> Messages => Read(() => (IReadOnlyList<StoredMessage>)[.. _messages]);

    public IReadOnlyList<RecordingProblem> Problems => Read(() => (IReadOnlyList<RecordingProblem>)[.. _problems]);

    public bool IsRecording => Read(() => _isRecording);

    public PendingImage? PendingImage => Read(() => _pendingImage);

    /// <summary>Live lines in the order the chat shows them: the other side first.</summary>
    public IReadOnlyList<LiveUtterance> LiveLines => Read(() =>
        (IReadOnlyList<LiveUtterance>)new[] { Speaker.Them, Speaker.Me }.Where(_live.ContainsKey).Select(speaker => _live[speaker]).ToList());

    public TimeSpan Elapsed(DateTimeOffset now)
    {
        var end = Conversation.EndedAt ?? (IsRecording ? now : Messages.LastOrDefault()?.EndedAt ?? Conversation.StartedAt);
        var elapsed = end - Conversation.StartedAt;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    /// <summary>Transcription so far: Soniox bills every open stream for its whole duration.</summary>
    public Money TranscriptionCost(DateTimeOffset now) =>
        IsRecording ? Pricing.TranscriptionPrice(Elapsed(now).WholeMilliseconds()) * Read(() => _channels) : Money.Zero;

    /// <summary>Money spent in this conversation: everything logged, plus the open streams. Null while the log is unread.</summary>
    public Money? TotalCost(DateTimeOffset now) => Answers?.Breakdown is { } breakdown ? breakdown.Total + TranscriptionCost(now) : null;

    public async Task LoadHistoryAsync()
    {
        if (Conversation.Id is not { } id)
        {
            return;
        }
        try
        {
            var messages = await store.MessagesAsync(id);
            Mutate(() =>
            {
                _messages.Clear();
                _messages.AddRange(messages);
                LoadError = null;
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A history that cannot be read is an error on screen, never an empty chat.
            Mutate(() => LoadError = error.Message);
        }
    }

    public void Attach(RecordingSession session, int channels)
    {
        Mutate(() =>
        {
            _session = session;
            _channels = channels;
            _isRecording = true;
        });
        _listener = Task.Run(async () =>
        {
            await foreach (var update in session.Updates)
            {
                Apply(update);
            }
            Mutate(() => _isRecording = false);
        });
    }

    public async Task StopRecordingAsync(DateTimeOffset now)
    {
        var session = Read(() => _session);
        if (session is null)
        {
            return;
        }
        await session.StopAsync();
        if (_listener is { } listener)
        {
            await listener;
        }
        Mutate(() =>
        {
            _session = null;
            _isRecording = false;
        });
        if (Conversation.Id is { } id)
        {
            try
            {
                await store.EndConversationAsync(id, now);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Report(new RecordingProblem.Storage(error.Message));
            }
        }
    }

    /// <summary>Enter (quick) or Ctrl+Enter (detailed) in the input field.</summary>
    public async Task AskTypedAsync(AnswerKind kind, string draft, DateTimeOffset now)
    {
        var text = draft.Trim();
        if (text.Length == 0 || Answers is not { } answers || Conversation.Id is not { } id)
        {
            return;
        }
        var press = new KeyPress(kind, new KeyPressOrigin.Typed(text), now);
        Mutate(() => _messages.Add(new StoredMessage { ConversationId = id, Kind = MessageKind.TypedQuestion, Text = text, StartedAt = now, EndedAt = now }));
        await answers.HandleAsync(press, TakePendingImage);
    }

    /// <summary>The hotkeys and the call buttons: answer what is being discussed.</summary>
    public Task AskFromHotkeyAsync(AnswerKind kind, DateTimeOffset now) =>
        Answers?.HandleAsync(new KeyPress(kind, KeyPressOrigin.Hotkey.Instance, now), TakePendingImage, LiveLines) ?? Task.CompletedTask;

    /// <summary>
    /// A screenshot or pasted picture only attaches itself; the answer is a separate key (§1.1). It is
    /// saved in <c>shots\</c> with an attachment row first; a failed save is a problem in the chat.
    /// </summary>
    public async Task AttachImageAsync(PendingImage image, AttachmentKind kind, MaterialFolders folders)
    {
        if (Conversation.Id is not { } id)
        {
            return;
        }
        var path = $"shots/{id}-{Guid.NewGuid():N}.jpg";
        try
        {
            folders.Write(image.Original.Jpeg, path);
            var attachmentId = await store.InsertAttachmentAsync(new Attachment
            {
                ConversationId = id, Kind = kind, Path = path, PixelWidth = image.Original.PixelWidth, PixelHeight = image.Original.PixelHeight,
            });
            Mutate(() => _pendingImage = image with { AttachmentId = attachmentId });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Report(new RecordingProblem.Storage(error.Message));
        }
    }

    public void DiscardPendingImage() => Mutate(() => _pendingImage = null);

    private PendingImage? TakePendingImage()
    {
        PendingImage? taken = null;
        Mutate(() =>
        {
            taken = _pendingImage;
            _pendingImage = null;
        });
        return taken;
    }

    /// <summary>
    /// The floating panel (screen 10): the question, and the words to say — the latest answer's
    /// <c>SAY:</c> part, or its main part until that is written, without page tags. Before any
    /// answer, the question is the line a hotkey would answer now.
    /// </summary>
    public (string? Question, string? Answer) FloatingLines
    {
        get
        {
            var card = Answers?.Cards.LastOrDefault();
            var asked = card is { Question.Length: > 0 } ? card.Question : null;
            var question = asked ?? ConversationWindow.LastQuestion(Messages)?.Text;
            string? answer = null;
            if (card is not null)
            {
                var (main, spoken) = SpokenPart.Split(PageTagParser.VisibleText(card.Text));
                var shown = spoken ?? main;
                answer = shown.Length == 0 ? null : shown;
            }
            return (question, answer);
        }
    }

    public void Report(RecordingProblem problem) => Mutate(() =>
    {
        if (!_problems.Contains(problem))
        {
            _problems.Add(problem);
        }
    });

    /// <summary>The "check the sound" hint after 30 s with not one word from the other side; it goes away when they speak.</summary>
    public void CheckOtherSide(DateTimeOffset now)
    {
        if (IsRecording && !Read(() => _heardOtherSide) && now - Conversation.StartedAt >= Budgets.OtherSideSilenceHint)
        {
            Report(new RecordingProblem.OtherSideSilent());
        }
    }

    public void Apply(RecordingUpdate update) => Mutate(() =>
    {
        switch (update)
        {
            case RecordingUpdate.Live live:
                if (live.Line is null)
                {
                    _live.Remove(live.Channel);
                }
                else
                {
                    _live[live.Channel] = live.Line;
                }
                if (live.Channel == Speaker.Them && live.Line is { Text.Length: > 0 })
                {
                    OtherSideSpoke();
                }
                break;
            case RecordingUpdate.Stored stored:
                var message = stored.Message;
                if (message.Speaker == Speaker.Them)
                {
                    OtherSideSpoke();
                }
                if (message.Speaker == Speaker.Me && EchoDetector.IsEcho(message, _messages) && !_problems.Contains(new RecordingProblem.Echo()))
                {
                    _problems.Add(new RecordingProblem.Echo());
                }
                var index = stored.ReplacesLast ? _messages.FindLastIndex(each => each.Kind == MessageKind.Utterance && each.Speaker == message.Speaker) : -1;
                if (index >= 0)
                {
                    _messages[index] = message;
                }
                else
                {
                    _messages.Add(message);
                }
                break;
            case RecordingUpdate.Problem problem:
                if (!_problems.Contains(problem.Kind))
                {
                    _problems.Add(problem.Kind);
                }
                break;
            case RecordingUpdate.ProblemSolved solved:
                _problems.Remove(solved.Kind);
                break;
        }
    });

    private void OtherSideSpoke()
    {
        _heardOtherSide = true;
        _problems.Remove(new RecordingProblem.OtherSideSilent());
    }

    private T Read<T>(Func<T> read)
    {
        lock (_state)
        {
            return read();
        }
    }

    private void Mutate(Action change)
    {
        lock (_state)
        {
            change();
        }
        Changed?.Invoke();
    }
}
