namespace Zmist.Core.AudioCapture;

/// <summary>The form factor Windows reports for an audio endpoint (<c>EndpointFormFactor</c>, mmdeviceapi.h).</summary>
public enum EndpointFormFactor
{
    RemoteNetworkDevice = 0,
    Speakers = 1,
    LineLevel = 2,
    Headphones = 3,
    Microphone = 4,
    Headset = 5,
    Handset = 6,
    UnknownDigitalPassthrough = 7,
    Spdif = 8,
    DigitalAudioDisplayDevice = 9,
    UnknownFormFactor = 10,
}

/// <summary>Loudspeakers or headphones (Windows 1.0 spec §2.1 «Capture — Windows», «Loudspeakers»).</summary>
public static class PlaybackRoute
{
    /// <summary>Speakers and HDMI or DisplayPort displays play into the room; everything else is taken for headphones.</summary>
    public static bool IsLoudspeaker(EndpointFormFactor formFactor) =>
        formFactor is EndpointFormFactor.Speakers or EndpointFormFactor.DigitalAudioDisplayDevice;
}
