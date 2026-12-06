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
        DrawMarkLayer mark => mark with { Range = FitRange(mark.Range, maxFrame) },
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
}
