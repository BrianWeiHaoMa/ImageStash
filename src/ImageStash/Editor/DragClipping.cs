using System.Drawing;
using ImageStash.Layers;

namespace ImageStash.Editor;

/// <summary>
/// Clips new Crop, Hide and Draw drags against the drawable picture rectangle on the original's grid (G22, G23),
/// so drags wholly in the surround or a caption band create no edge layer and freehand strokes clip cleanly at edges
/// rather than stamping border lines while moving outside the picture.
/// </summary>
internal static class DragClipping
{
    /// <summary>Whether <paramref name="point"/> lies inside <paramref name="picture"/>'s pixel area [X, X + Width) × [Y, Y + Height).</summary>
    public static bool Inside(PointF point, PixelRect picture) => LayerFit.InsideBounds(point.X, point.Y, picture);

    /// <summary>Whether the rectangle spanned by <paramref name="from"/> and <paramref name="to"/> intersects <paramref name="picture"/>.</summary>
    public static bool Intersects(PointF from, PointF to, PixelRect picture) =>
        AxisIntersects(from.X, to.X, picture.X, (long)picture.X + picture.Width)
        && AxisIntersects(from.Y, to.Y, picture.Y, (long)picture.Y + picture.Height);

    /// <summary>
    /// Clips the segment <paramref name="from"/> → <paramref name="to"/> to <paramref name="picture"/> through the shared
    /// clipper in <see cref="LayerFit.ClipSegment"/>; returns null when it does not enter <paramref name="picture"/>.
    /// </summary>
    public static (PointF From, PointF To)? ClipSegment(PointF from, PointF to, PixelRect picture) =>
        LayerFit.ClipSegment(from.X, from.Y, to.X, to.Y, picture) is var (ax, ay, bx, by)
            ? (new PointF((float)ax, (float)ay), new PointF((float)bx, (float)by))
            : null;

    /// <summary>
    /// Appends the clipped entry/exit pixels of <paramref name="from"/> → <paramref name="to"/> inside
    /// <paramref name="picture"/>, starting a separate polyline run whenever the gesture re-enters from outside so
    /// disconnected runs never bridge across the picture interior (G23).
    /// </summary>
    public static void AppendClipped(List<List<PixelPoint>> runs, ref bool activeRun, PointF from, PointF to, PixelRect picture)
    {
        if (ClipSegment(from, to, picture) is not var (a, b))
        {
            activeRun = false;
            return;
        }

        List<PixelPoint> current;
        if (activeRun && runs.Count > 0)
        {
            current = runs[^1];
        }
        else
        {
            current = [];
            runs.Add(current);
        }

        var first = LayerGeometry.PixelUnder(a, picture);
        if (current.Count == 0 || current[^1] != first)
        {
            current.Add(first);
        }

        var second = LayerGeometry.PixelUnder(b, picture);
        if (current[^1] != second)
        {
            current.Add(second);
        }

        activeRun = Inside(to, picture);
    }

    private static bool AxisIntersects(float a, float b, long start, long end)
    {
        var (low, high) = a <= b ? (a, b) : (b, a);
        return high >= start && low < end && !(high == start && low < start);
    }
}
