using Avalonia;
using ImageStash.Media;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>A tile of the grid: its item, the item's place in the listing's order, and its box in the grid.</summary>
public sealed record GridTile(long Id, int Index, double X, double Y, double Width, double Height)
{
    public double CentreX => X + Width / 2;

    internal Rect Bounds => new(X, Y, Width, Height);
}

/// <summary>One row of the grid, top to bottom.</summary>
public sealed record GridRow(double Y, double Height, IReadOnlyList<GridTile> Tiles);

/// <summary>
/// The full-width line where a search's matches from elsewhere in the stash begin, after the chosen scope's (G4): a band
/// between two rows, or at the grid's head when the scope lists none, holding no tile, so the keys, a range and a click
/// pass it as they pass the space between rows; <paramref name="Count"/> the matches below it.
/// </summary>
public sealed record GridDivider(double Y, double Height, int Count)
{
    /// <summary>The band's height at every thumbnail size, in device-independent units (L2): a line of the look's words.</summary>
    public const double BandHeight = 28;

    public double Bottom => Y + Height;

    /// <summary>What the divider reads (G4).</summary>
    public string Words => WordsFor(Count);

    /// <summary>The divider's words over <paramref name="count"/> matches from elsewhere, their one definition (G4).</summary>
    public static string WordsFor(int count) => $"Elsewhere in your stash · {count}";
}

/// <summary>The grid as laid out: its rows of tiles, top to bottom, and the divider between them while a search has one (G4, G6).</summary>
public sealed record GridLayout(IReadOnlyList<GridRow> Rows, GridDivider? Divider);

/// <summary>
/// G6's justified rows, laid out from the facts the store holds, never from decoded pixels, so the grid of 5,000 items
/// is known before any thumbnail is read (G1, E4): each tile keeps its item's aspect ratio, clamped to 0.62–2.1 (the
/// picture is cropped to the tile in the grid only), every full row is scaled to fill the width exactly, and the last
/// row keeps the target height.
/// </summary>
public static class JustifiedRows
{
    public const double NarrowestRatio = 0.62;
    public const double WidestRatio = 2.1;

    /// <summary>The space between tiles and between rows, in device-independent units.</summary>
    public const double Gap = 4;

    /// <summary>The target row height of each thumbnail size (L2), in device-independent units.</summary>
    public static double RowHeight(ThumbnailSize size) => size switch
    {
        ThumbnailSize.Small => 64,
        ThumbnailSize.Large => 136,
        ThumbnailSize.ExtraLarge => 192,
        ThumbnailSize.Huge => 256,
        _ => 96,
    };

    /// <summary>The size <paramref name="steps"/> steps larger, or smaller when negative, held at the smallest and the largest (G6).</summary>
    public static ThumbnailSize Step(ThumbnailSize size, int steps) =>
        (ThumbnailSize)Math.Clamp((int)size + steps, (int)ThumbnailSize.Small, (int)ThumbnailSize.Huge);

    /// <summary>The tile's aspect ratio, width over height, for a picture of these facts.</summary>
    public static double Ratio(MediaFacts facts) =>
        facts.Width > 0 && facts.Height > 0 ? Math.Clamp((double)facts.Width / facts.Height, NarrowestRatio, WidestRatio) : 1;

    public static IReadOnlyList<GridRow> Layout(IReadOnlyList<StashItem> items, double width, double rowHeight, double gap = Gap)
    {
        var rows = new List<GridRow>();
        LayGroup(rows, items, 0, items.Count, 0, width, rowHeight, gap);
        return rows;
    }

    /// <summary>
    /// The rows of <paramref name="items"/>, and, when <paramref name="elsewhereStart"/> names a place before their end,
    /// the divider there (G4): the items before it are laid as a list of their own, so their last row keeps the target
    /// height and its natural widths, and the first item from elsewhere begins a row under the divider's band. The band's
    /// height is the same at every size.
    /// </summary>
    public static GridLayout LayoutWithDivider(IReadOnlyList<StashItem> items, int? elsewhereStart, double width, double rowHeight, double gap = Gap)
    {
        var rows = new List<GridRow>();
        if (elsewhereStart is not { } start || start >= items.Count)
        {
            LayGroup(rows, items, 0, items.Count, 0, width, rowHeight, gap);
            return new GridLayout(rows, null);
        }

        start = Math.Max(0, start);
        var below = LayGroup(rows, items, 0, start, 0, width, rowHeight, gap);
        var divider = new GridDivider(below, GridDivider.BandHeight, items.Count - start);
        LayGroup(rows, items, start, items.Count, divider.Bottom, width, rowHeight, gap);
        return new GridLayout(rows, divider);
    }

    /// <summary>The grid's layout for what <paramref name="listing"/> lists now, the divider included: the path the grid draws and the keys walk.</summary>
    public static GridLayout Of(Listing listing, double width, double rowHeight)
    {
        var (items, elsewhereStart) = listing.ItemsAndElsewhere;
        return LayoutWithDivider(items, elsewhereStart, width, rowHeight);
    }

    /// <summary>The first and last index of the rows that lie within <paramref name="margin"/> of the visible band; (0, -1) when none does.</summary>
    public static (int First, int Last) InView(IReadOnlyList<GridRow> rows, double top, double height, double margin)
    {
        var from = top - margin;
        var to = top + height + margin;
        var first = FirstEndingAfter(rows, from);
        var last = first - 1;
        while (last + 1 < rows.Count && rows[last + 1].Y <= to)
        {
            last++;
        }

        return last < first ? (0, -1) : (first, last);
    }

    /// <summary>Project the source row's centre by one viewport. In a gap, take the row in the direction of travel.</summary>
    internal static int PageRow(IReadOnlyList<GridRow> rows, int from, int step, double viewportHeight)
    {
        var source = rows[from];
        var y = source.Y + source.Height / 2 + step * viewportHeight;
        var to = FirstEndingAfter(rows, y);
        if (step < 0 && to < rows.Count && y < rows[to].Y)
        {
            to--;
        }

        // A short viewport still advances a row when there is one.
        var adjacent = Math.Clamp(from + step, 0, rows.Count - 1);
        return step < 0 ? Math.Clamp(to, 0, adjacent) : Math.Clamp(to, adjacent, rows.Count - 1);
    }

    /// <summary>
    /// The rectangle of a picture <paramref name="sourceWidth"/> × <paramref name="sourceHeight"/> that a tile of
    /// <paramref name="width"/> × <paramref name="height"/> shows: the largest one of the tile's shape, centred.
    /// </summary>
    public static Rect Cover(int sourceWidth, int sourceHeight, double width, double height)
    {
        var scale = Math.Max(width / sourceWidth, height / sourceHeight);
        var shownWidth = Math.Min(sourceWidth, width / scale);
        var shownHeight = Math.Min(sourceHeight, height / scale);
        return new Rect((sourceWidth - shownWidth) / 2, (sourceHeight - shownHeight) / 2, shownWidth, shownHeight);
    }

    /// <summary>
    /// Lays the items from <paramref name="from"/> up to <paramref name="to"/> as one list from <paramref name="y"/>: every
    /// full row scaled to fill the width, the last keeping the target height; returns where the next band would begin.
    /// </summary>
    private static double LayGroup(List<GridRow> rows, IReadOnlyList<StashItem> items, int from, int to, double y, double width, double rowHeight, double gap)
    {
        var start = from;
        var sum = 0.0;
        for (var i = from; i < to; i++)
        {
            sum += Ratio(items[i].Facts);
            var count = i - start + 1;
            if (sum * rowHeight + gap * (count - 1) >= width)
            {
                var height = (width - gap * (count - 1)) / sum;
                rows.Add(Row(items, start, count, y, height, gap, width));
                y += height + gap;
                start = i + 1;
                sum = 0;
            }
        }

        if (start < to)
        {
            rows.Add(Row(items, start, to - start, y, rowHeight, gap, fill: null));
            y += rowHeight + gap;
        }

        return y;
    }

    /// <param name="fill">The width a full row fills exactly; null for the last row, which keeps its natural widths.</param>
    private static GridRow Row(IReadOnlyList<StashItem> items, int start, int count, double y, double height, double gap, double? fill)
    {
        var tiles = new GridTile[count];
        var x = 0.0;
        for (var i = 0; i < count; i++)
        {
            var item = items[start + i];
            // The last tile of a full row takes what is left, so rounding never leaves a ragged right edge.
            var tileWidth = fill is { } full && i == count - 1 ? full - x : Ratio(item.Facts) * height;
            tiles[i] = new GridTile(item.Id, start + i, x, y, tileWidth, height);
            x += tileWidth + gap;
        }

        return new GridRow(y, height, tiles);
    }

    private static int FirstEndingAfter(IReadOnlyList<GridRow> rows, double y)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (rows[middle].Y + rows[middle].Height < y)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
