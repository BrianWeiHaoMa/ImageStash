using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// What a movement key pressed on the grid does when a key ahead of it in <see cref="PendingQueryKeys"/> has opened an
/// overlay over the grid by its turn (G7, G19): over the preview an arrow, PageUp or PageDown steps it, before the keys
/// pressed after; Home, End and a range key do nothing there, since only the grid takes them.
/// </summary>
internal static class QueuedPreviewStep
{
    /// <param name="overlayOpen">Whether the preview, the editor or the "Tags of …" field covers the grid.</param>
    /// <param name="keysTaken">Whether an edit open or opening on the preview's item, a text field or an open tag list has the keys, so a step would take the preview from under it.</param>
    /// <param name="show">Has the open preview show the item stepped to, dated by the key's own input so the keys after it still act.</param>
    /// <returns>Whether the key is done with; otherwise it moves the grid's selection.</returns>
    public static bool Take(Direction direction, bool extendSelection, bool previewOpen, bool overlayOpen, Func<bool> keysTaken,
        PreviewStepping steps, Action<StashItem> show)
    {
        if (extendSelection || StashKeys.StepWayOf(direction) is not { } way)
        {
            return overlayOpen;
        }

        if (!previewOpen)
        {
            return overlayOpen && StashKeys.RequiresGridFocus(direction);
        }

        if (!keysTaken() && steps.Next(way) is { } item)
        {
            show(item);
        }

        return true;
    }
}
