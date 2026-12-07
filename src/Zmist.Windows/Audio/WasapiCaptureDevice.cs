using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Zmist.Core.AudioCapture;

namespace Zmist.Windows.Audio;

/// <summary>
/// One WASAPI stream in shared mode, in the device's mix format: a microphone, or the loopback of a
/// playback device (Windows 1.0 spec §2.1). Loopback delivers nothing while nothing plays.
/// </summary>
internal sealed class WasapiCaptureDevice : ICaptureDevice
{
    private readonly MMDevice _device;
    private readonly WasapiRecorder _recorder;
    private readonly Channel<byte[]> _buffers = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private WasapiCaptureDevice(MMDevice device, WasapiRecorder recorder, CaptureFormat format)
    {
        _device = device;
        _recorder = recorder;
        Format = format;
        // The span is valid only inside the callback, on NAudio's capture thread: copied at once.
        _recorder.DataAvailable += (buffer, _, _, _) => _buffers.Writer.TryWrite(buffer.ToArray());
        _recorder.RecordingStopped += (_, stopped) => _buffers.Writer.TryComplete(stopped.Exception is null ? null : Failure(stopped.Exception, "capture"));
    }

    public CaptureFormat Format { get; }

    /// <summary>
    /// Opens and starts the stream. Call it on a thread-pool thread: NAudio raises its stop event on
    /// the synchronization context it was created on, and the UI thread must not carry audio.
    /// </summary>
    /// <remarks>Takes the device: it is released with the capture, or here when the start fails.</remarks>
    /// <exception cref="AudioCaptureException">Windows refused the device, or its format.</exception>
    public static ICaptureDevice Start(MMDevice device, bool loopback)
    {
        WasapiRecorder? recorder = null;
        var started = false;
        try
        {
            var builder = new WasapiRecorderBuilder().WithDevice(device);
            recorder = (loopback ? builder.WithLoopbackCapture() : builder).Build();
            var capture = new WasapiCaptureDevice(device, recorder, CaptureFormats.From(recorder.WaveFormat));
            recorder.StartRecording();
            started = true;
            return capture;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            throw Failure(error, loopback ? "start the call audio" : "start the microphone");
        }
        finally
        {
            if (!started)
            {
                recorder?.Dispose();
                device.Dispose();
            }
        }
    }

    public IAsyncEnumerable<byte[]> ReadAsync(CancellationToken cancellationToken) => _buffers.Reader.ReadAllAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _recorder.StopRecording();
        await _recorder.DisposeAsync();
        _device.Dispose();
        _buffers.Writer.TryComplete();
    }

    private static AudioCaptureException Failure(Exception error, string action) => error switch
    {
        AudioCaptureException known => known,
        COMException or UnauthorizedAccessException => AudioErrors.FromHResult(error.HResult, action),
        _ => new AudioCaptureException(AudioCaptureFailure.SystemCallFailed, $"{action}: {error.GetType().Name}"),
    };
}
