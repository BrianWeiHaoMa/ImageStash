using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The preview's ‹ and › (G19, G7): the pointer's way to step to the previous and the next item of the grid's list, as
/// Left and Right do, through <see cref="PreviewStepClicks"/>. Two round glyph buttons laid over the left and right
/// edges of the picture's row (<see cref="Over"/>), never taking room from it, so a picture keeps its own size (G19), and
/// faint until the pointer is over that row, where they show at full strength. Neither the picture's
/// child nor focusable, so a press on one neither pauses the picture nor moves focus: a name or tag in edit stays in its
/// field until the click's act commits it, and Tab's round in the preview is unchanged. Each is unavailable, and faint,
/// where its step shows no item, and has a name a screen reader reads. On the dark pill with a white glyph in either
/// take, as the picture's play mark, so each reads over a white picture and a black one (G6, F10).
/// </summary>
public sealed class PreviewStepButtons : Panel
{
    // Faint, never two solid discs over a picture nobody is pointing at, yet where the pointer finds them; an unavailable
    // one is fainter still (LookStyles).
    private const double AtRest = 0.3;

    /// <summary>The diameter of ‹ and › in device-independent units.</summary>
    public const double ButtonSize = 32;

    // Preview layout heights in device-independent units: head (36 + 10 + 8 = 54), actions (32 + 12 = 44),
    // two lines of facts + one-line unfocused tag box (~106), three lines of facts + tags at TagFieldScroller.MaxHeight 148 (~236).
    private const double HeadAndActionsHeight = 54 + 44;
    private const double MinBottomHeight = 106;
    private const double MaxBottomHeight = 236;

    private readonly Border backSlot;
    private readonly Border onSlot;

    public PreviewStepButtons()
    {
        Opacity = AtRest;
        Back = Made(StepWay.Back, "");
        On = Made(StepWay.On, "");
        backSlot = Slot(Back, HorizontalAlignment.Left);
        onSlot = Slot(On, HorizontalAlignment.Right);
        Children.Add(backSlot);
        Children.Add(onSlot);
        Show(back: false, on: false);
    }

    /// <summary>Raised by a click on ‹ (<see cref="StepWay.Back"/>) or › (<see cref="StepWay.On"/>).</summary>
    public event Action<StepWay>? Clicked;

    /// <summary>‹, the step back.</summary>
    public Button Back { get; }

    /// <summary>›, the step on.</summary>
    public Button On { get; }

    /// <summary>
    /// The picture's row: <paramref name="picture"/> with the buttons laid over it, faint while the pointer is away from
    /// the row and at full strength while it is over the picture or either button.
    /// </summary>
    public Panel Over(Control picture)
    {
        // After the picture so above it, never its child: a press on one neither pauses it nor focuses it (G19).
        var row = new Panel { Children = { picture, this } };
        row.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsPointerOverProperty)
            {
                Opacity = row.IsPointerOver ? 1 : AtRest;
            }
        };
        return row;
    }

    /// <summary>Each available exactly where <paramref name="clicks"/> says its step shows an item.</summary>
    public void Show(PreviewStepClicks clicks) => Show(clicks.Available(StepWay.Back), clicks.Available(StepWay.On));

    /// <summary>What a screen reader reads for the button stepping <paramref name="way"/>.</summary>
    public static string Name(StepWay way) => way == StepWay.Back ? "Previous" : "Next";

    /// <summary>The tooltip of the button stepping <paramref name="way"/>: what it does and the key that does the same.</summary>
    public static string Tip(StepWay way) => way == StepWay.Back ? "Previous (Left)" : "Next (Right)";

    /// <summary>
    /// The fixed top offset of ‹ and › inside the picture row for a preview of <paramref name="previewHeight"/> (G19):
    /// worked out from the preview's height alone, never from the picture row's changing height, so both buttons stand at
    /// one height across pictures regardless of facts lines, tag count, or suggestions, while staying inside the picture's
    /// band at every window size down to <see cref="Store.WindowSize.Minimum"/>.
    /// </summary>
    public static double ButtonTop(double previewHeight)
    {
        if (!double.IsFinite(previewHeight) || previewHeight <= 0)
        {
            return 0;
        }

        var minBand = Math.Max(ButtonSize, previewHeight - HeadAndActionsHeight - MaxBottomHeight);
        var maxBand = Math.Max(minBand, previewHeight - HeadAndActionsHeight - MinBottomHeight);
        var centre = (minBand + maxBand) / 4;
        return Math.Clamp(Math.Round(centre - ButtonSize / 2), 0, Math.Max(0, minBand - ButtonSize));
    }

    /// <summary>Places ‹ and › at the fixed height for a preview of <paramref name="previewHeight"/>.</summary>
    public void PlaceForPreview(double previewHeight)
    {
        var margin = new Thickness(8, ButtonTop(previewHeight), 8, 0);
        backSlot.Margin = margin;
        onSlot.Margin = margin;
    }

    /// <summary>The top offset currently applied to ‹ and › inside the picture row.</summary>
    public double PlacedTop => backSlot.Margin.Top;

    private void Show(bool back, bool on)
    {
        Back.IsEnabled = back;
        On.IsEnabled = on;
    }

    /// <summary>
    /// Holds a button at its fixed height and absorbs presses while the button is disabled, so a click on an unavailable
    /// ‹ or › never falls through to the picture behind it to steal focus or commit a field's draft (G19).
    /// </summary>
    private static Border Slot(Button button, HorizontalAlignment side)
    {
        var slot = new Border
        {
            Child = button,
            Background = Avalonia.Media.Brushes.Transparent,
            Width = ButtonSize,
            Height = ButtonSize,
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0),
            Focusable = false,
        };
        slot.PointerPressed += (_, e) =>
        {
            if (!button.IsEnabled)
            {
                e.Handled = true;
            }
        };
        return slot;
    }

    private Button Made(StepWay way, string glyph)
    {
        var button = new Button
        {
            Content = IconGlyph.Of(glyph, 14),
            Width = ButtonSize,
            Height = ButtonSize,
            Padding = default,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            // As the chips: a click leaves focus, and a name or tag in edit, where they are (G19).
            Focusable = false,
        };
        button.Classes.Add(LookStyles.PictureButton);
        AutomationProperties.SetAutomationId(button, way == StepWay.Back ? "Previous" : "Next");
        AutomationProperties.SetName(button, Name(way));
        ToolTipRule.Set(button, Tip(way));
        button.Click += (_, _) => Clicked?.Invoke(way);
        return button;
    }
}
