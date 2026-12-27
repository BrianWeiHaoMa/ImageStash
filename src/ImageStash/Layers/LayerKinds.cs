namespace ImageStash.Layers;

/// <summary>
/// One layer of an item's edit (F7): one of the seven kinds below, each with exactly the fields What crosses every
/// boundary gives it, positions and sizes on the original's pixel grid. Only a <see cref="LayerList"/> judges whether a
/// layer is valid, so no list that exists holds one the model refuses.
/// </summary>
public abstract record Layer;

/// <summary>
/// A text layer made with the Text tool's Meme or Label preset: its box by top-left and size, its font size in the
/// original's pixels, its rotation in degrees clockwise about the box's centre, and a time range (null: the whole clip),
/// which the editor gives only on an animated item (G22).
/// </summary>
public sealed record TextLayer(
    TextPreset Preset,
    string Text,
    string Font,
    int FontSize,
    Rgba Fill,
    Outline Outline,
    PixelRect Box,
    double Rotation,
    FrameRange? Range) : Layer;

/// <summary>A caption bar: a white band above the cropped picture holding the text; no position, rotation or range (F7, G21, G22).</summary>
public sealed record CaptionBarLayer(string Text, string Font, int FontSize, Rgba Fill, Outline Outline) : Layer;

/// <summary>A hidden rectangle, blurred or covered in black (G23), with a time range (null: the whole clip).</summary>
public sealed record HideLayer(PixelRect Rect, HideKind Kind, FrameRange? Range) : Layer;

/// <summary>
/// A draw mark (G23): a pen or marker stroke along one or more polylines in <see cref="Runs"/> (each of two or more
/// points, flattened into <see cref="Points"/>), an arrow from its first point to its second, where the head is, or a
/// box outlining <see cref="Rect"/>; with its color, one of three thickness steps, and a time range (null: the whole
/// clip). A box has no points; the other marks have no rectangle.
/// </summary>
public sealed record DrawMarkLayer(
    MarkKind Kind,
    IReadOnlyList<PixelPoint> Points,
    PixelRect? Rect,
    Rgba Color,
    Thickness Thickness,
    FrameRange? Range) : Layer
{
    // Its own copies taken in a single pass, kept synchronized so a validated list cannot change through a caller's
    // collection and `with` expressions reshaping to Arrow/Box or replacing Points never leave stale polylines behind.
    private readonly (IReadOnlyList<PixelPoint> Points, IReadOnlyList<IReadOnlyList<PixelPoint>> Runs) geometry = FromPoints(Points);

    public IReadOnlyList<PixelPoint> Points
    {
        get => geometry.Points;
        init => geometry = FromPoints(value);
    }

    public IReadOnlyList<IReadOnlyList<PixelPoint>> Runs
    {
        get => geometry.Runs;
        init => geometry = FromRuns(value);
    }

    public bool Equals(DrawMarkLayer? other) =>
        other is not null && Kind == other.Kind && Rect == other.Rect && Color == other.Color && Thickness == other.Thickness
        && Range == other.Range && SameRuns(Runs, other.Runs);

    public override int GetHashCode() => HashCode.Combine(Kind, Runs?.Count, Points?.Count, Rect, Color, Thickness, Range);

    private static (IReadOnlyList<PixelPoint>, IReadOnlyList<IReadOnlyList<PixelPoint>>) FromPoints(IReadOnlyList<PixelPoint>? value)
    {
        var owned = Own(value);
        return (owned, SingleRun(owned));
    }

    private static (IReadOnlyList<PixelPoint>, IReadOnlyList<IReadOnlyList<PixelPoint>>) FromRuns(IReadOnlyList<IReadOnlyList<PixelPoint>>? value)
    {
        var owned = OwnRuns(value);
        return (Flatten(owned), owned);
    }

    private static IReadOnlyList<PixelPoint> Own(IReadOnlyList<PixelPoint>? points) => points is null ? null! : Array.AsReadOnly(points.ToArray());

    private static IReadOnlyList<IReadOnlyList<PixelPoint>> SingleRun(IReadOnlyList<PixelPoint>? owned) =>
        owned is { Count: > 0 } ? Array.AsReadOnly<IReadOnlyList<PixelPoint>>([owned]) : [];

    private static IReadOnlyList<IReadOnlyList<PixelPoint>> OwnRuns(IReadOnlyList<IReadOnlyList<PixelPoint>>? runs)
    {
        if (runs is null)
        {
            return null!;
        }

        var copy = new IReadOnlyList<PixelPoint>[runs.Count];
        for (var i = 0; i < runs.Count; i++)
        {
            copy[i] = Own(runs[i]);
        }

        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<PixelPoint> Flatten(IReadOnlyList<IReadOnlyList<PixelPoint>>? runs)
    {
        if (runs is null)
        {
            return null!;
        }

        var flat = new List<PixelPoint>();
        foreach (var run in runs)
        {
            if (run is not null)
            {
                flat.AddRange(run);
            }
        }

        return Array.AsReadOnly(flat.ToArray());
    }

    private static bool SameRuns(IReadOnlyList<IReadOnlyList<PixelPoint>>? a, IReadOnlyList<IReadOnlyList<PixelPoint>>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (!(a[i] ?? []).SequenceEqual(b[i] ?? []))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The crop's rectangle of the original; the whole original is kept, so it can be widened later (G22).</summary>
public sealed record CropLayer(PixelRect Rect) : Layer;

/// <summary>The trim's kept frames of the original; frames outside it stay in the original (G22).</summary>
public sealed record TrimLayer(FrameRange Range) : Layer;

/// <summary>The Shrink choice, applied to the whole result at Save (G24).</summary>
public sealed record ShrinkLayer(Shrink Scale) : Layer;

public enum TextPreset
{
    Meme,
    Label,
}

public enum HideKind
{
    Blur,
    Black,
}

public enum MarkKind
{
    Pen,
    Marker,
    Arrow,
    Box,
}

/// <summary>A mark's thickness as a step, never a pixel width, so the widths live in one place (L2).</summary>
public enum Thickness
{
    Thin,
    Medium,
    Thick,
}

/// <summary>Shrink's scale: 1, 3/4 or 1/2 (What crosses every boundary).</summary>
public enum Shrink
{
    Full,
    ThreeQuarter,
    Half,
}
