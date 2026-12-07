using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Zmist.Core.AudioCapture;
using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;
using Zmist.Core.Tests.Support;
using static Zmist.Core.Tests.Support.Waiting;

namespace Zmist.Core.Tests.AudioCapture;

/// <summary>A device that delivers what the test writes, at 16 kHz mono, so samples pass unchanged.</summary>
public sealed class FakeCaptureDevice(string name) : ICaptureDevice
{
    private readonly Channel<byte[]> _buffers = Channel.CreateUnbounded<byte[]>();

    public string Name { get; } = name;
    public bool IsDisposed { get; private set; }
    public CaptureFormat Format { get; } = new(Budgets.AudioSampleRate, 1, SampleEncoding.Int16);

    /// <summary>Delivers a buffer of <paramref name="count"/> samples of <paramref name="value"/>.</summary>
    public void Deliver(short value, int count = 160)
    {
        var bytes = new byte[count * 2];
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2), value);
        }
        _buffers.Writer.TryWrite(bytes);
    }

    public void Fail() => _buffers.Writer.TryComplete(new AudioCaptureException(AudioCaptureFailure.SystemCallFailed, "device invalidated"));

    public async IAsyncEnumerable<byte[]> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var buffer in _buffers.Reader.ReadAllAsync(cancellationToken))
        {
            yield return buffer;
        }
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        _buffers.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Opens the devices it is given, in order; an exception in the list is a failed open.</summary>
public sealed class FakeDefaultDevice(params object[] opens) : IDefaultDevice
{
    private readonly Queue<object> _opens = new(opens);
    private int _openCount;

    public Speaker Channel => Speaker.Me;
    public int OpenCount => Volatile.Read(ref _openCount);

    public event EventHandler? Changed;

    public void Move() => Changed?.Invoke(this, EventArgs.Empty);

    public Task<ICaptureDevice> OpenAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _openCount);
        object next;
        lock (_opens)
        {
            next = _opens.Count > 0 ? _opens.Dequeue() : new AudioCaptureException(AudioCaptureFailure.NoDevice, "no more devices");
        }
        return next is ICaptureDevice device ? Task.FromResult(device) : Task.FromException<ICaptureDevice>((Exception)next);
    }
}

public class DeviceFollowingSourceTests
{
    private static AudioCaptureException NoDevice() => new(AudioCaptureFailure.NoDevice, "gone");

    private sealed class Reader
    {
        public EventLog<short> FirstSamples { get; } = new();
        public Task Ended { get; private set; } = Task.CompletedTask;

        public static async Task<Reader> StartAsync(DeviceFollowingSource source)
        {
            var reader = new Reader();
            var chunks = await source.StartAsync();
            reader.Ended = Task.Run(async () =>
            {
                await foreach (var chunk in chunks)
                {
                    reader.FirstSamples.Append(chunk.Samples[0]);
                }
            });
            return reader;
        }
    }

    [Fact]
    public async Task AMoveOfTheDefaultDeviceIsFollowedAndTheOldOneIsClosed()
    {
        var (first, second) = (new FakeCaptureDevice("A"), new FakeCaptureDevice("B"));
        var device = new FakeDefaultDevice(first, second);
        var source = new DeviceFollowingSource(device, new ManualTimeSource());
        var reader = await Reader.StartAsync(source);
        first.Deliver(1);
        await WaitUntil(() => reader.FirstSamples.All.Count == 1);
        device.Move();
        await WaitUntil(() => device.OpenCount == 2);
        first.Deliver(9);
        second.Deliver(2);
        await WaitUntil(() => reader.FirstSamples.All.Count == 2);
        Assert.Equal([1, 2], reader.FirstSamples.All);
        Assert.True(first.IsDisposed);
        await source.StopAsync();
        Assert.True(second.IsDisposed);
    }

    [Fact]
    public async Task AFailedRestartIsTriedOnceMoreAfterOneSecond()
    {
        var (first, third) = (new FakeCaptureDevice("A"), new FakeCaptureDevice("C"));
        var device = new FakeDefaultDevice(first, NoDevice(), third);
        var clock = new ManualTimeSource();
        var source = new DeviceFollowingSource(device, clock);
        var reader = await Reader.StartAsync(source);
        device.Move();
        await WaitUntil(() => clock.SleeperCount == 1);
        Assert.Equal(2, device.OpenCount);
        clock.Advance(Budgets.MicrophoneRestartRetryDelay);
        await WaitUntil(() => device.OpenCount == 3);
        third.Deliver(3);
        await WaitUntil(() => reader.FirstSamples.All.Count == 1);
        Assert.Equal([3], reader.FirstSamples.All);
        Assert.False(reader.Ended.IsCompleted);
        await source.StopAsync();
    }

    [Fact]
    public async Task TwoFailedRestartsEndTheChannelSoTheBannerShows()
    {
        var device = new FakeDefaultDevice(new FakeCaptureDevice("A"), NoDevice(), NoDevice());
        var clock = new ManualTimeSource();
        var reader = await Reader.StartAsync(new DeviceFollowingSource(device, clock));
        device.Move();
        await WaitUntil(() => clock.SleeperCount == 1);
        clock.Advance(Budgets.MicrophoneRestartRetryDelay);
        await reader.Ended.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, device.OpenCount);
    }

    [Fact]
    public async Task AStopDuringTheRetryWaitOpensNothingMore()
    {
        var device = new FakeDefaultDevice(new FakeCaptureDevice("A"), NoDevice(), new FakeCaptureDevice("C"));
        var clock = new ManualTimeSource();
        var source = new DeviceFollowingSource(device, clock);
        var reader = await Reader.StartAsync(source);
        device.Move();
        await WaitUntil(() => clock.SleeperCount == 1);
        await source.StopAsync();
        clock.Advance(Budgets.MicrophoneRestartRetryDelay);
        await reader.Ended.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, device.OpenCount);
    }

    [Fact]
    public async Task AMoveDuringTheRetryWaitStartsTheCountAgain()
    {
        var last = new FakeCaptureDevice("D");
        var device = new FakeDefaultDevice(new FakeCaptureDevice("A"), NoDevice(), NoDevice(), last);
        var clock = new ManualTimeSource();
        var source = new DeviceFollowingSource(device, clock);
        var reader = await Reader.StartAsync(source);
        device.Move();
        await WaitUntil(() => clock.SleeperCount == 1);
        device.Move();
        await WaitUntil(() => device.OpenCount == 3 && clock.SleeperCount == 1);
        Assert.False(reader.Ended.IsCompleted);
        clock.Advance(Budgets.MicrophoneRestartRetryDelay);
        await WaitUntil(() => device.OpenCount == 4);
        last.Deliver(4);
        await WaitUntil(() => reader.FirstSamples.All.Count == 1);
        Assert.Equal([4], reader.FirstSamples.All);
        await source.StopAsync();
    }

    [Fact]
    public async Task ADeviceThatFailsIsReplacedByTheNewDefault()
    {
        var (first, second) = (new FakeCaptureDevice("A"), new FakeCaptureDevice("B"));
        var device = new FakeDefaultDevice(first, second);
        var source = new DeviceFollowingSource(device, new ManualTimeSource());
        var reader = await Reader.StartAsync(source);
        first.Fail();
        await WaitUntil(() => device.OpenCount == 2);
        second.Deliver(5);
        await WaitUntil(() => reader.FirstSamples.All.Count == 1);
        Assert.Equal([5], reader.FirstSamples.All);
        await source.StopAsync();
    }

    [Fact]
    public async Task AMoveBeforeStartIsNotAMoveOfTheCapture()
    {
        var first = new FakeCaptureDevice("A");
        var device = new FakeDefaultDevice(first, new FakeCaptureDevice("B"));
        var source = new DeviceFollowingSource(device, new ManualTimeSource());
        device.Move();
        var reader = await Reader.StartAsync(source);
        first.Deliver(1);
        await WaitUntil(() => reader.FirstSamples.All.Count == 1);
        Assert.Equal(1, device.OpenCount);
        await source.StopAsync();
    }

    [Fact]
    public async Task ChunksCarryTheTimeTheyWereCaptured()
    {
        var first = new FakeCaptureDevice("A");
        var clock = new ManualTimeSource();
        var source = new DeviceFollowingSource(new FakeDefaultDevice(first), clock);
        var chunks = await source.StartAsync();
        clock.Advance(TimeSpan.FromSeconds(2));
        first.Deliver(1, count: 1_600);
        await using var enumerator = chunks.GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(TimeSpan.FromSeconds(1.9), enumerator.Current.CapturedAt);
        await source.StopAsync();
    }
}
