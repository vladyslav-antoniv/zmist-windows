namespace Zmist.Core.AudioCapture;

/// <summary>Windows audio errors (HRESULT) → what the user is told.</summary>
public static class AudioErrors
{
    private const uint AccessDenied = 0x8007_0005;
    private const uint NotFound = 0x8007_0490;
    private const uint DeviceInvalidated = 0x8889_0004;
    private const uint UnsupportedFormat = 0x8889_0008;

    /// <summary>
    /// <c>E_ACCESSDENIED</c> on the microphone is the privacy switch (Windows 1.0 spec §2.2); a removed
    /// or missing device is "no device"; anything else is a failed system call, with its code.
    /// </summary>
    public static AudioCaptureException FromHResult(int hresult, string action)
    {
        var failure = unchecked((uint)hresult) switch
        {
            AccessDenied => AudioCaptureFailure.PermissionMissing,
            NotFound or DeviceInvalidated => AudioCaptureFailure.NoDevice,
            UnsupportedFormat => AudioCaptureFailure.FormatNotSupported,
            _ => AudioCaptureFailure.SystemCallFailed,
        };
        return new AudioCaptureException(failure, $"{action}: 0x{unchecked((uint)hresult):X8}");
    }
}
