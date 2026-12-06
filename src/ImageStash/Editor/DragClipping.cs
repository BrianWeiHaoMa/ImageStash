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
    public static bool Inside(PointF point, PixelRect picture) =>
        point.X >= picture.X && point.X < (long)picture.X + picture.Width
        && point.Y >= picture.Y && point.Y < (long)picture.Y + picture.Height;

    /// <summary>Whether the rectangle spanned by <paramref name="from"/> and <paramref name="to"/> intersects <paramref name="picture"/>.</summary>
    public static bool Intersects(PointF from, PointF to, PixelRect picture) =>
        AxisIntersects(from.X, to.X, picture.X, (long)picture.X + picture.Width)
        && AxisIntersects(from.Y, to.Y, picture.Y, (long)picture.Y + picture.Height);

    /// <summary>
    /// Clips the segment <paramref name="from"/> → <paramref name="to"/> to <paramref name="picture"/> using Liang-Barsky;
    /// returns null when the segment does not enter <paramref name="picture"/>'s drawable pixels.
    /// </summary>
    public static (PointF From, PointF To)? ClipSegment(PointF from, PointF to, PixelRect picture)
    {
        double left = picture.X, top = picture.Y;
        double right = (long)picture.X + picture.Width, bottom = (long)picture.Y + picture.Height;
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double t0 = 0, t1 = 1;
        if (!ClipEdge(-dx, from.X - left, ref t0, ref t1)
            || !ClipEdge(dx, right - from.X, ref t0, ref t1)
            || !ClipEdge(-dy, from.Y - top, ref t0, ref t1)
            || !ClipEdge(dy, bottom - from.Y, ref t0, ref t1))
        {
            return null;
        }

        var a = new PointF((float)(from.X + t0 * dx), (float)(from.Y + t0 * dy));
        var b = new PointF((float)(from.X + t1 * dx), (float)(from.Y + t1 * dy));
        if (t1 == t0)
        {
            return Inside(from, picture) ? (a, b) : null;
        }

        // Reject segments that run strictly along the exclusive right or bottom boundary without entering the picture.
        var midX = (a.X + b.X) * 0.5;
        var midY = (a.Y + b.Y) * 0.5;
        return midX >= left && midX < right && midY >= top && midY < bottom ? (a, b) : null;
    }

    /// <summary>Appends the clipped entry/exit pixels of <paramref name="from"/> → <paramref name="to"/> inside <paramref name="picture"/>.</summary>
    public static void AppendClipped(List<PixelPoint> visited, PointF from, PointF to, PixelRect picture)
    {
        if (ClipSegment(from, to, picture) is not var (a, b))
        {
            return;
        }

        var first = LayerGeometry.PixelUnder(a, picture);
        if (visited.Count == 0 || visited[^1] != first)
        {
            visited.Add(first);
        }

        var second = LayerGeometry.PixelUnder(b, picture);
        if (visited.Count == 0 || visited[^1] != second)
        {
            visited.Add(second);
        }
    }

    private static bool AxisIntersects(float a, float b, long start, long end)
    {
        var (low, high) = a <= b ? (a, b) : (b, a);
        return high >= start && low < end && !(high == start && low < start);
    }

    private static bool ClipEdge(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0)
        {
            return q >= 0;
        }

        var r = q / p;
        if (p < 0)
        {
            if (r > t1)
            {
                return false;
            }

            if (r > t0)
            {
                t0 = r;
            }
        }
        else
        {
            if (r < t0)
            {
                return false;
            }

            if (r < t1)
            {
                t1 = r;
            }
        }

        return true;
    }
}
