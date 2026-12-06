using Avalonia;
using Avalonia.Controls;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Where the open shortcut's flyout is placed from, in physical pixels (G1): the pointer at the press, and the text caret
/// of the focused control in the app the user came from; either null when it could not be found; and, read only when the
/// pointer could not be, the window in front at the press, whose display is the active one.
/// </summary>
public sealed record SummonAnchor(PixelPoint? Pointer, PixelRect? Caret = null, PixelRect? FrontWindow = null);

/// <summary>What Esc does: an open tag list closes first, then a tag field cancels, then the preview closes, then the search clears, then the flyout hides (G2, G5, G17).</summary>
public enum EscapeAction
{
    ClosePicker,
    CancelTagField,
    ClosePreview,
    ClearSearch,
    Hide,
    Nothing,
}

/// <summary>
/// Where the summon shows the window, and when it hides (G1, G2): the rules as arithmetic on physical pixels, so a
/// window sized in device-independent units lands whole on a display of any scaling (E1). A size is raised to the
/// window's minimum, scaled by the target display's scaling, and reduced to fit its working area, only for that
/// showing; the remembered size stays.
/// </summary>
public static class Summon
{
    /// <summary>The space between the flyout and the tray icon, in device-independent units.</summary>
    public const double IconGap = 12;

    /// <summary>
    /// The strip along the pinned window's top edge the user grabs it by, its title bar's height, in device-independent
    /// units: fixed, since the frame Windows gives it is known only once it shows.
    /// </summary>
    public const double TitleStrip = 32;

    /// <summary>
    /// The flyout summoned from the tray (G1): above the tray icon, or below it when the taskbar is at the top,
    /// centred on the icon where the display allows, and always wholly inside the working area of the icon's display.
    /// With no icon rectangle, centred on the primary display's working area.
    /// </summary>
    public static PixelRect AboveTrayIcon(PixelRect? icon, IReadOnlyList<Display> displays, WindowSize size)
    {
        if (icon is not { } at)
        {
            return Centred(Primary(displays), size);
        }

        var display = DisplayAt(at.Center, displays);
        return AboveIcon(at, display, SizeOn(display, size));
    }

    /// <summary>The flyout's left edge left of the caret's, in device-independent units.</summary>
    public const double CaretInset = 28;

    /// <summary>The space between the flyout and the caret's line, in device-independent units.</summary>
    public const double CaretGap = 8;

    /// <summary>
    /// The flyout summoned by the open shortcut (G1): beside the caret, its left edge <see cref="CaretInset"/> left of
    /// the caret's and its bottom <see cref="CaretGap"/> above the caret's top, or that gap below the caret's bottom when
    /// the working area above has no room for it; when neither has, that gap right of the caret, else left of it,
    /// centred on its line, narrowed to the wider side's room when neither side has room for its width, so the caret
    /// stays in sight, but never below the window's minimum width, over the caret when no side has room for even that;
    /// without a caret, its top-left corner at the pointer; without either, centred on the active
    /// display, the one of the window in front at the press, else the primary display. Always moved the least distance
    /// that puts it wholly inside the working area of the caret's or the pointer's display, and sized by that display's
    /// scaling.
    /// </summary>
    public static PixelRect AtAnchor(SummonAnchor anchor, IReadOnlyList<Display> displays, WindowSize size)
    {
        if (anchor.Caret is { } caret)
        {
            return BesideCaret(caret, displays, size);
        }

        if (anchor.Pointer is not { } pointer)
        {
            return Centred(anchor.FrontWindow is { } front ? DisplayAt(front.Center, displays) : Primary(displays), size);
        }

        return TopLeftAt(pointer, displays, size);
    }

    /// <summary>
    /// A notification (G16): above the tray icon when its rectangle lies on the primary display, else above that
    /// display's bottom-right working-area corner, and always wholly inside the primary display's working area; one
    /// <paramref name="on"/> another display (a paste that could not be made, asked while the stash window stood there,
    /// G8, or a capture whose region was there) above that display's bottom-right working-area corner instead, sized by
    /// its scaling, wholly inside its working area as <paramref name="displays"/> report it now, or as the primary's when
    /// that display is no longer among them. While the stash window stands at <paramref name="clearOf"/> over that place,
    /// clear of it instead (<see cref="ClearOf"/>), on the side of it the window <paramref name="standing"/> there already
    /// takes where that side still holds it.
    /// </summary>
    public static PixelRect NotificationPlace(PixelRect? icon, IReadOnlyList<Display> displays, WindowSize size, Display? on = null, PixelRect? clearOf = null, PixelRect? standing = null)
    {
        var primary = Primary(displays);
        // Found again by its bounds: a taskbar or scaling changed there since keeps the notification inside it; a display
        // gone counts as none, so a window placed again never goes back to where no display is (G1).
        var display = on is { IsPrimary: false } ? StillShown(on, displays) ?? primary : primary;
        // Sized to its words alone: a notification never holds the editor, so the window's minimum is not its own.
        var scaled = Scaled(display, size);
        var usual = display == primary && icon is { } at && primary.Bounds.Contains(at.Center)
            ? AboveIcon(at, primary, scaled)
            : AboveCorner(display, scaled);
        return clearOf is { } window ? ClearOf(usual, window, display, standing) : usual;
    }

    /// <summary>
    /// The flyout a click on a notification opens (G1, G16): above the tray icon as from the tray, or, from a notification
    /// that stood <paramref name="stoodOn"/> another display still among <paramref name="displays"/>, above that display's
    /// bottom-right working-area corner, where the notification stood, at <paramref name="size"/> sized by its scaling
    /// and wholly inside its working area; a display no longer shown counts as none.
    /// </summary>
    public static PixelRect FromNotification(PixelRect? icon, IReadOnlyList<Display> displays, WindowSize size, Display? stoodOn) =>
        stoodOn is { IsPrimary: false } && StillShown(stoodOn, displays) is { } display
            ? AboveCorner(display, SizeOn(display, size))
            : AboveTrayIcon(icon, displays, size);

    /// <summary>
    /// A notifications window's <paramref name="usual"/> place on <paramref name="display"/>, while the stash window stands
    /// at <paramref name="window"/> (G16): kept where it does not meet the window; else <see cref="IconGap"/> above the
    /// window, right-aligned to it, else left of it, else right of it, bottom-aligned to it, each moved the least distance
    /// that puts it wholly inside the display's working area, the first that then does not meet the window; where none
    /// is clear, the usual place, over it, at its own size. The side <paramref name="standing"/> already takes, clear of
    /// the window, is tried first, so a stack that grows or shrinks beside the same window does not jump to another side.
    /// </summary>
    private static PixelRect ClearOf(PixelRect usual, PixelRect window, Display display, PixelRect? standing)
    {
        if (!usual.Intersects(window))
        {
            return usual;
        }

        var gap = (int)Math.Round(IconGap * display.Scaling);
        var area = display.WorkingArea;
        var (width, height) = (usual.Width, usual.Height);
        PixelRect[] beside =
        [
            new(window.Right - width, window.Y - gap - height, width, height),
            new(window.X - gap - width, window.Bottom - height, width, height),
            new(window.Right + gap, window.Bottom - height, width, height),
            new(window.Right - width, window.Bottom + gap, width, height),
        ];
        var side = standing is not { } now || now.Intersects(window) ? -1
            : now.Bottom <= window.Y ? 0
            : now.Right <= window.X ? 1
            : now.X >= window.Right ? 2
            : now.Y >= window.Bottom ? 3
            : -1;
        var tried = side < 0 ? beside : beside.Skip(side).Take(1).Concat(beside.Where((_, i) => i != side));
        return tried.Select(place => Inside(area, place)).FirstOrDefault(place => !place.Intersects(window), usual);
    }

    /// <summary>Whether <paramref name="first"/> and <paramref name="second"/> refer to the same display, by stable identity when available else bounds.</summary>
    public static bool SameDisplay(Display first, Display second) =>
        first.Id is { Length: > 0 } firstId && second.Id is { Length: > 0 } secondId
            ? string.Equals(firstId, secondId, StringComparison.OrdinalIgnoreCase)
            : first.Bounds == second.Bounds;

    /// <summary>The display among <paramref name="displays"/> that is still <paramref name="other"/>, found by <see cref="SameDisplay"/>; null when none is.</summary>
    public static Display? StillShown(Display other, IReadOnlyList<Display> displays) =>
        displays.FirstOrDefault(d => !d.IsPrimary && SameDisplay(d, other));

    /// <summary><paramref name="size"/> above <paramref name="display"/>'s bottom-right working-area corner, <see cref="IconGap"/> from its edges, wholly inside it.</summary>
    private static PixelRect AboveCorner(Display display, (int Width, int Height) size)
    {
        var gap = (int)Math.Round(IconGap * display.Scaling);
        var area = display.WorkingArea;
        return Inside(area, new PixelRect(area.Right - gap - size.Width, area.Bottom - gap - size.Height, size.Width, size.Height));
    }

    /// <summary>
    /// The display a window at <paramref name="window"/> stands on: the one holding most of it, as Windows scales a window
    /// by; else, lying on none, the one nearest its centre.
    /// </summary>
    public static Display StandsOn(PixelRect window, IReadOnlyList<Display> displays) => Holding(window, displays) ?? DisplayAt(window.Center, displays);

    /// <summary>The space between the Settings page and the stash window it opens beside, in device-independent units.</summary>
    public const double PageGap = 12;

    /// <summary>
    /// The Settings page opened afresh, <paramref name="size"/> its whole window: asked from the stash window standing at
    /// <paramref name="asker"/>, on the display that window stands on (<see cref="StandsOn"/>), sized by that display's
    /// scaling and wholly inside its working area, beside the window, right of it else left of it, <see cref="PageGap"/>
    /// apart or as near as the side allows, its top level with the window's where the area allows, so the two do not
    /// overlap; centred on that display where neither side has room.
    /// Asked with no window (the tray menu, a notification), centred on the primary display.
    /// </summary>
    public static PixelRect SettingsPlace(PixelRect? asker, IReadOnlyList<Display> displays, WindowSize size)
    {
        if (asker is not { } window)
        {
            return Centred(Primary(displays), size);
        }

        var display = StandsOn(window, displays);
        // Sized as when centred, so the page is the same size beside the window or over it.
        var (width, height) = SizeOn(display, size);
        var gap = (int)Math.Round(PageGap * display.Scaling);
        var area = display.WorkingArea;
        // Beside it wherever the side holds the page, the gap narrowed to the room there is: never over it while it fits.
        var x = window.Right >= area.X && area.Right - window.Right >= width ? Math.Min(window.Right + gap, area.Right - width)
            : window.X <= area.Right && window.X - area.X >= width ? Math.Max(window.X - gap - width, area.X)
            : (int?)null;
        return x is { } beside
            ? Inside(area, new PixelRect(beside, window.Y, width, height))
            : Centred(display, size);
    }

    /// <summary>The display holding most of <paramref name="rect"/>, as Windows scales a window by; null when it lies on none.</summary>
    private static Display? Holding(PixelRect rect, IReadOnlyList<Display> displays)
    {
        var holding = displays.MaxBy(d => Area(d.Bounds.Intersect(rect)))!;
        return Area(holding.Bounds.Intersect(rect)) > 0 ? holding : null;
    }

    /// <summary>
    /// The pinned window shown afresh: where the user last left it; when it has not been placed, pinned from the
    /// <paramref name="flyout"/> standing there, where that flyout stands, else (the first run, with no flyout showing)
    /// centred on the primary display; a place whose title strip lies on no display's working area, as when the display
    /// it was left on is gone, is brought wholly onto the nearest one (G1, G2). A place the user left across a display's
    /// edge with its title bar reachable is kept.
    /// </summary>
    public static PixelRect Pinned(WindowPosition? position, IReadOnlyList<Display> displays, WindowSize size, PixelRect? flyout = null)
    {
        if (position is null)
        {
            return flyout is { } standing ? InPlaceOf(standing, displays, size) : Centred(Primary(displays), size);
        }

        var at = new PixelPoint(position.X, position.Y);
        var display = DisplayAt(at, displays);
        var (width, height) = SizeOn(display, size);
        var placed = new PixelRect(at.X, at.Y, width, height);
        // Windows scales a window by the display holding most of it, which sets both its physical size and title bar height (E1, G2).
        var holding = Holding(placed, displays) ?? display;
        if (holding.Scaling != display.Scaling)
        {
            (width, height) = SizeOn(holding, size);
            placed = new PixelRect(at.X, at.Y, width, height);
            holding = Holding(placed, displays) ?? holding;
        }

        var strip = new PixelRect(at.X, at.Y, width, Math.Min(height, (int)Math.Ceiling(TitleStrip * holding.Scaling)));
        if (displays.Any(d => d.WorkingArea.Intersects(strip)))
        {
            return placed;
        }

        var (fallbackWidth, fallbackHeight) = SizeOn(holding, size);
        return Inside(holding.WorkingArea, new PixelRect(at.X, at.Y, fallbackWidth, fallbackHeight));
    }

    /// <summary>
    /// The first pin's place: at <paramref name="size"/>, the pinned window's and never the flyout's, sized by the
    /// flyout's display, its top-left at the flyout's, as an unpin puts the flyout's top-left back at the window's, and
    /// moved the least distance that puts it wholly inside that display's working area (G1, G2, E1).
    /// </summary>
    private static PixelRect InPlaceOf(PixelRect flyout, IReadOnlyList<Display> displays, WindowSize size)
    {
        var display = DisplayAt(flyout.Center, displays);
        var (width, height) = SizeOn(display, size);
        return Inside(display.WorkingArea, new PixelRect(flyout.X, flyout.Y, width, height));
    }

    /// <summary>Unpinned by its button: a flyout where the window is, at the flyout size, wholly on its display.</summary>
    public static PixelRect Unpinned(PixelPoint at, IReadOnlyList<Display> displays, WindowSize size) => TopLeftAt(at, displays, size);

    /// <summary>
    /// The smallest client the window takes on <paramref name="display"/>, in device-independent units: the window's
    /// minimum, lowered on a display whose working area, less the window's <paramref name="frame"/>, is smaller, so the
    /// window is still wholly on screen there (G1), where the editor's rows may not fit (G20, G21).
    /// </summary>
    public static WindowSize MinimumOn(Display display, Size frame) => new(
        Math.Min(WindowSize.Minimum.Width, Math.Max(1, display.WorkingArea.Width / display.Scaling - frame.Width)),
        Math.Min(WindowSize.Minimum.Height, Math.Max(1, display.WorkingArea.Height / display.Scaling - frame.Height)));

    /// <summary>
    /// Where the window lies once it has its real <paramref name="size"/>, frame included, which exceeds a place sized to
    /// the minimum by the frame, since the minimum is the client's: a place wholly inside a display's working area is
    /// moved the least distance that keeps the whole window inside it (G1); any other place, as a pinned window the user
    /// left across a display's edge, keeps its corner (G2).
    /// </summary>
    public static PixelRect Grown(PixelRect place, PixelSize size, IReadOnlyList<Display> displays)
    {
        var grown = new PixelRect(place.Position, size);
        return displays.FirstOrDefault(d => d.WorkingArea.Contains(place)) is { } holding ? Inside(holding.WorkingArea, grown) : grown;
    }

    /// <summary>The displays as <paramref name="screens"/> reports them, or one 1280×720 display when it reports none.</summary>
    public static IReadOnlyList<Display> DisplaysOf(Screens screens)
    {
        var displays = screens.All.Select(s => new Display(s.Bounds, s.WorkingArea, s.Scaling, s.IsPrimary)).ToList();
        return displays.Count > 0 ? displays : [new Display(new PixelRect(0, 0, 1280, 720), new PixelRect(0, 0, 1280, 720), 1, true)];
    }

    /// <summary>The display whose bounds hold <paramref name="point"/>, else the nearest.</summary>
    public static Display DisplayAt(PixelPoint point, IReadOnlyList<Display> displays) =>
        // Exclusive: a display's right and bottom edges are the next display's first column and row, which Contains counts
        // as this display's too, so a place on a display's left edge would be sized by its neighbour's scaling (E1).
        displays.FirstOrDefault(d => d.Bounds.ContainsExclusive(point)) ?? displays.MinBy(d => Distance(d.Bounds, point))!;

    /// <summary>
    /// Losing focus to another app, the open shortcut and Enter's paste hide the flyout, unless a dialog it opened is up,
    /// a drag it started is in progress or an edit is open; none hides the pinned window (G2).
    /// </summary>
    public static bool FlyoutHides(bool pinned, bool dialogUp, bool dragInProgress, bool editOpen) => !pinned && !dialogUp && !dragInProgress && !editOpen;

    /// <summary>
    /// Whether a hide closes the open preview first, so the next summon lands in the search box (G1): every hide of the
    /// flyout does, Close on the pinned window, which unpins it, included; not while the window stays pinned
    /// (<paramref name="pinnedAfter"/>), not the hide a capture makes and puts back (G3), not a preview an open edit covers,
    /// which Save returns to (G26), and not one whose name or tag field holds text not yet committed (G19).
    /// </summary>
    public static bool HideClosesPreview(bool pinnedAfter, bool capturePutsBack, bool editOpen, bool fieldHoldsTypedText) =>
        !pinnedAfter && !capturePutsBack && !editOpen && !fieldHoldsTypedText;

    /// <summary>Esc closes an open tag list and nothing else, else the preview, else clears the search or Untagged, else hides the flyout; pinned, it goes no further (G2, G5).</summary>
    public static EscapeAction OnEscape(string searchText, bool pinned, bool previewOpen, bool pickerOpen = false, bool untaggedOnly = false) =>
        pickerOpen ? EscapeAction.ClosePicker
        : previewOpen ? EscapeAction.ClosePreview
        : Listing.HasClearableSearch(searchText, untaggedOnly) ? EscapeAction.ClearSearch
        : pinned ? EscapeAction.Nothing
        : EscapeAction.Hide;

    /// <summary>
    /// Runs Esc's one rule in order (G2, G5, G17): closes open tag lists, else cancels a tag field taking keys, else
    /// dismisses the preview, else clears the search and Untagged together, else hides the flyout; pinned, it goes no
    /// further. Returns the action taken and the listing work it started, if any.
    /// </summary>
    public static (EscapeAction Action, Task Work) RunEscape(
        Listing listing,
        bool pinned,
        bool previewOpen,
        bool pickerOpen,
        Action closePickers,
        Action closePreview,
        Action hideWindow,
        bool tagFieldTakingKeys = false,
        Action? cancelTagField = null,
        string? searchText = null)
    {
        if (!pickerOpen && tagFieldTakingKeys && cancelTagField is not null)
        {
            cancelTagField();
            return (EscapeAction.CancelTagField, Task.CompletedTask);
        }

        var action = OnEscape(searchText ?? listing.Query, pinned, previewOpen, pickerOpen, listing.UntaggedOnly);
        return action switch
        {
            EscapeAction.ClosePicker => Run(action, closePickers),
            EscapeAction.ClosePreview => Run(action, closePreview),
            EscapeAction.ClearSearch => (action, listing.ClearSearch()),
            EscapeAction.Hide => Run(action, hideWindow),
            _ => (action, Task.CompletedTask),
        };
    }

    private static (EscapeAction Action, Task Work) Run(EscapeAction action, Action act)
    {
        act();
        return (action, Task.CompletedTask);
    }

    private static Display Primary(IReadOnlyList<Display> displays) => displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];

    /// <summary>The size on the display under <paramref name="at"/>, its top-left corner there, wholly inside that display's working area.</summary>
    private static PixelRect TopLeftAt(PixelPoint at, IReadOnlyList<Display> displays, WindowSize size)
    {
        var display = DisplayAt(at, displays);
        var (width, height) = SizeOn(display, size);
        return Inside(display.WorkingArea, new PixelRect(at.X, at.Y, width, height));
    }

    private static PixelRect BesideCaret(PixelRect caret, IReadOnlyList<Display> displays, WindowSize size)
    {
        var display = DisplayAt(caret.TopLeft, displays);
        var (width, height) = SizeOn(display, size);
        var inset = (int)Math.Round(CaretInset * display.Scaling);
        var gap = (int)Math.Round(CaretGap * display.Scaling);
        var area = display.WorkingArea;
        var above = caret.Y - gap - height;
        var below = caret.Bottom + gap;
        if (above >= area.Y)
        {
            return Inside(area, new PixelRect(caret.X - inset, above, width, height));
        }

        if (below + height <= area.Bottom)
        {
            return Inside(area, new PixelRect(caret.X - inset, below, width, height));
        }

        // Taller than the room above and below the caret's line: beside it, so the caret stays in sight.
        var side = caret.Y + caret.Height / 2 - height / 2;
        if (caret.Right + gap + width <= area.Right)
        {
            return Inside(area, new PixelRect(caret.Right + gap, side, width, height));
        }

        if (caret.X - gap - width >= area.X)
        {
            return Inside(area, new PixelRect(caret.X - gap - width, side, width, height));
        }

        // Wider than the room on either side too, as on a small display scaled up: narrowed, for this showing only, to
        // the wider side's room, so the caret stays in sight and the flyout wholly on screen; never below the window's
        // minimum width, which then lies over the caret, since the editor's rows need that width (G1, G20, G21).
        var least = Math.Min(width, (int)Math.Round(WindowSize.Minimum.Width * display.Scaling));
        var rightRoom = area.Right - (caret.Right + gap);
        var leftRoom = caret.X - gap - area.X;
        return rightRoom >= leftRoom
            ? Inside(area, new PixelRect(caret.Right + gap, side, Math.Max(least, rightRoom), height))
            : Inside(area, new PixelRect(area.X, side, Math.Max(least, leftRoom), height));
    }

    /// <summary>
    /// <paramref name="size"/>, in physical pixels, above <paramref name="icon"/> on <paramref name="display"/>, or below
    /// it when the taskbar is at the top, centred on the icon where the display allows, wholly inside the working area.
    /// </summary>
    private static PixelRect AboveIcon(PixelRect icon, Display display, (int Width, int Height) size)
    {
        var gap = (int)Math.Round(IconGap * display.Scaling);
        var taskbarBelow = icon.Center.Y >= display.Bounds.Center.Y;
        var x = icon.Center.X - size.Width / 2;
        var y = taskbarBelow ? icon.Y - gap - size.Height : icon.Bottom + gap;
        return Inside(display.WorkingArea, new PixelRect(x, y, size.Width, size.Height));
    }

    private static PixelRect Centred(Display display, WindowSize size)
    {
        var (width, height) = SizeOn(display, size);
        var area = display.WorkingArea;
        return new PixelRect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>
    /// The window's size in physical pixels on <paramref name="display"/>: raised to the window's minimum, below which it
    /// takes no size (G20, G21), and no larger than the working area, as <see cref="MinimumOn"/> yields to it.
    /// </summary>
    private static (int Width, int Height) SizeOn(Display display, WindowSize size) =>
        Scaled(display, new WindowSize(Math.Max(size.Width, WindowSize.Minimum.Width), Math.Max(size.Height, WindowSize.Minimum.Height)));

    /// <summary>The size in physical pixels on <paramref name="display"/>, no larger than its working area.</summary>
    private static (int Width, int Height) Scaled(Display display, WindowSize size) => (
        Math.Clamp((int)Math.Round(size.Width * display.Scaling), 1, Math.Max(1, display.WorkingArea.Width)),
        Math.Clamp((int)Math.Round(size.Height * display.Scaling), 1, Math.Max(1, display.WorkingArea.Height)));

    /// <summary>
    /// Moves <paramref name="rect"/> the least distance that puts it wholly inside <paramref name="area"/>; a rectangle
    /// larger than the area, by a pixel's rounding, at the area's left or top edge.
    /// </summary>
    private static PixelRect Inside(PixelRect area, PixelRect rect) => new(
        Math.Max(area.X, Math.Min(rect.X, area.Right - rect.Width)),
        Math.Max(area.Y, Math.Min(rect.Y, area.Bottom - rect.Height)),
        rect.Width,
        rect.Height);

    private static long Area(PixelRect rect) => (long)rect.Width * rect.Height;

    private static double Distance(PixelRect bounds, PixelPoint point)
    {
        var dx = Math.Max(0, Math.Max(bounds.X - point.X, point.X - bounds.Right));
        var dy = Math.Max(0, Math.Max(bounds.Y - point.Y, point.Y - bounds.Bottom));
        return Math.Sqrt((double)dx * dx + (double)dy * dy);
    }
}
