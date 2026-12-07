namespace Zmist.Core.ScreenCapture;

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>A rectangle in effective (device-independent) pixels, as a WinUI window measures it. Width or height is negative when dragged up or left.</summary>
public readonly record struct DipRect(double X, double Y, double Width, double Height);

/// <summary>
/// Windows screen coordinates: one virtual screen for all monitors, in physical pixels, y down; a
/// monitor left of or above the primary has negative coordinates. A capture is one monitor, origin
/// at its top-left (Windows 1.0 spec §6.5 «Several monitors and DPI»).
/// </summary>
public static class ScreenGeometry
{
    /// <summary>The monitor under a point, by the monitors' bounds; null when the point is on none.</summary>
    public static int? MonitorUnder(int x, int y, IReadOnlyList<PixelRect> monitors)
    {
        for (var index = 0; index < monitors.Count; index++)
        {
            if (monitors[index].Contains(x, y))
            {
                return index;
            }
        }
        return null;
    }

    /// <summary>
    /// A region dragged on an overlay that covers one monitor → pixels of that monitor's capture,
    /// grown to whole pixels and cut to the monitor. Null when nothing of it is left.
    /// </summary>
    /// <param name="scale">The monitor's DPI scale: 1.5 at 150 %.</param>
    public static PixelRect? RegionInPixels(DipRect dragged, double scale, int monitorWidth, int monitorHeight)
    {
        var left = Math.Min(dragged.X, dragged.X + dragged.Width) * scale;
        var right = Math.Max(dragged.X, dragged.X + dragged.Width) * scale;
        var top = Math.Min(dragged.Y, dragged.Y + dragged.Height) * scale;
        var bottom = Math.Max(dragged.Y, dragged.Y + dragged.Height) * scale;
        var x0 = Math.Clamp((int)Math.Floor(left), 0, monitorWidth);
        var y0 = Math.Clamp((int)Math.Floor(top), 0, monitorHeight);
        var x1 = Math.Clamp((int)Math.Ceiling(right), 0, monitorWidth);
        var y1 = Math.Clamp((int)Math.Ceiling(bottom), 0, monitorHeight);
        return x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, x1 - x0, y1 - y0) : null;
    }
}
