using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ImageStash.Look;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// In-process horizontal drag-and-drop repositioning of live pinned tag chips within <see cref="ChipRow"/>'s pinned
/// section: starts once left-held movement reaches 4 DIPs when at least two live pinned chips are visible, captures
/// the pointer to the row so release commits the reorder without triggering a filter click or menu, clamps the active
/// chip inside the visible pinned bounds, and holds the dropped visual order until <see cref="Organising.MovePinnedTag"/>
/// settles.
/// </summary>
internal sealed class PinnedChipDrag
{
    internal const double Threshold = 4;

    private readonly ChipRow row;
    private readonly Listing listing;
    private readonly Organising organising;
    private readonly PinnedChipSection pinnedSection;
    private readonly double spacing;
    private readonly Action closePicker;
    private readonly Action<Button> endRing;

    private PendingPress? pending;
    private ActiveDrag? active;
    private List<(Button Chip, string Tag)>? heldOrder;
    private int holdToken;

    public PinnedChipDrag(
        ChipRow row,
        Listing listing,
        Organising organising,
        PinnedChipSection pinnedSection,
        double spacing,
        Action closePicker,
        Action<Button> endRing)
    {
        this.row = row;
        this.listing = listing;
        this.organising = organising;
        this.pinnedSection = pinnedSection;
        this.spacing = spacing;
        this.closePicker = closePicker;
        this.endRing = endRing;

        row.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        row.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        row.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        row.AddHandler(InputElement.PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Direct | RoutingStrategies.Bubble);
        row.DetachedFromVisualTree += (_, _) => Cancel();
        row.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && !row.IsVisible)
            {
                Cancel();
            }
        };
    }

    /// <summary>Whether a pinned chip drag is currently active (past the movement threshold).</summary>
    public bool IsDragging => active is not null;

    /// <summary>Cancels an active drag without committing; returns whether an active drag was cancelled.</summary>
    public bool CancelActive()
    {
        if (active is null)
        {
            return false;
        }

        Cancel();
        return true;
    }

    /// <summary>Cancels any active or pending drag when the dragged tag ceases to be live, pinned, or draggable.</summary>
    public void OnChipsChanged()
    {
        if (active is { } drag && (!CanDragChip(drag.Chip, drag.Tag) || !listing.IsPinned(drag.Tag) || CountLivePinned() < 2))
        {
            Cancel();
        }
        else if (pending is { } press && (!CanDragChip(press.Chip, press.Tag) || !listing.IsPinned(press.Tag) || CountLivePinned() < 2))
        {
            pending = null;
        }
    }

    /// <summary>Drops references to a pinned chip control that was removed from the row.</summary>
    public void OnChipRemoved(Button chip)
    {
        if (active?.Chip == chip)
        {
            Cancel();
        }

        if (pending?.Chip == chip)
        {
            pending = null;
        }

        if (heldOrder is not null && heldOrder.Any(entry => ReferenceEquals(entry.Chip, chip)))
        {
            heldOrder = null;
        }
    }

    /// <summary>
    /// Arranges the visible pinned chips during an active drag or while a dropped order is settling, leaving the
    /// divider, unpinned chips, and Every tag at their exact unmoved positions.
    /// </summary>
    public bool TryArrange(
        IReadOnlyList<(Button Chip, string Tag)> pinnedChips,
        Func<Control, bool> shown,
        Control currentChild,
        double finalHeight,
        ref double x,
        out int consumed)
    {
        consumed = 0;
        if ((active is null && heldOrder is null) || pinnedChips.Count == 0 || !ReferenceEquals(currentChild, pinnedChips[0].Chip))
        {
            return false;
        }

        var visible = new List<(Button Chip, string Tag)>();
        foreach (var entry in pinnedChips)
        {
            if (!shown(entry.Chip))
            {
                break;
            }

            visible.Add(entry);
        }

        if (active is { } drag)
        {
            var ordered = OrderedVisible(visible, drag.BaseOrder);
            if (ordered.Count < 2 || !ordered.Any(entry => ReferenceEquals(entry.Chip, drag.Chip))
                || ordered.Count(entry => entry.Chip.IsEnabled) < 2)
            {
                Cancel();
                return false;
            }

            var pinnedLeft = x;
            drag.PinnedLeft = pinnedLeft;
            var (clampedX, slot, others, pinnedRight) = LayoutDrag(ordered, drag, pinnedLeft);
            var pos = pinnedLeft;
            for (var j = 0; j < others.Count; j++)
            {
                if (j == slot)
                {
                    pos += drag.Chip.DesiredSize.Width + spacing;
                }

                var other = others[j].Chip;
                var oy = (finalHeight - other.DesiredSize.Height) / 2;
                other.Arrange(new Rect(pos, oy, other.DesiredSize.Width, other.DesiredSize.Height));
                other.IsHitTestVisible = true;
                pos += other.DesiredSize.Width + spacing;
            }

            var dy = (finalHeight - drag.Chip.DesiredSize.Height) / 2;
            drag.Chip.Arrange(new Rect(clampedX, dy, drag.Chip.DesiredSize.Width, drag.Chip.DesiredSize.Height));
            drag.Chip.IsHitTestVisible = true;
            x = pinnedRight + spacing;
            consumed = ordered.Count;
            return true;
        }

        if (heldOrder is { } held)
        {
            if (held.Count != visible.Count || !held.All(h => visible.Any(entry => ReferenceEquals(entry.Chip, h.Chip))))
            {
                heldOrder = null;
                return false;
            }

            foreach (var (chip, _) in held)
            {
                var cy = (finalHeight - chip.DesiredSize.Height) / 2;
                chip.Arrange(new Rect(x, cy, chip.DesiredSize.Width, chip.DesiredSize.Height));
                chip.IsHitTestVisible = true;
                x += chip.DesiredSize.Width + spacing;
            }

            consumed = visible.Count;
            return true;
        }

        return false;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed)
        {
            if (active is not null)
            {
                Cancel();
                e.Handled = true;
            }
            else
            {
                pending = null;
            }

            return;
        }

        if (active is not null)
        {
            Cancel();
        }

        if (FindPinnedChip(e.Source) is not { } hit || !CanDragChip(hit.Chip, hit.Tag) || CountVisibleLivePinned() < 2)
        {
            pending = null;
            return;
        }

        var x = PositionInRow(e).X;
        pending = new PendingPress(hit.Chip, hit.Tag, x, x - hit.Chip.Bounds.Left, e.Pointer);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (pending is null && active is null)
        {
            return;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed)
        {
            if (active is not null)
            {
                Cancel();
                e.Handled = true;
            }
            else
            {
                pending = null;
            }

            return;
        }

        var x = PositionInRow(e).X;
        if (active is { } drag)
        {
            if (!ReferenceEquals(e.Pointer, drag.Pointer))
            {
                return;
            }

            drag.CurrentX = x;
            row.InvalidateArrange();
            e.Handled = true;
            return;
        }

        if (pending is { } press && ReferenceEquals(e.Pointer, press.Pointer))
        {
            if (Math.Abs(x - press.StartX) < Threshold)
            {
                return;
            }

            var visible = OrderedVisible(VisiblePinned(), heldOrder);
            if (!CanDragChip(press.Chip, press.Tag)
                || !visible.Any(entry => ReferenceEquals(entry.Chip, press.Chip))
                || visible.Count(entry => entry.Chip.IsEnabled) < 2)
            {
                pending = null;
                return;
            }

            pending = null;
            heldOrder = null;
            holdToken++;
            closePicker();
            endRing(press.Chip);
            var borderBinding = press.Chip.Bind(Button.BorderBrushProperty, press.Chip.GetResourceObservable(LookKeys.AccentRing));
            press.Chip.ZIndex = 1;
            var initialPinnedLeft = visible.Min(entry => entry.Chip.Bounds.Left);
            active = new ActiveDrag(press.Chip, press.Tag, press.GrabOffset, x, initialPinnedLeft, press.Pointer, borderBinding, visible);
            press.Pointer.Capture(row);
            row.InvalidateArrange();
            e.Handled = true;
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (active is not { } drag)
        {
            pending = null;
            return;
        }

        if (!ReferenceEquals(e.Pointer, drag.Pointer))
        {
            return;
        }

        e.Handled = true;
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            Cancel();
            return;
        }

        drag.CurrentX = PositionInRow(e).X;
        var visible = OrderedVisible(VisiblePinned(), drag.BaseOrder);
        var dragIndex = visible.FindIndex(entry => ReferenceEquals(entry.Chip, drag.Chip));
        if (dragIndex < 0)
        {
            Cancel();
            return;
        }

        var (_, slot, others, _) = LayoutDrag(visible, drag, drag.PinnedLeft);
        if (!TryResolveNeighbor(others, slot, out var neighborTag, out var after))
        {
            Cancel();
            return;
        }

        EndActive(drag);
        if (slot == dragIndex || listing.Store is not { } issuer)
        {
            row.InvalidateArrange();
            return;
        }

        var dropped = new List<(Button Chip, string Tag)>(others);
        dropped.Insert(slot, (drag.Chip, drag.Tag));
        var token = ++holdToken;
        heldOrder = dropped;
        row.InvalidateArrange();
        var movedSpelling = listing.LiveTag(drag.Tag)?.Tag ?? drag.Tag;
        var neighborSpelling = listing.LiveTag(neighborTag)?.Tag ?? neighborTag;
        CommitDrop(issuer, movedSpelling, neighborSpelling, after, token);
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (active is { } drag && ReferenceEquals(e.Pointer, drag.Pointer))
        {
            Cancel();
        }
    }

    private async void CommitDrop(StashStore issuer, string tag, string neighborTag, bool after, int token)
    {
        try
        {
            await organising.MovePinnedTag(issuer, tag, neighborTag, after);
        }
        catch
        {
            // Organising returns outcomes for admitted failures; guard async void if the window is torn down mid-await.
        }
        finally
        {
            if (holdToken == token && heldOrder is not null)
            {
                heldOrder = null;
                row.InvalidateArrange();
            }
        }
    }

    private void Cancel()
    {
        pending = null;
        if (active is { } drag)
        {
            EndActive(drag);
            row.InvalidateArrange();
        }
    }

    private void EndActive(ActiveDrag drag)
    {
        active = null;
        drag.BorderBinding.Dispose();
        drag.Chip.ClearValue(Button.BorderBrushProperty);
        drag.Chip.ClearValue(Visual.ZIndexProperty);
        if (ReferenceEquals(drag.Pointer.Captured, row))
        {
            drag.Pointer.Capture(null);
        }
    }

    private (double ClampedX, int Slot, List<(Button Chip, string Tag)> Others, double PinnedRight) LayoutDrag(
        List<(Button Chip, string Tag)> visible, ActiveDrag drag, double pinnedLeft)
    {
        var totalWidth = visible.Sum(entry => entry.Chip.DesiredSize.Width) + spacing * Math.Max(0, visible.Count - 1);
        var pinnedRight = pinnedLeft + totalWidth;
        var draggedWidth = drag.Chip.DesiredSize.Width;
        var maxLeft = Math.Max(pinnedLeft, pinnedRight - draggedWidth);
        var clampedX = Math.Clamp(drag.CurrentX - drag.GrabOffset, pinnedLeft, maxLeft);

        var others = new List<(Button Chip, string Tag)>(visible.Count - 1);
        foreach (var entry in visible)
        {
            if (!ReferenceEquals(entry.Chip, drag.Chip))
            {
                others.Add(entry);
            }
        }

        var slot = 0;
        var cursor = pinnedLeft;
        foreach (var (other, _) in others)
        {
            if (clampedX > cursor + (other.DesiredSize.Width + spacing) / 2)
            {
                slot++;
                cursor += other.DesiredSize.Width + spacing;
            }
            else
            {
                break;
            }
        }

        return (clampedX, slot, others, pinnedRight);
    }

    private static bool TryResolveNeighbor(
        List<(Button Chip, string Tag)> others, int slot, out string neighborTag, out bool after)
    {
        if (slot >= 0 && slot < others.Count && others[slot].Chip.IsEnabled)
        {
            neighborTag = others[slot].Tag;
            after = false;
            return true;
        }

        if (slot > 0 && slot - 1 < others.Count && others[slot - 1].Chip.IsEnabled)
        {
            neighborTag = others[slot - 1].Tag;
            after = true;
            return true;
        }

        for (var i = Math.Max(0, slot + 1); i < others.Count; i++)
        {
            if (others[i].Chip.IsEnabled)
            {
                neighborTag = others[i].Tag;
                after = false;
                return true;
            }
        }

        for (var i = Math.Min(slot, others.Count) - 2; i >= 0; i--)
        {
            if (others[i].Chip.IsEnabled)
            {
                neighborTag = others[i].Tag;
                after = true;
                return true;
            }
        }

        neighborTag = "";
        after = false;
        return false;
    }

    private (Button Chip, string Tag)? FindPinnedChip(object? source)
    {
        if (source is not Visual visual)
        {
            return null;
        }

        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor is Button button)
            {
                foreach (var entry in pinnedSection.Chips)
                {
                    if (ReferenceEquals(entry.Chip, button))
                    {
                        return entry;
                    }
                }

                return null;
            }
        }

        return null;
    }

    private Point PositionInRow(PointerEventArgs e) =>
        e.GetPosition(row.IsAttachedToVisualTree() ? row : null);

    private bool CanDragChip(Button chip, string tag) =>
        chip.IsVisible
        && chip.IsHitTestVisible
        && chip.IsEnabled
        && chip.Content is not TagRenameBox
        && pinnedSection.Chips.Any(entry => ReferenceEquals(entry.Chip, chip) && StringComparer.OrdinalIgnoreCase.Equals(entry.Tag, tag));

    private static List<(Button Chip, string Tag)> OrderedVisible(
        List<(Button Chip, string Tag)> visible,
        IReadOnlyList<(Button Chip, string Tag)>? preferredOrder)
    {
        if (preferredOrder is null || preferredOrder.Count != visible.Count)
        {
            return visible;
        }

        var ordered = new List<(Button Chip, string Tag)>(visible.Count);
        foreach (var candidate in preferredOrder)
        {
            var match = visible.FindIndex(entry => ReferenceEquals(entry.Chip, candidate.Chip));
            if (match < 0)
            {
                return visible;
            }

            ordered.Add(visible[match]);
        }

        return ordered;
    }

    private List<(Button Chip, string Tag)> VisiblePinned() =>
        pinnedSection.Chips.Where(entry => entry.Chip.IsVisible && entry.Chip.IsHitTestVisible).ToList();

    private int CountVisibleLivePinned() =>
        pinnedSection.Chips.Count(entry => entry.Chip.IsVisible && entry.Chip.IsHitTestVisible && entry.Chip.IsEnabled);

    private int CountLivePinned() =>
        pinnedSection.Chips.Count(entry => entry.Chip.IsEnabled);

    private sealed record PendingPress(Button Chip, string Tag, double StartX, double GrabOffset, IPointer Pointer);

    private sealed class ActiveDrag(
        Button chip,
        string tag,
        double grabOffset,
        double currentX,
        double pinnedLeft,
        IPointer pointer,
        IDisposable borderBinding,
        IReadOnlyList<(Button Chip, string Tag)> baseOrder)
    {
        public Button Chip { get; } = chip;
        public string Tag { get; } = tag;
        public double GrabOffset { get; } = grabOffset;
        public double CurrentX { get; set; } = currentX;
        public double PinnedLeft { get; set; } = pinnedLeft;
        public IPointer Pointer { get; } = pointer;
        public IDisposable BorderBinding { get; } = borderBinding;
        public IReadOnlyList<(Button Chip, string Tag)> BaseOrder { get; } = baseOrder;
    }
}
