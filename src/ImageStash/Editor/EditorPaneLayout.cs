using Avalonia;

namespace ImageStash.Editor;

/// <summary>Where <see cref="EditorPane"/> places an open card inside the editor (G20, G21, F8).</summary>
public enum EditorPanePlace
{
    /// <summary>Docked in the picture's row beside the canvas, which refits beside it.</summary>
    Beside,

    /// <summary>Docked beneath the picture in place of the tool and option rows, which hide until it closes.</summary>
    Below,

    /// <summary>Floating over the editor beside its anchor, clamped inside the editor.</summary>
    Float,
}

/// <summary>
/// Pure placement rule for <see cref="EditorPane"/> (G20, G21, F8): decides whether a card docks beside the picture,
/// docks below it in a narrow window (colour picker), or floats over the editor (All fonts…), and computes its bounds.
/// </summary>
public static class EditorPaneLayout
{
    /// <summary>Gap around a floating card from its anchor and the editor's edges.</summary>
    public const double Gap = 6;

    /// <summary>Padding inside the card's border.</summary>
    public const double CardPadding = 12;

    /// <summary>Gap between a beside-docked card and the picture's room, and the editor's right edge.</summary>
    public const double DockGap = 10;

    /// <summary>Horizontal margin on a below-docked card.</summary>
    public const double BelowMarginX = 10;

    /// <summary>Top margin on a below-docked card.</summary>
    public const double BelowTopMargin = 8;

    /// <summary>
    /// Where a card whose beside-docked width is <paramref name="besideCardWidth"/> stands in an editor
    /// <paramref name="editorWidth"/> wide: beside the picture when the picture keeps at least that width beside it, else
    /// below the picture when <paramref name="docksBelowWhenNarrow"/> is set, else floating.
    /// </summary>
    public static EditorPanePlace Place(double editorWidth, double besideCardWidth, bool docksBelowWhenNarrow)
    {
        if (besideCardWidth > 0 && editorWidth - besideCardWidth - DockGap >= besideCardWidth)
        {
            return EditorPanePlace.Beside;
        }

        return docksBelowWhenNarrow ? EditorPanePlace.Below : EditorPanePlace.Float;
    }

    /// <summary>The clamped rectangle of a floating card inside an editor of <paramref name="editorSize"/>.</summary>
    public static Rect FloatingBounds(Size editorSize, Size cardSize, Rect anchor)
    {
        var top = anchor.Y - cardSize.Height - Gap;
        if (top < Gap)
        {
            top = anchor.Bottom + Gap;
        }

        var left = Math.Clamp(anchor.X + anchor.Width / 2 - cardSize.Width / 2, Gap, Math.Max(Gap, editorSize.Width - cardSize.Width - Gap));
        var clampedTop = Math.Clamp(top, Gap, Math.Max(Gap, editorSize.Height - cardSize.Height - Gap));
        return new Rect(left, clampedTop, cardSize.Width, cardSize.Height);
    }

    /// <summary>
    /// The picture's room and the below-docked card's bounds inside an editor of <paramref name="editorSize"/>, given the
    /// fixed heights above the picture (head, optional missing-font note), between the picture and the card (optional
    /// filmstrip), below the card (footer, paste line), and the card's own height.
    /// </summary>
    public static (Rect Picture, Rect Card) BelowBounds(
        Size editorSize, double abovePictureHeight, double betweenPictureAndCardHeight, double belowCardHeight, double cardHeight)
    {
        var cardWidth = Math.Max(0, editorSize.Width - 2 * BelowMarginX);
        var cardTop = editorSize.Height - belowCardHeight - cardHeight;
        var pictureBottom = cardTop - BelowTopMargin - betweenPictureAndCardHeight;
        var pictureHeight = Math.Max(0, pictureBottom - abovePictureHeight);
        var picture = new Rect(0, abovePictureHeight, editorSize.Width, pictureHeight);
        var card = new Rect(BelowMarginX, cardTop, cardWidth, cardHeight);
        return (picture, card);
    }

    /// <summary>
    /// Arranges a <see cref="ColorPicker"/> as one narrow column beside the picture (<paramref name="wide"/> false) or as a
    /// compact two-column strip docked beneath the picture (<paramref name="wide"/> true) so the picture stays in view at
    /// narrow window sizes while every control stays wholly inside the card (G20, G21).
    /// </summary>
    internal static void ArrangeColorPicker(
        Avalonia.Controls.Grid picker,
        Avalonia.Controls.Grid? outlinesPanel,
        Avalonia.Controls.Control? autoButton,
        Avalonia.Controls.Control? noneButton,
        Avalonia.Controls.StackPanel squareAndStrip,
        Avalonia.Controls.Control square,
        Avalonia.Controls.StackPanel controlsAndRecent,
        bool wide)
    {
        picker.Width = wide ? double.NaN : EditorPane.ContentWidth;
        picker.HorizontalAlignment = wide ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Left;
        picker.ColumnDefinitions = new Avalonia.Controls.ColumnDefinitions(wide ? "*,246" : "*");
        picker.RowDefinitions = new Avalonia.Controls.RowDefinitions(wide
            ? (outlinesPanel is null ? "Auto" : "Auto,Auto")
            : (outlinesPanel is null ? "Auto,Auto" : "Auto,Auto,Auto"));
        picker.RowSpacing = wide ? 8 : 10;
        picker.ColumnSpacing = wide ? 10 : 0;
        square.Height = wide ? 110 : 150;
        squareAndStrip.Spacing = wide ? 8 : 10;
        controlsAndRecent.Spacing = wide ? 6 : 10;
        var mainRow = outlinesPanel is null ? 0 : 1;
        if (outlinesPanel is not null && autoButton is not null && noneButton is not null)
        {
            outlinesPanel.ColumnDefinitions = new Avalonia.Controls.ColumnDefinitions(wide ? "*,Auto" : "*");
            outlinesPanel.RowDefinitions = new Avalonia.Controls.RowDefinitions(wide ? "Auto" : "Auto,Auto");
            outlinesPanel.ColumnSpacing = wide ? 6 : 0;
            outlinesPanel.RowSpacing = wide ? 0 : 2;
            Avalonia.Controls.Grid.SetRow(autoButton, 0);
            Avalonia.Controls.Grid.SetColumn(autoButton, 0);
            Avalonia.Controls.Grid.SetRow(noneButton, wide ? 0 : 1);
            Avalonia.Controls.Grid.SetColumn(noneButton, wide ? 1 : 0);
            Avalonia.Controls.Grid.SetRow(outlinesPanel, 0);
            Avalonia.Controls.Grid.SetColumn(outlinesPanel, 0);
            Avalonia.Controls.Grid.SetColumnSpan(outlinesPanel, wide ? 2 : 1);
        }

        Avalonia.Controls.Grid.SetRow(squareAndStrip, mainRow);
        Avalonia.Controls.Grid.SetColumn(squareAndStrip, 0);
        Avalonia.Controls.Grid.SetRow(controlsAndRecent, wide ? mainRow : mainRow + 1);
        Avalonia.Controls.Grid.SetColumn(controlsAndRecent, wide ? 1 : 0);
    }
}
