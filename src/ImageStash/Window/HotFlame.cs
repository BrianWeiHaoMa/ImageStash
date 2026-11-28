using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace ImageStash.Window;

/// <summary>
/// The flame mark for Hot in <see cref="ChipRow"/> (G4, F10): drawn at 16 × 16 in the chip's own foreground brush
/// because Segoe Fluent Icons carries no flame glyph, so it turns with the chip's resting, hovered and lit states in
/// light and dark alike. Geometry is parsed on first render because <see cref="Geometry.Parse"/> needs a platform.
/// </summary>
public sealed class HotFlame : Control
{
    public const string PathData =
        "M 8.6,0.9 C 11.6,3.5 13.6,6.8 13.6,10.1 C 13.6,13.0 11.2,15.1 8.0,15.1 " +
        "C 4.8,15.1 2.4,12.9 2.4,9.9 C 2.4,7.8 3.4,6.0 4.9,4.7 C 4.8,6.2 5.4,7.3 6.4,7.8 " +
        "C 6.1,5.1 7.0,2.7 8.6,0.9 Z " +
        "M 8.4,7.8 C 9.7,9.1 10.4,10.5 10.4,11.8 C 10.4,13.2 9.4,14.9 8.0,15.1 " +
        "C 6.6,14.9 5.6,13.3 5.6,11.8 C 5.6,10.4 6.7,9.0 8.4,7.8 Z";

    private static Geometry? geometry;

    static HotFlame() => AffectsRender<HotFlame>(TextElement.ForegroundProperty);

    public HotFlame()
    {
        Width = 16;
        Height = 16;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public static HotFlame Of() => new();

    public override void Render(DrawingContext context)
    {
        if (TextElement.GetForeground(this) is not { } brush)
        {
            return;
        }

        geometry ??= Geometry.Parse(PathData);
        var pen = new Pen(brush, 1.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, geometry);
    }
}
