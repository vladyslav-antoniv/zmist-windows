using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Zmist.Core.AudioCapture;
using Zmist.Core.Diagnostics;
using Zmist.Core.Storage.Records;

namespace Zmist.Windows.Audio;

/// <summary>
/// The default device of one channel, as the Sound settings show it ("console" role): the
/// microphone for "me", the playback device, captured by loopback, for "them". Raises
/// <see cref="Changed"/> when Windows picks another default (Windows 1.0 spec §2.1).
/// </summary>
public sealed class WindowsDefaultDevice : IDefaultDevice, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDeviceNotificationClient _notifications;
    private readonly DataFlow _flow;
    private volatile bool _isLoudspeaker;

    private WindowsDefaultDevice(Speaker channel)
    {
        Channel = channel;
        _flow = channel == Speaker.Me ? DataFlow.Capture : DataFlow.Render;
        _enumerator = new MMDeviceEnumerator();
        _notifications = _enumerator.CreateNotificationClient(false);
        _notifications.DefaultDeviceChanged += (_, changed) =>
        {
            if (changed.Flow == _flow && changed.Role == Role.Console)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>Created on the thread pool, where the audio COM objects live.</summary>
    /// <exception cref="AudioCaptureException">The Windows audio service did not answer.</exception>
    public static Task<WindowsDefaultDevice> CreateAsync(Speaker channel) => Task.Run(() =>
    {
        try
        {
            return new WindowsDefaultDevice(channel);
        }
        catch (COMException error)
        {
            throw AudioErrors.FromHResult(error.HResult, "watch the audio devices");
        }
    });

    public Speaker Channel { get; }

    /// <summary>
    /// For the call-audio channel: whether the device last opened plays into the room. Read for every
    /// chunk by the recording, so it is a field, not a call to Windows.
    /// </summary>
    public bool PlaysOnLoudspeakers => _isLoudspeaker;

    public event EventHandler? Changed;

    public Task<ICaptureDevice> OpenAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        MMDevice device;
        try
        {
            device = _enumerator.GetDefaultAudioEndpoint(_flow, Role.Console);
        }
        catch (COMException error)
        {
            throw AudioErrors.FromHResult(error.HResult, Channel == Speaker.Me ? "find the microphone" : "find the playback device");
        }
        if (_flow == DataFlow.Render)
        {
            var formFactor = FormFactorOf(device);
            _isLoudspeaker = PlaybackRoute.IsLoudspeaker(formFactor);
            DebugLog.Write($"audio Them: playback device form factor {formFactor}, loudspeaker {_isLoudspeaker}");
        }
        var capture = WasapiCaptureDevice.Start(device, loopback: _flow == DataFlow.Render);
        DebugLog.Write($"audio {Channel}: capturing {capture.Format.SampleRate} Hz, {capture.Format.Channels} channels, {capture.Format.Encoding}");
        return capture;
    }, cancellationToken);

    /// <summary>A device that does not report its form factor is taken for headphones, as the spec says of unknown ones.</summary>
    private static EndpointFormFactor FormFactorOf(MMDevice device)
    {
        try
        {
            var properties = device.Properties;
            if (!properties.Contains(PropertyKeys.PKEY_AudioEndpoint_FormFactor) || properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value is not uint value)
            {
                return EndpointFormFactor.UnknownFormFactor;
            }
            return Enum.IsDefined((EndpointFormFactor)value) ? (EndpointFormFactor)value : EndpointFormFactor.UnknownFormFactor;
        }
        catch (COMException error)
        {
            DebugLog.Write($"audio Them: the form factor cannot be read (0x{error.HResult:X8}); taken for headphones");
            return EndpointFormFactor.UnknownFormFactor;
        }
    }

    public void Dispose()
    {
        _notifications.Dispose();
        _enumerator.Dispose();
    }
}
