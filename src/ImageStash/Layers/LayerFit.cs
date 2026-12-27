namespace ImageStash.Layers;

/// <summary>
/// Fits a discarded <see cref="LayerList"/> to the current original's dimensions and frame count when Discard-changes
/// Undo reopens over an original that was replaced meanwhile (G20, G22, G27): strips <see cref="TrimLayer"/> and frame
/// <see cref="FrameRange"/>s on stills, clamps or strips ranges past a shorter clip's end, and clamps or drops
/// out-of-bounds <see cref="CropLayer"/>, <see cref="HideLayer"/>, box marks, and wholly off-canvas text boxes so the
/// reopened edit stays valid and saveable with a positive output size.
/// </summary>
public static class LayerFit
{
    /// <summary>
    /// Returns <paramref name="layers"/> sanitized for an original of <paramref name="width"/> by
    /// <paramref name="height"/> pixels and <paramref name="frameCount"/> frames (1 for a still).
    /// </summary>
    public static LayerList ForOriginal(LayerList layers, int width, int height, int frameCount)
    {
        if (layers.IsEmpty || width < 1 || height < 1)
        {
            return LayerList.Empty;
        }

        var maxFrame = frameCount > 1 ? frameCount - 1 : -1;
        var kept = new List<Layer>(layers.Layers.Count);
        foreach (var layer in layers.Layers)
        {
            if (FitLayer(layer, width, height, maxFrame) is { } fitted)
            {
                kept.Add(fitted);
            }
        }

        return kept.Count == 0 ? LayerList.Empty : new LayerList(kept);
    }

    private static Layer? FitLayer(Layer layer, int width, int height, int maxFrame) => layer switch
    {
        TrimLayer trim => FitTrim(trim, maxFrame),
        CropLayer crop => FitCrop(crop, width, height),
        HideLayer hide => Intersect(hide.Rect, width, height) is { } rect
            ? hide with { Rect = rect, Range = FitRange(hide.Range, maxFrame) }
            : null,
        DrawMarkLayer { Kind: MarkKind.Box } box => Intersect(box.Rect!.Value, width, height) is { } rect
            ? box with { Rect = rect, Range = FitRange(box.Range, maxFrame) }
            : null,
        DrawMarkLayer mark => FitMark(mark, width, height, maxFrame),
        TextLayer text => text with { Box = FitTextBox(text.Box, width, height), Range = FitRange(text.Range, maxFrame) },
        CaptionBarLayer or ShrinkLayer => layer,
        _ => layer,
    };

    private static TrimLayer? FitTrim(TrimLayer trim, int maxFrame)
    {
        if (maxFrame < 1 || trim.Range.First > maxFrame)
        {
            return null;
        }

        var last = Math.Min(trim.Range.Last, maxFrame);
        var first = Math.Clamp(trim.Range.First, 0, last);
        return first == 0 && last == maxFrame ? null : new TrimLayer(new FrameRange(first, last));
    }

    private static CropLayer? FitCrop(CropLayer crop, int width, int height)
    {
        if (Intersect(crop.Rect, width, height) is not { } rect)
        {
            return null;
        }

        return rect.X == 0 && rect.Y == 0 && rect.Width == width && rect.Height == height ? null : new CropLayer(rect);
    }

    private static FrameRange? FitRange(FrameRange? range, int maxFrame)
    {
        if (maxFrame < 1 || range is not { } r || r.First > maxFrame)
        {
            return null;
        }

        var last = Math.Min(r.Last, maxFrame);
        var first = Math.Clamp(r.First, 0, last);
        return new FrameRange(first, last);
    }

    private static PixelRect? Intersect(PixelRect rect, int width, int height)
    {
        var left = Math.Max(0, rect.X);
        var top = Math.Max(0, rect.Y);
        var right = Math.Min(width, (long)rect.X + rect.Width);
        var bottom = Math.Min(height, (long)rect.Y + rect.Height);
        return right > left && bottom > top
            ? new PixelRect(left, top, (int)(right - left), (int)(bottom - top))
            : null;
    }

    private static PixelRect FitTextBox(PixelRect box, int width, int height)
    {
        if (Intersect(box, width, height) is not null)
        {
            return box;
        }

        var boxWidth = Math.Min(box.Width, width);
        var boxHeight = Math.Min(box.Height, height);
        var x = Math.Clamp(box.X, 0, width - boxWidth);
        var y = Math.Clamp(box.Y, 0, height - boxHeight);
        return new PixelRect(x, y, boxWidth, boxHeight);
    }

    private static DrawMarkLayer? FitMark(DrawMarkLayer mark, int width, int height, int maxFrame)
    {
        var picture = new PixelRect(0, 0, width, height);
        var range = FitRange(mark.Range, maxFrame);
        if (mark.Kind == MarkKind.Arrow)
        {
            if (ClipSegment(mark.Points[0].X + 0.5, mark.Points[0].Y + 0.5, mark.Points[1].X + 0.5, mark.Points[1].Y + 0.5, picture) is not var (ax, ay, bx, by))
            {
                return null;
            }

            return mark with
            {
                Points = [FloorPixel(ax, ay, width, height), FloorPixel(bx, by, width, height)],
                Range = range,
            };
        }

        var keptRuns = new List<IReadOnlyList<PixelPoint>>(mark.Runs.Count);
        foreach (var run in mark.Runs)
        {
            List<PixelPoint>? current = null;
            for (var i = 0; i < run.Count - 1; i++)
            {
                var (fromX, fromY) = (run[i].X + 0.5, run[i].Y + 0.5);
                var (toX, toY) = (run[i + 1].X + 0.5, run[i + 1].Y + 0.5);
                if (ClipSegment(fromX, fromY, toX, toY, picture) is not var (ax, ay, bx, by))
                {
                    FinishRun(keptRuns, ref current);
                    continue;
                }

                current ??= [];
                var first = FloorPixel(ax, ay, width, height);
                if (current.Count == 0 || current[^1] != first)
                {
                    current.Add(first);
                }

                var second = FloorPixel(bx, by, width, height);
                if (current[^1] != second)
                {
                    current.Add(second);
                }

                if (!InsideBounds(toX, toY, picture))
                {
                    FinishRun(keptRuns, ref current);
                }
            }

            FinishRun(keptRuns, ref current);
        }

        if (keptRuns.Count == 0)
        {
            return null;
        }

        return keptRuns.Count == 1
            ? mark with { Points = keptRuns[0], Range = range }
            : mark with { Runs = keptRuns, Range = range };
    }

    private static void FinishRun(List<IReadOnlyList<PixelPoint>> keptRuns, ref List<PixelPoint>? current)
    {
        if (current is { Count: > 0 })
        {
            keptRuns.Add(current.Count > 1 ? current : [current[0], current[0]]);
        }

        current = null;
    }

    private static PixelPoint FloorPixel(double x, double y, int width, int height) =>
        new(Math.Clamp((int)Math.Floor(x), 0, width - 1), Math.Clamp((int)Math.Floor(y), 0, height - 1));

    /// <summary>Whether (<paramref name="x"/>, <paramref name="y"/>) lies inside the half-open bounds of <paramref name="picture"/>.</summary>
    internal static bool InsideBounds(double x, double y, PixelRect picture) =>
        x >= picture.X && x < (long)picture.X + picture.Width && y >= picture.Y && y < (long)picture.Y + picture.Height;

    /// <summary>
    /// Clips the segment (<paramref name="fromX"/>, <paramref name="fromY"/>) → (<paramref name="toX"/>, <paramref name="toY"/>)
    /// against <paramref name="picture"/> using Liang-Barsky half-open bounds, rejecting exclusive-edge tangents.
    /// </summary>
    internal static (double Ax, double Ay, double Bx, double By)? ClipSegment(double fromX, double fromY, double toX, double toY, PixelRect picture)
    {
        double left = picture.X, top = picture.Y;
        double right = (long)picture.X + picture.Width, bottom = (long)picture.Y + picture.Height;
        double dx = toX - fromX, dy = toY - fromY;
        double t0 = 0, t1 = 1;
        if (!Clip(-dx, fromX - left, ref t0, ref t1)
            || !Clip(dx, right - fromX, ref t0, ref t1)
            || !Clip(-dy, fromY - top, ref t0, ref t1)
            || !Clip(dy, bottom - fromY, ref t0, ref t1))
        {
            return null;
        }

        var (ax, ay) = (fromX + t0 * dx, fromY + t0 * dy);
        var (bx, by) = (fromX + t1 * dx, fromY + t1 * dy);
        if (t1 == t0)
        {
            return InsideBounds(ax, ay, picture) ? (ax, ay, bx, by) : null;
        }

        var (midX, midY) = ((ax + bx) / 2, (ay + by) / 2);
        return midX >= left && midX < right && midY >= top && midY < bottom ? (ax, ay, bx, by) : null;
    }

    private static bool Clip(double p, double q, ref double t0, ref double t1)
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
