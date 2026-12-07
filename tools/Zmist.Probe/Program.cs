using System.Globalization;
using Zmist.Core.AudioCapture;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Keys;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcript;
using Zmist.Core.Transcription;
using Zmist.Probe;
using Zmist.Windows.Audio;

// Zmist.Probe: listens to the microphone and to the call audio for 15 seconds and prints how loud each
// channel was in each second. With --soniox-key it also prints what Soniox heard. Nothing is stored.
var seconds = 15;
string? sonioxKey = null;
for (var index = 0; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--seconds" when index + 1 < args.Length && int.TryParse(args[index + 1], CultureInfo.InvariantCulture, out var asked) && asked > 0:
            seconds = asked;
            index++;
            break;
        case "--soniox-key" when index + 1 < args.Length:
            sonioxKey = args[index + 1];
            index++;
            break;
        default:
            Console.WriteLine("Usage: Zmist.Probe [--seconds 15] [--soniox-key KEY]");
            return 2;
    }
}

Console.WriteLine($"Zmist.Probe: {seconds} s of the microphone (me) and of the default playback device (them).");
Console.WriteLine("Speak, and play a video or a call with a voice. Nothing is saved.");
Console.WriteLine();

var meter = new LevelMeter();
var clock = new ContinuousTimeSource();
using var microphone = await WindowsDefaultDevice.CreateAsync(Speaker.Me);
using var playback = await WindowsDefaultDevice.CreateAsync(Speaker.Them);
microphone.Changed += (_, _) => Console.WriteLine("  (the default microphone changed: following it)");
playback.Changed += (_, _) => Console.WriteLine("  (the default playback device changed: following it)");
IAudioSource[] sources =
[
    new MeteredSource(new DeviceFollowingSource(microphone, clock), meter),
    new MeteredSource(new DeviceFollowingSource(playback, clock), meter),
];

var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
Task listening = sonioxKey is null ? ListenAsync(sources, stop.Token) : TranscribeAsync(sources, sonioxKey, () => playback.PlaysOnLoudspeakers, stop.Token);
var started = clock.Now();
for (var second = 0; second < seconds; second++)
{
    await Task.Delay(started + TimeSpan.FromSeconds(second + 1) - clock.Now());
    Console.WriteLine($"{second + 1,3} s   me: {meter.Describe(Speaker.Me, second)}   them: {meter.Describe(Speaker.Them, second)}");
}
await listening;
Console.WriteLine();
Console.WriteLine($"Playback device: {(playback.PlaysOnLoudspeakers ? "loudspeakers — Zmist mutes the microphone while the other side sounds" : "headphones (or unknown) — the microphone is never muted")}.");
Console.WriteLine("Check: 'me' shows a voice when you speak; 'them' shows a voice while the other side or a video speaks.");
Console.WriteLine("'no sound delivered' on 'them' only while nothing plays is normal.");
return 0;

static async Task ListenAsync(IReadOnlyList<IAudioSource> sources, CancellationToken stop)
{
    var reading = new List<Task>();
    foreach (var source in sources)
    {
        try
        {
            var chunks = await source.StartAsync(stop);
            reading.Add(Task.Run(() => DrainAsync(chunks), CancellationToken.None));
        }
        catch (AudioCaptureException error)
        {
            Console.WriteLine($"  {source.Channel}: cannot start — {Advice(error.Failure)} ({error.Message})");
        }
    }
    await stop.WaitUntilCanceledAsync();
    foreach (var source in sources)
    {
        await source.StopAsync();
    }
    await Task.WhenAll(reading);
}

static async Task DrainAsync(IAsyncEnumerable<AudioChunk> chunks)
{
    // The meter sees every chunk on its way; without Soniox nothing else reads them.
    await using var enumerator = chunks.GetAsyncEnumerator();
    while (await enumerator.MoveNextAsync())
    {
        continue;
    }
}

static async Task TranscribeAsync(IReadOnlyList<IAudioSource> sources, string key, Func<bool> loudspeakers, CancellationToken stop)
{
    using var database = AppDatabase.InMemory();
    var space = await new DatabaseSpaceStore(database).InsertSpaceAsync(new Space { Name = "Probe", Icon = SpaceIcon.Book });
    var conversation = await new DatabaseConversationStore(database).StartConversationAsync(space.Id!.Value, "", DateTimeOffset.UtcNow, recordOnly: false);
    var vault = new InMemoryKeyVault(new Dictionary<SecretKind, string> { [SecretKind.SonioxApiKey] = SecretFormatting.CleanedKey(key) });
    var session = new RecordingSession(
        new RecordingSession.Dependencies(sources, new SonioxSpeechProvider(vault, new ClientWebSocketConnector()), new DatabaseUtteranceStore(database),
            new DatabaseUsageRecorder(database), loudspeakers),
        conversation.Id!.Value, DateTimeOffset.UtcNow, new SpeechContext());
    var printing = Task.Run(async () =>
    {
        await foreach (var update in session.Updates)
        {
            switch (update)
            {
                case RecordingUpdate.Stored stored:
                    Console.WriteLine($"        [{stored.Message.Speaker}] {stored.Message.Text}");
                    break;
                case RecordingUpdate.Problem problem:
                    Console.WriteLine($"        problem: {problem.Kind}");
                    break;
            }
        }
    }, CancellationToken.None);
    try
    {
        await session.StartAsync();
    }
    catch (Exception error) when (error is AudioCaptureException or SpeechException)
    {
        Console.WriteLine($"  cannot start: {error.Message}");
        return;
    }
    await stop.WaitUntilCanceledAsync();
    await session.StopAsync();
    await printing;
}

static string Advice(AudioCaptureFailure failure) => failure switch
{
    AudioCaptureFailure.PermissionMissing => "turn on Settings › Privacy & security › Microphone › «Let desktop apps access your microphone»",
    AudioCaptureFailure.NoDevice => "no such device; check Settings › System › Sound",
    AudioCaptureFailure.FormatNotSupported => "the device's format is not supported",
    _ => "Windows refused",
};

internal static class CancellationTokens
{
    public static Task WaitUntilCanceledAsync(this CancellationToken token)
    {
        var done = new TaskCompletionSource();
        token.Register(() => done.TrySetResult());
        return done.Task;
    }
}
