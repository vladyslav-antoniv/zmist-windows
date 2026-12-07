using Zmist.Core.Costs;

namespace Zmist.Core.FileIngestion;

/// <summary>A rectangle in page points, origin at the page's lower left.</summary>
public readonly record struct PageRect(double X, double Y, double Width, double Height)
{
    public double MaxX => X + Width;
    public double MaxY => Y + Height;

    public PageRect Union(PageRect other)
    {
        var x = Math.Min(X, other.X);
        var y = Math.Min(Y, other.Y);
        return new PageRect(x, y, Math.Max(MaxX, other.MaxX) - x, Math.Max(MaxY, other.MaxY) - y);
    }
}

/// <summary>One connected piece of ink left on a page once its text is masked out.</summary>
/// <param name="HasInterior">Ink deeper inside the box than a rule is thick: a grid, a curve, a filled area. An empty outline has none.</param>
public readonly record struct InkShape(PageRect Box, bool HasInterior);

/// <summary>Decides which pages carry meaning in their image (1.0 spec §3.4). Pure: rendering is the caller's.</summary>
public static class VisualPageDetector
{
    public static bool IsVisual(int textCharacters, IReadOnlyList<InkShape> shapes, double pageWidth, double pageHeight)
    {
        if (textCharacters < Budgets.VisualPageMinTextCharacters)
        {
            return true;
        }
        var content = shapes.Where(shape => !IsDecoration(shape, pageWidth, pageHeight)).ToList();
        if (content.Count == 0)
        {
            return false;
        }
        var box = content.Skip(1).Aggregate(content[0].Box, (union, shape) => union.Union(shape.Box));
        return box.Width * box.Height > pageWidth * pageHeight * Budgets.VisualPageShapeBoxShare;
    }

    /// <summary>Rules, a page border and small marks in the margin say nothing about the page's content.</summary>
    public static bool IsDecoration(InkShape shape, double pageWidth, double pageHeight)
    {
        var box = shape.Box;
        if (Math.Min(box.Width, box.Height) <= Budgets.VisualPageRuleMaxThicknessPoints)
        {
            return true;
        }
        var coverage = Budgets.VisualPageBorderCoverage;
        if (!shape.HasInterior && box.Width >= pageWidth * coverage && box.Height >= pageHeight * coverage)
        {
            return true;
        }
        var isSmall = box.Width * box.Height < pageWidth * pageHeight * Budgets.VisualPageSmallShapeShare;
        return isSmall && IsInMargin(box, pageWidth, pageHeight);
    }

    private static bool IsInMargin(PageRect box, double pageWidth, double pageHeight)
    {
        var bandX = pageWidth * Budgets.VisualPageMarginShare;
        var bandY = pageHeight * Budgets.VisualPageMarginShare;
        return box.MaxX <= bandX || box.X >= pageWidth - bandX || box.MaxY <= bandY || box.Y >= pageHeight - bandY;
    }

    /// <summary>The probe render's size: <see cref="Budgets.InkProbeLongSidePixels"/> on the long side.</summary>
    public static (int Width, int Height, double Scale) ProbeSize(double pageWidth, double pageHeight)
    {
        var scale = Budgets.InkProbeLongSidePixels / Math.Max(pageWidth, pageHeight);
        return (Math.Max(1, (int)(pageWidth * scale)), Math.Max(1, (int)(pageHeight * scale)), scale);
    }

    /// <summary>
    /// The shapes of a rendered page once the text rectangles are painted white. <paramref name="gray"/>
    /// is the page rendered at <paramref name="scale"/> pixels per point, rows top to bottom.
    /// </summary>
    public static List<InkShape> InkShapes(byte[] gray, int width, int height, double scale, IEnumerable<PageRect> textRectangles)
    {
        var pixels = (byte[])gray.Clone();
        foreach (var rect in textRectangles)
        {
            // Page points run bottom to top; pixel rows top to bottom. One point of margin, as on the Mac.
            var left = (int)Math.Floor((rect.X - 1) * scale);
            var right = (int)Math.Ceiling((rect.MaxX + 1) * scale);
            var top = (int)Math.Floor(height - (rect.MaxY + 1) * scale);
            var bottom = (int)Math.Ceiling(height - (rect.Y - 1) * scale);
            for (var y = Math.Max(0, top); y < Math.Min(height, bottom); y++)
            {
                for (var x = Math.Max(0, left); x < Math.Min(width, right); x++)
                {
                    pixels[y * width + x] = 255;
                }
            }
        }
        var ruleBand = (int)Math.Ceiling(Budgets.VisualPageRuleMaxThicknessPoints * scale);
        return [.. InkComponents.Find(pixels, width, height, ruleBand).Select(component => new InkShape(
            new PageRect(component.MinX / scale, (height - 1 - component.MaxY) / scale,
                (component.MaxX - component.MinX + 1) / scale, (component.MaxY - component.MinY + 1) / scale),
            component.HasInterior))];
    }
}

/// <summary>Connected groups of dark pixels (8 neighbors) in a gray image.</summary>
public static class InkComponents
{
    public sealed record Component(int MinX, int MinY, int MaxX, int MaxY, bool HasInterior);

    public const byte DarkBelow = 200;

    public static List<Component> Find(byte[] pixels, int width, int height, int interiorBand)
    {
        var seen = new bool[pixels.Length];
        var components = new List<Component>();
        var stack = new Stack<int>();
        var members = new List<int>();
        for (var start = 0; start < pixels.Length; start++)
        {
            if (pixels[start] >= DarkBelow || seen[start])
            {
                continue;
            }
            seen[start] = true;
            stack.Push(start);
            members.Clear();
            int minX = start % width, maxX = minX, minY = start / width, maxY = minY;
            while (stack.Count > 0)
            {
                var index = stack.Pop();
                members.Add(index);
                int x = index % width, y = index / width;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                {
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        var neighbor = ny * width + nx;
                        if (pixels[neighbor] < DarkBelow && !seen[neighbor])
                        {
                            seen[neighbor] = true;
                            stack.Push(neighbor);
                        }
                    }
                }
            }
            if (members.Count < Budgets.VisualPageSpeckPixels)
            {
                continue;
            }
            var hasInterior = members.Any(index =>
            {
                int x = index % width, y = index / width;
                return x - minX > interiorBand && maxX - x > interiorBand && y - minY > interiorBand && maxY - y > interiorBand;
            });
            components.Add(new Component(minX, minY, maxX, maxY, hasInterior));
        }
        return components;
    }
}
