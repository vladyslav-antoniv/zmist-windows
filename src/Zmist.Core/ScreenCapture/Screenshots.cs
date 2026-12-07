using Zmist.Core.Answers;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;

namespace Zmist.Core.ScreenCapture;

public abstract record ScreenshotKind
{
    private ScreenshotKind()
    {
    }

    /// <summary>The whole monitor under the pointer, Zmist's own windows left out unless asked.</summary>
    public sealed record FullScreen(bool IncludeZmist) : ScreenshotKind;

    /// <summary>A rectangle the user dragged on the overlay of one monitor.</summary>
    public sealed record Region(PixelRect Monitor, double Scale, DipRect Dragged) : ScreenshotKind;
}

public enum ScreenshotFailure
{
    NoMonitor,
    CaptureFailed,
    EmptyRegion,
}

public sealed class ScreenshotException(ScreenshotFailure failure, string detail) : Exception($"{failure}: {detail}")
{
    public ScreenshotFailure Failure { get; } = failure;
}

/// <summary>Takes screenshots (Windows 1.0 spec §6.5). GDI in <c>Zmist.Windows</c>.</summary>
public interface IScreenshotter
{
    /// <summary>The image, encoded (PNG or BMP), in the monitor's own pixels.</summary>
    /// <exception cref="ScreenshotException">No monitor, a failed capture, or a region with nothing in it.</exception>
    Task<byte[]> CaptureAsync(ScreenshotKind kind, CancellationToken cancellationToken = default);
}

/// <summary>A pending image from a captured or pasted picture: the original for the detailed model, a 1,280-pixel copy for the quick one.</summary>
public static class PendingImageMaker
{
    public static async Task<PendingImage> MakeAsync(IImageCodec codec, byte[] imageData, CancellationToken cancellationToken = default) => new(
        await codec.JpegAsync(imageData, int.MaxValue, cancellationToken),
        await codec.JpegAsync(imageData, Budgets.ImageLongSidePixels, cancellationToken));
}
