using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>A drag started from the grid: the pointer press and the selection bound at press time (G9).</summary>
public sealed record GridDrag(PointerPressedEventArgs Press, IReadOnlyList<StashItem> Items);

/// <summary>The badge a tile carries (G6): the file an animated item is handed over as; a still carries none.</summary>
public static class TileBadge
{
    /// <summary>The face the grid draws the badge's words in.</summary>
    // Segoe UI by name (F10): Avalonia 12.1.4 draws a Segoe UI Variable instance name at its default weight, dropping the SemiBold.
    public static readonly Typeface Face = new("Segoe UI", FontStyle.Normal, FontWeight.SemiBold, FontStretch.Normal);

    public static string? Of(StashItem item) =>
        !item.Facts.Animated ? null
        : Path.GetExtension(item.FileName).Equals(".webp", StringComparison.OrdinalIgnoreCase) ? "WEBP" : "GIF";
}

/// <summary>
/// The grid (G6): the listing's items in justified rows, drawn for the rows in view only, each tile its thumbnail over
/// the neutral tile, so transparency shows on it, with its badge, a favorite's star (<see cref="TileStar"/>), the
/// selection and, while the grid has focus, the
/// focused item's ring. Thumbnails are asked for the rows in view and a margin around them, never for the rest, so
/// 5,000 items show as fast as ten (G1, E4). One animated item plays, the one <see cref="Listing.PlayingItem"/> names
/// among the hovered and the focused tiles in view, and only while the window shows and nothing covers the grid (G6).
/// A click selects, with <c>Ctrl</c> and <c>Shift</c> as G17 says, and moves focus to the grid, as a click on the space
/// between or beyond the tiles does, leaving the selection as it is (G7); a double-click asks for the handoff, and with
/// <c>Ctrl</c> for the preview; a drag from a tile drags the selection out, and a right-click on a tile asks for the
/// item menu (G8, G9, G19).
/// </summary>
public sealed partial class ThumbnailGrid : Control
{
    /// <summary>How far beyond the view, in viewport heights, thumbnails are asked for ahead of scrolling.</summary>
    private const double AheadOfView = 1;

    /// <summary>How far the pointer moves with the left button down, in device-independent pixels, before a press on a tile becomes a drag (L2).</summary>
    private const double DragDistance = 4;

    /// <summary>The width of the selected tile's ring, in device-independent pixels.</summary>
    private const double RingWidth = 2;

    private static readonly Typeface IconFace = new("Segoe Fluent Icons", FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
    private static readonly IBrush BadgeBack = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));

    private readonly DrawnLook look;
    private readonly Listing listing;
    private readonly Thumbnails<Bitmap> thumbnails;
    private readonly Playback<Bitmap> playback;
    private readonly Func<ThumbnailSize> size;
    private IReadOnlyList<StashItem> laidOutItems = [];
    private int? laidOutElsewhere;
    private double laidOutWidth = double.NaN;
    private double laidOutRowHeight = double.NaN;
    private IReadOnlyList<GridRow> rows = [];
    private ScrollViewer? scroller;
    private ScrollContentPresenter? viewport;
    private TopLevel? window;
    private long? shownFocus;
    private int? shownFocusPlace;
    private int shownHeldReorders;

    private bool playQueued;

    /// <summary>The press on a tile a drag may start from, and its press-time selection snapshot, until the button is released or the drag starts.</summary>
    private (PointerPressedEventArgs Press, Point At, long PressedId, IReadOnlyList<StashItem> SelectedItems, int Replacements)? dragFrom;

    /// <summary>The selected tile a press landed on, with its press-time selection snapshot, which becomes the whole selection once the button is released without a drag.</summary>
    private (long PressedId, IReadOnlyList<StashItem> SelectedItems, int Replacements)? collapseTo;

    /// <summary>The last single-click tile, stash generation and Ctrl state, so rapid clicks across different tiles or stashes never double-click (G8, G19, N3).</summary>
    private (long TileId, int Replacements, bool Control)? lastClick;

    private bool covered;

    public ThumbnailGrid(Listing listing, Thumbnails<Bitmap> thumbnails, Func<ThumbnailSize> size)
    {
        look = new DrawnLook(this);
        this.listing = listing;
        this.thumbnails = thumbnails;
        this.size = size;
        playback = new Playback<Bitmap>(LocalClock.Instance, HeldFileRetry.Duration, FrameBitmap.Of,
            action => Dispatcher.UIThread.Post(action), bitmap => bitmap.Dispose(), thumbnails.ReadFailed);
        Focusable = true;
        ClipToBounds = false;
        // The focused tile's ring is the visible focus; the default rectangle round the whole grid would hide the edge tiles.
        FocusAdorner = null;
        thumbnails.Arrived += () =>
        {
            InvalidateVisual();
            // A tile just marked as unreadable stops playing.
            QueuePlay();
        };
        playback.Changed += InvalidateVisual;
        listing.Changed += OnListingChanged;
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
        AddHandler(ContextRequestedEvent, OnContextRequested);
        hoverTip = ToolTips.ForDrawnTarget(this);
        WatchHover();
    }

    /// <summary>
    /// Raised by a double-click on a tile without <c>Ctrl</c> or <c>Shift</c>, once its first click has made that tile
    /// the whole selection: the handoff's pointer path (G8).
    /// </summary>
    public event Action? TileDoubleClicked;

    /// <summary>
    /// Raised by a double-click on a tile with <c>Ctrl</c>, once it has made that tile the whole selection: the preview's
    /// pointer path (G19).
    /// </summary>
    public event Action? TilePreviewRequested;

    /// <summary>
    /// Raised, with the press and the selection bound at press time, once the pointer has moved a few pixels with the left button still down after a press on
    /// a tile without <c>Ctrl</c> or <c>Shift</c>: the drag-out of the selection as the press left it (G9).
    /// </summary>
    public event Action<GridDrag>? DragStarted;

    /// <summary>Raised, with where to open it in the grid's coordinates, once the selection is the one the item menu acts on (G8).</summary>
    public event Action<Rect>? ItemMenuRequested;

    /// <summary>The rows as last laid out, which the arrow keys move through (Listing.MoveFocus).</summary>
    public IReadOnlyList<GridRow> Rows => rows;

    /// <summary>Stops any playing animation immediately when the thumbnail size changes, so a fast round-trip always re-reads from disk (G6).</summary>
    public void StopPlayback() => playback.Play(null);

    /// <summary>Whether <paramref name="item"/> currently has a playing animation frame in the grid.</summary>
    internal bool IsPlaying(StashItem item) => playback.Frame(ThumbnailKey.Of(item, size())) is not null;

    /// <summary>Set while the preview covers the grid, whose animation is then the one playing, so no tile plays (G6).</summary>
    public bool Covered
    {
        get => covered;
        set
        {
            covered = value;
            if (value)
            {
                ClearPressState();
                ForgetPointer();
            }

            QueuePlay();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        scroller = this.FindAncestorOfType<ScrollViewer>();
        viewport = this.FindAncestorOfType<ScrollContentPresenter>();
        if (scroller is not null)
        {
            scroller.ScrollChanged += OnScrolled;
        }

        window = TopLevel.GetTopLevel(this);
        if (window is not null)
        {
            window.PropertyChanged += OnWindowChanged;
        }

        if (window is WindowBase windowBase)
        {
            windowBase.PositionChanged += OnHoverWindowMoved;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (scroller is not null)
        {
            scroller.ScrollChanged -= OnScrolled;
        }

        if (window is not null)
        {
            window.PropertyChanged -= OnWindowChanged;
        }

        if (window is WindowBase windowBase)
        {
            windowBase.PositionChanged -= OnHoverWindowMoved;
        }

        ClearPressState();
        ForgetPointer();
        scroller = null;
        viewport = null;
        window = null;
        playback.Play(null);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// An import is replacing the stash (G36): the play stopped and every thumbnail and read let go; completes once no
    /// file of the stash is open for the grid. Nothing is asked for or played again until the listing has a stash open.
    /// </summary>
    public Task LetGo()
    {
        ClearPressState();
        EndHover();
        playback.Play(null);
        thumbnails.LetGo();
        return Task.WhenAll(playback.Idle(), thumbnails.Idle());
    }

    private void ClearPressState()
    {
        dragFrom = null;
        collapseTo = null;
        lastClick = null;
    }

    private bool PressSelectionStillHolds(long pressedId, IReadOnlyList<StashItem> selectedAtPress, int replacements) =>
        listing.Replacements == replacements
        && listing.Selection.Contains(pressedId)
        && listing.Selection.Count == selectedAtPress.Count
        && selectedAtPress.All(item => listing.Selection.Contains(item.Id));

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : laidOutWidth;
        LayOut(double.IsFinite(width) ? width : 0);
        return new Size(Math.Max(0, width), rows.Count == 0 ? 0 : rows[^1].Y + rows[^1].Height + RoomBelow);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayOut(finalSize.Width);
        RevealRangeAfterReflow();
        Dispatcher.UIThread.Post(AskForThumbnails, DispatcherPriority.Background);
        QueuePlay();
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        var (top, height) = View();
        var (first, last) = JustifiedRows.InView(rows, top, height, 0);
        var corner = look.Radius(LookKeys.TileRadius);
        var neutral = look.Brush(LookKeys.TileGround);
        var hoverGround = look.Brush(LookKeys.TileHoverGround);
        var hoverBorder = new Pen(look.Brush(LookKeys.TileHoverBorder), 1);
        var accent = new Pen(look.Brush(LookKeys.SelectionRing), RingWidth);
        // Held inside the space between tiles, so a selected tile's ring never lies over its neighbour (G6).
        var standOff = Math.Clamp(look.Width(LookKeys.SelectionRingGap), 1, JustifiedRows.Gap - RingWidth - 0.5);
        // Keyboard focus fills the gap, beside the tile and inside the selection ring: on the window's ground, so it
        // shows on any picture, and apart from the selection's mark (G7).
        var ring = new Pen(look.Brush(LookKeys.FocusRing), standOff);
        var mark = look.Brush(LookKeys.TileMark);
        var badgeCorner = look.Radius(LookKeys.SmallRadius);
        var step = size();
        // The ground, before the tiles: Avalonia hit-tests a control by what it drew, so a click between or beyond the
        // tiles reaches the grid only where something, if only the transparent brush, was drawn (G7).
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        DrawDivider(context, top, height);
        var selected = new List<Rect>();
        Rect? focused = null;
        for (var r = first; r <= last; r++)
        {
            foreach (var tile in rows[r].Tiles)
            {
                var item = laidOutItems[tile.Index];
                var box = tile.Bounds;
                var rounded = new RoundedRect(box, corner);
                var hovered = hover.Item?.Id == item.Id;
                context.DrawRectangle(hovered ? hoverGround : neutral, null, rounded);
                var key = ThumbnailKey.Of(item, step);
                if ((playback.Frame(key) ?? thumbnails.Get(key)) is { } picture)
                {
                    using (context.PushClip(rounded))
                    {
                        context.DrawImage(picture, JustifiedRows.Cover(picture.PixelSize.Width, picture.PixelSize.Height, box.Width, box.Height), box);
                    }
                }
                else if (thumbnails.CouldNotRead(key, item.FilePath))
                {
                    var glyph = Text("", IconFace, 16, mark);
                    context.DrawText(glyph, box.Center - new Point(glyph.Width / 2, glyph.Height / 2));
                }

                if (hovered)
                {
                    context.DrawRectangle(null, hoverBorder, new RoundedRect(box.Deflate(0.5), Math.Max(0, corner - 0.5)));
                }

                if (TileBadge.Of(item) is { } badge)
                {
                    var label = Text(badge, TileBadge.Face, 11, Brushes.White);
                    var back = new Rect(box.X + 6, box.Y + 6, label.Width + 10, label.Height + 2);
                    context.DrawRectangle(BadgeBack, null, new RoundedRect(back, badgeCorner));
                    context.DrawText(label, back.TopLeft + new Point(5, 1));
                }

                TileStar.Draw(context, item, box, BadgeBack, Brushes.White);

                if (listing.Selection.Contains(item.Id))
                {
                    selected.Add(box);
                }

                if (IsFocused && listing.Focused == item.Id)
                {
                    focused = box;
                }
            }
        }

        // After every tile, and the focus ring last: two selected tiles side by side share the space between them, and
        // neither's ring then covers the other's focus mark (G7).
        foreach (var box in selected)
        {
            var reach = standOff + RingWidth / 2;
            context.DrawRectangle(null, accent, new RoundedRect(box.Inflate(reach), corner + reach));
        }

        if (focused is { } inFocus)
        {
            var reach = standOff / 2;
            context.DrawRectangle(null, ring, new RoundedRect(inFocus.Inflate(reach), corner + reach));
        }
    }

    /// <summary>
    /// A left press on the grid, on a tile or its blank space, or on the margin round it inside its scroller, gives it
    /// focus and changes nothing else (G7); whether it was one.
    /// </summary>
    public bool TakeFocusFrom(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return false;
        }

        Focus(NavigationMethod.Pointer);
        return true;
    }

    private Point PositionInGrid(PointerEventArgs e) =>
        e.GetPosition(this.IsAttachedToVisualTree() ? this : null);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        TrackPointer(e);
        dragFrom = null;
        collapseTo = null;
        if (!TakeFocusFrom(e))
        {
            lastClick = null;
            return;
        }

        var at = PositionInGrid(e);
        if (!LaidOutStale && TileAt(at) is { } tile)
        {
            var replacements = listing.Replacements;
            var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var sameTileDoubleClick = e.ClickCount == 2 && !shift && lastClick == (tile.Id, replacements, control);
            if (sameTileDoubleClick && control)
            {
                lastClick = null;
                // Its first click toggled the tile; the preview shows that tile alone, whichever way the toggle went.
                listing.Focus(tile.Id);
                TilePreviewRequested?.Invoke();
            }
            else if (control)
            {
                lastClick = shift ? null : (tile.Id, replacements, true);
                listing.Toggle(tile.Id);
            }
            else if (shift)
            {
                lastClick = null;
                listing.ExtendTo(tile.Id);
            }
            else if (sameTileDoubleClick)
            {
                lastClick = null;
                listing.Focus(tile.Id);
                TileDoubleClicked?.Invoke();
            }
            else
            {
                lastClick = (tile.Id, replacements, false);
                // A press on a selected tile keeps the selection, so several selected tiles drag out together; released
                // without a drag, it makes that tile the whole selection, as a press on any other tile does at once (G9, G17).
                if (listing.Selection.Contains(tile.Id))
                {
                    collapseTo = (tile.Id, listing.SelectedItems, replacements);
                }
                else
                {
                    listing.Focus(tile.Id);
                }

                var selectedAtPress = listing.SelectedItems;
                if (selectedAtPress.Any(item => item.Id == tile.Id))
                {
                    dragFrom = (e, at, tile.Id, selectedAtPress, replacements);
                }
            }
        }
        else
        {
            lastClick = null;
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        TrackPointer(e);
        if (dragFrom is { } from && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var moved = PositionInGrid(e) - from.At;
            if (Math.Abs(moved.X) >= DragDistance || Math.Abs(moved.Y) >= DragDistance)
            {
                dragFrom = null;
                collapseTo = null;
                lastClick = null;
                if (!PressSelectionStillHolds(from.PressedId, from.SelectedItems, from.Replacements))
                {
                    return;
                }

                ForgetPointer();
                DragStarted?.Invoke(new GridDrag(from.Press, from.SelectedItems));
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        TrackPointer(e);
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (collapseTo is { } collapse && PressSelectionStillHolds(collapse.PressedId, collapse.SelectedItems, collapse.Replacements))
        {
            listing.Focus(collapse.PressedId);
        }

        dragFrom = null;
        collapseTo = null;
    }

    /// <summary>
    /// A right-click on a tile, or the menu key while the grid has focus, asks for the item menu at that tile: a tile
    /// outside the selection becomes the whole selection first, and a selected one leaves it as it is, so the menu acts
    /// on what it shows (G8). Empty space has no menu.
    /// </summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var fromPointer = e.TryGetPosition(this, out var at);
        var tile = fromPointer ? TileAt(at) : rows.SelectMany(row => row.Tiles).FirstOrDefault(tile => tile.Id == listing.Focused);
        if (tile is null)
        {
            return;
        }

        e.Handled = true;
        if (!listing.Selection.Contains(tile.Id))
        {
            listing.Focus(tile.Id);
        }
        else if (fromPointer)
        {
            listing.SupersedeSelectionKeys();
        }

        Focus(NavigationMethod.Pointer);
        ForgetPointer();
        // A pixel at the pointer, never an empty rectangle: Avalonia cuts the anchor to the grid's bounds, and what that
        // leaves of an empty one is the grid's top-left corner.
        ItemMenuRequested?.Invoke(fromPointer ? new Rect(at, new Size(1, 1)) : tile.Bounds);
    }

    private void OnListingChanged()
    {
        if (listing.Items.Count == 0 && hover.Item is not null)
        {
            EndHover();
        }

        InvalidateMeasure();
        InvalidateVisual();
        // A fresh Hot or Recent order can move the selected item to the top. Bring it into view even when its identity is unchanged (G1, G7).
        var place = listing.Focused is { } focused ? listing.PlaceOf(focused) : null;
        var movedToTheTop = place == 0 && shownFocusPlace is > 0;
        var rangeEndMoved = listing.HasKeyboardRange && place != shownFocusPlace;
        var reordered = shownHeldReorders != listing.HeldReorders;
        shownFocusPlace = place;
        shownHeldReorders = listing.HeldReorders;
        if (NoteKeyMoves(listing.Focused != shownFocus || movedToTheTop || rangeEndMoved || reordered))
        {
            shownFocus = listing.Focused;
            Dispatcher.UIThread.Post(BringFocusedIntoView, DispatcherPriority.Background);
        }

        QueuePlay();
    }

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        InvalidateVisual();
        AskForThumbnails();
        UpdateHover();
        QueuePlay();
    }

    /// <summary>Hidden, shown or minimised, the window starts or stops the play.</summary>
    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Avalonia.Controls.Window.WindowStateProperty)
        {
            if (!ShowsGrid)
            {
                ForgetPointer();
            }

            RetryFocusReveal();
            QueuePlay();
        }
    }

    /// <summary>Settles which item plays once the events in hand have run, so it sees the window as they leave it.</summary>
    private void QueuePlay()
    {
        if (playQueued)
        {
            return;
        }

        playQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            playQueued = false;
            playback.Play(PlayRequest());
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// The one item to play (G6): the hovered tile, else the focused one, when animated, in view and readable; none
    /// while the grid does not show, its window hidden, minimised, covered by a state of the stash or by the preview.
    /// </summary>
    private ThumbnailRequest? PlayRequest()
    {
        if (!ShowsGrid || LaidOutStale)
        {
            return null;
        }

        var (top, height) = View();
        var (first, last) = JustifiedRows.InView(rows, top, height, 0);
        var step = size();
        StashItem? Playable(StashItem? item) => item is null || thumbnails.CouldNotRead(ThumbnailKey.Of(item, step), item.FilePath) ? null : item;
        var inView = Enumerable.Range(first, Math.Max(0, last - first + 1)).SelectMany(r => rows[r].Tiles);
        var focused = listing.Focused is { } id ? inView.FirstOrDefault(tile => tile.Id == id) : null;
        var playing = Listing.PlayingItem(Playable(HoveredTile()?.Item), Playable(focused is null ? null : laidOutItems[focused.Index]));
        return playing is null ? null : Request(laidOutItems.First(item => item.Id == playing), step);
    }

    private void LayOut(double width)
    {
        var rowHeight = JustifiedRows.RowHeight(size());
        var (items, elsewhere) = listing.ItemsAndElsewhere;
        if (ReferenceEquals(laidOutItems, items) && elsewhere == laidOutElsewhere && width == laidOutWidth && rowHeight == laidOutRowHeight)
        {
            return;
        }

        laidOutItems = items;
        laidOutElsewhere = elsewhere;
        laidOutWidth = width;
        laidOutRowHeight = rowHeight;
        (rows, divider) = JustifiedRows.LayoutWithDivider(items, elsewhere, Math.Max(1, width), rowHeight);
    }

    /// <summary>
    /// The rows laid out are of items the listing no longer holds, until the next layout: one of them may be of a stash an
    /// import is replacing, whose files nothing may open (G36), so nothing is asked for or played from them.
    /// </summary>
    private bool LaidOutStale => !ReferenceEquals(laidOutItems, listing.Items);

    /// <summary>Asks for the thumbnails of the rows in view first, then of those just below and above.</summary>
    private void AskForThumbnails()
    {
        if (LaidOutStale)
        {
            return;
        }

        var (top, height) = View();
        var (first, last) = JustifiedRows.InView(rows, top, height, 0);
        var (from, to) = JustifiedRows.InView(rows, top, height, height * AheadOfView);
        var order = Enumerable.Range(first, Math.Max(0, last - first + 1))
            .Concat(Enumerable.Range(last + 1, Math.Max(0, to - last)))
            .Concat(Enumerable.Range(from, Math.Max(0, Math.Min(first, to + 1) - from)).Reverse());
        var step = size();
        thumbnails.UseSize(step);
        thumbnails.Want(order
            .SelectMany(r => rows[r].Tiles)
            .Select(tile => Request(laidOutItems[tile.Index], step))
            .ToList());
    }

    /// <summary>An item's picture at the bound its tile needs at this size step, as a thumbnail and as the play ask for it.</summary>
    private ThumbnailRequest Request(StashItem item, ThumbnailSize step)
    {
        var rowHeight = JustifiedRows.RowHeight(step);
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return new(ThumbnailKey.Of(item, step), item.FilePath, item.Name,
            Thumbnails<Bitmap>.Bound(item.Facts, rowHeight, scaling),
            Thumbnails<Bitmap>.TileSize(item.Facts, rowHeight, scaling));
    }

    /// <summary>The tile under <paramref name="point"/>, which every pointer path asks: none on the space between rows or on the divider (G7).</summary>
    internal GridTile? TileAt(Point point)
    {
        var (first, last) = JustifiedRows.InView(rows, point.Y, 0, 0);
        for (var r = first; r <= last; r++)
        {
            if (rows[r].Tiles.FirstOrDefault(tile => tile.Bounds.ContainsExclusive(point)) is { } tile)
            {
                return tile;
            }
        }

        return null;
    }

    /// <summary>
    /// The visible band of the grid, in its own coordinates: the scroller's viewport translated into the grid. Never the
    /// offset less the grid's top: the presenter places the grid at the negated offset, so that counts the scroll twice.
    /// </summary>
    private (double Top, double Height) View() =>
        viewport?.TranslatePoint(default, this) is { } top ? (top.Y, viewport.Bounds.Height) : (0, Bounds.Height);

    private static FormattedText Text(string text, Typeface face, double emSize, IBrush? brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, emSize, brush);
}
