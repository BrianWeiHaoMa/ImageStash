using Avalonia;
using Avalonia.Media;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The grid's divider where a search's matches from elsewhere begin (G4): its words, faint as the look's quieter words,
/// at the band's left, and a hairline on to the grid's right edge. It holds no tile, so a press or a hover on it finds
/// none, as on the space between rows (G7), and it never moves (F10).
/// </summary>
public sealed partial class ThumbnailGrid
{
    /// <summary>The look's own text (F10), the size of the grid's other small words.</summary>
    private static readonly Typeface DividerFace = new("Segoe UI", FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);

    private const double DividerWordsSize = 12;

    /// <summary>The space between the divider's words and its hairline.</summary>
    private const double DividerRuleGap = 8;

    private GridDivider? divider;

    /// <summary>The divider as last laid out, between <see cref="Rows"/>; none while the listing is one list (G4).</summary>
    public GridDivider? Divider => divider;

    /// <summary>The divider's words as drawn, so their width can be read against the grid's (L2).</summary>
    internal static FormattedText DividerWords(GridDivider line, IBrush? brush) => Text(line.Words, DividerFace, DividerWordsSize, brush);

    private void DrawDivider(DrawingContext context, double top, double height)
    {
        if (divider is not { } line || line.Bottom < top || line.Y > top + height)
        {
            return;
        }

        var words = DividerWords(line, look.Brush(LookKeys.FaintWords));
        var middle = line.Y + line.Height / 2;
        context.DrawText(words, new Point(0, middle - words.Height / 2));
        var ruleFrom = words.Width + DividerRuleGap;
        if (ruleFrom < Bounds.Width)
        {
            // On a pixel's middle, so the hairline stays one pixel at 100 %.
            var ruleY = Math.Round(middle) + 0.5;
            context.DrawLine(new Pen(look.Brush(LookKeys.Divider), 1), new Point(ruleFrom, ruleY), new Point(Bounds.Width, ruleY));
        }
    }
}
