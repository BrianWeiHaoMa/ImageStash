using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// How a use leaves the flyout for its next summon (G1): the one home of "the next summon starts clean", the scope it
/// was left on with no search and its first item, if any, selected alone. A paste that hid the flyout starts clean once
/// its use is recorded; a use the flyout stayed up through (a copy, a paste kept up, a landed drag-out a hold kept up)
/// leaves that start pending for the flyout's next hide, which takes it only while the person has changed neither the
/// search, the scope nor the selection, nor opened the preview, since the use (<see cref="Listing.PersonsChanges"/>).
/// </summary>
public sealed partial class Handoff
{
    private readonly Lock cleanStartGate = new();

    /// <summary>The person's changes counted at the use whose clean start waits for the next hide, and the stash it was made in; null while none waits.</summary>
    private (int Changes, int Replacements)? cleanStartPending;

    /// <summary>
    /// The window's one hide has hidden it (<see cref="WindowActivation"/>): the first such hide after a use takes its
    /// pending clean start, applied when the window hid as a flyout and nothing the person did since stands in its way
    /// (G1). The pinned window's Close takes it without applying it, since that use was the pinned window's. A capture's
    /// hide, which the capture puts back (G3), is not called here.
    /// </summary>
    public Task WindowHidden(bool flyout)
    {
        (int Changes, int Replacements)? pending;
        lock (cleanStartGate)
        {
            (pending, cleanStartPending) = (cleanStartPending, null);
        }

        return flyout && pending is { } use && use.Changes == listing.PersonsChanges && use.Replacements == listing.Replacements
            ? StartClean()
            : Task.CompletedTask;
    }

    /// <summary>The window pinned or unpinned: a use made before belonged to the other state, so no hide starts the next summon clean for it (G1).</summary>
    public void WindowPinChanged()
    {
        lock (cleanStartGate)
        {
            cleanStartPending = null;
        }
    }

    /// <summary>A use the window stayed up through, as it completes: its clean start waits for the next hide, the person's changes counted from here (G1).</summary>
    private void CleanStartAtNextHide()
    {
        lock (cleanStartGate)
        {
            cleanStartPending = (listing.PersonsChanges, listing.Replacements);
        }
    }

    /// <summary>The next summon's clean start: the scope it was left on, no search, its first item selected alone (G1, G4); the window's own change, not the person's.</summary>
    private Task StartClean() => listing.ShowScope(listing.Scope, byPerson: false);

    /// <summary>
    /// A paste's or a landed drag-out's use, then its ending: when it left the flyout <paramref name="hidden"/> and nothing
    /// has shown the window since <paramref name="shownBefore"/>, the clean start at once, for the next summon; a window it
    /// left up waits for its next hide; a flyout the person summoned meanwhile is theirs as it is (G1). The hide itself
    /// took any clean start an earlier use left pending, so a paste whose write then failed still ends that use (G1, G10).
    /// </summary>
    private async Task Recorded(IReadOnlyList<StashItem> items, bool hidden, int shownBefore, PasteHide hide, StashStore store, int replacements)
    {
        if (!hidden && replacements == listing.Replacements && ReferenceEquals(listing.Store, store))
        {
            CleanStartAtNextHide();
        }

        await Record(items, store, replacements);
        if (hidden && hide.TimesShown() == shownBefore && replacements == listing.Replacements && ReferenceEquals(listing.Store, store))
        {
            await StartClean();
        }
    }
}
