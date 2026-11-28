using ImageStash.Window;

namespace ImageStash.Tests.Support;

/// <summary>
/// The stash window's hides and drag-out over <see cref="ListedStash"/>, which can otherwise only summon: the flyout's
/// ordinary hide (focus lost, Esc, the open shortcut) and the pinned window's Close end as the window's one hide ends
/// (<c>WindowActivation</c>), the handoff told, which takes a use's pending clean start (G1), and the preview closed, as
/// it is unless its name or tag field holds text or an edit covers it, which these checks do not set up; the paste's
/// hide and a drag of tiles out of the window, over the checks' clipboard, hidden as
/// <see cref="ListedStash.PasteHidesFlyout"/> answers, through that same hide (G2).
/// </summary>
public static class FlyoutHides
{
    /// <summary>The flyout hides, as by a loss of focus or Esc, and the hide is over.</summary>
    public static Task HideFlyout(this ListedStash listed)
    {
        listed.PreviewOpen = false;
        return listed.Handoff.WindowHidden(flyout: true);
    }

    /// <summary>The pinned window's Close, which unpins and hides it (G2).</summary>
    public static Task ClosePinned(this ListedStash listed)
    {
        listed.PreviewOpen = false;
        return listed.Handoff.WindowHidden(flyout: false);
    }

    /// <summary>The paste's hide, and a landed drag-out's, as the window's: the flyout hidden through its one hide while <see cref="ListedStash.PasteHidesFlyout"/> says so.</summary>
    public static PasteHide FlyoutPasteHide(this ListedStash listed) => new(() =>
    {
        if (listed.PasteHidesFlyout)
        {
            _ = listed.HideFlyout();
        }

        return listed.PasteHidesFlyout;
    }, listed.Keys);

    /// <summary>The flyout's ordinary hide over the handoff alone.</summary>
    public static Task HideFlyout(this Handing handing) => handing.Handoff.WindowHidden(flyout: true);

    /// <summary>
    /// <paramref name="items"/> dragged out of the window, the drop ending as <see cref="RecordingClipboard.DragEnds"/>
    /// says: landed, not landed (cancelled, or taken by one of the window's own chips, which the window reports so), or
    /// failed. Answers whether the drag's hide hid the flyout, null when nothing asked it to.
    /// </summary>
    public static async Task<(Outcome Dragged, bool? Hid)> DragOut(this ListedStash listed, IReadOnlyList<ImageStash.Store.StashItem> items)
    {
        bool? hid = null;
        var flyout = listed.FlyoutPasteHide();
        var hide = flyout with { Hide = () => (hid = flyout.Hide()).Value };
        var dragged = await listed.Handoff.DragOut(items, paths => listed.Clipboard.StartDrag(null!, null!, paths), _ => { }, () => { }, hide);
        return (dragged, hid);
    }
}
