using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Zmist.Core.Diagnostics;
using Zmist.Core.ScreenCapture;
using Zmist.Windows.Imaging;
using Zmist.Windows.Interop;

namespace Zmist.Windows.ScreenCapture;

/// <summary>
/// Screenshots of one monitor with GDI, in its physical pixels (the app is per-monitor DPI aware).
/// Zmist's own windows are marked <c>WDA_EXCLUDEFROMCAPTURE</c> for the capture only, then get their
/// mark back (Windows 1.0 spec §6.5 «Without Zmist's own windows»).
/// </summary>
/// <param name="ownWindows">The handles of Zmist's visible windows: the main window and the floating panel.</param>
public sealed class GdiScreenshotter(Func<IReadOnlyList<IntPtr>> ownWindows) : IScreenshotter
{
    public async Task<byte[]> CaptureAsync(ScreenshotKind kind, CancellationToken cancellationToken = default)
    {
        var area = kind switch
        {
            ScreenshotKind.FullScreen => MonitorUnderPointer(),
            ScreenshotKind.Region region => RegionOnMonitor(region),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var hidden = kind is ScreenshotKind.FullScreen { IncludeZmist: true } ? [] : ownWindows();
        var previous = HideFromCapture(hidden);
        byte[] bgra;
        try
        {
            bgra = Copy(area);
        }
        finally
        {
            Restore(hidden, previous);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return await EncodePngAsync(bgra, (uint)area.Width, (uint)area.Height);
    }

    private static PixelRect RegionOnMonitor(ScreenshotKind.Region region)
    {
        var inMonitor = ScreenGeometry.RegionInPixels(region.Dragged, region.Scale, region.Monitor.Width, region.Monitor.Height)
            ?? throw new ScreenshotException(ScreenshotFailure.EmptyRegion, "nothing was selected");
        return inMonitor with { X = region.Monitor.X + inMonitor.X, Y = region.Monitor.Y + inMonitor.Y };
    }

    private static unsafe PixelRect MonitorUnderPointer()
    {
        if (!User32.GetCursorPos(out var pointer))
        {
            throw new ScreenshotException(ScreenshotFailure.NoMonitor, "the pointer position is unknown");
        }
        var monitor = User32.MonitorFromPoint(pointer, User32.MonitorDefaultToNearest);
        var info = new User32.MonitorInfo { Size = (uint)sizeof(User32.MonitorInfo) };
        if (monitor == IntPtr.Zero || !User32.GetMonitorInfo(monitor, &info))
        {
            throw new ScreenshotException(ScreenshotFailure.NoMonitor, "no monitor under the pointer");
        }
        var bounds = info.Monitor;
        return new PixelRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    private static uint[] HideFromCapture(IReadOnlyList<IntPtr> windows)
    {
        var previous = new uint[windows.Count];
        for (var index = 0; index < windows.Count; index++)
        {
            if (!User32.GetWindowDisplayAffinity(windows[index], out previous[index]) || !User32.SetWindowDisplayAffinity(windows[index], User32.ExcludeFromCapture))
            {
                DebugLog.Write("screenshot: a Zmist window could not be hidden from the capture");
            }
        }
        if (windows.Count > 0)
        {
            // The mark takes effect at the next composition; without the wait the window may still be in the frame.
            _ = User32.DwmFlush();
        }
        return previous;
    }

    private static void Restore(IReadOnlyList<IntPtr> windows, uint[] previous)
    {
        for (var index = 0; index < windows.Count; index++)
        {
            User32.SetWindowDisplayAffinity(windows[index], previous[index]);
        }
    }

    /// <summary>The area's pixels, BGRA, top row first.</summary>
    private static unsafe byte[] Copy(PixelRect area)
    {
        var screen = User32.GetDC(IntPtr.Zero);
        var memory = Gdi32.CreateCompatibleDC(screen);
        var bitmap = Gdi32.CreateCompatibleBitmap(screen, area.Width, area.Height);
        var old = Gdi32.SelectObject(memory, bitmap);
        try
        {
            if (screen == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero
                || !Gdi32.BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.X, area.Y, Gdi32.SourceCopy | Gdi32.CaptureBlt))
            {
                throw new ScreenshotException(ScreenshotFailure.CaptureFailed, "the screen could not be copied");
            }
            Gdi32.SelectObject(memory, old);
            var header = new Gdi32.BitmapInfoHeader
            {
                Size = (uint)sizeof(Gdi32.BitmapInfoHeader), Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32,
            };
            var pixels = new byte[area.Width * area.Height * 4];
            fixed (byte* bits = pixels)
            {
                if (Gdi32.GetDIBits(memory, bitmap, 0, (uint)area.Height, bits, &header, 0) != area.Height)
                {
                    throw new ScreenshotException(ScreenshotFailure.CaptureFailed, "the pixels could not be read");
                }
            }
            return pixels;
        }
        finally
        {
            Gdi32.DeleteObject(bitmap);
            Gdi32.DeleteDC(memory);
            User32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static async Task<byte[]> EncodePngAsync(byte[] bgra, uint width, uint height)
    {
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, bgra);
        await encoder.FlushAsync();
        return await WinRtStreams.ToBytesAsync(output);
    }
}
