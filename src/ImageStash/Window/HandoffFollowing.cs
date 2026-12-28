using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// What the clipboard holds after a file of ImageStash's latest write there is replaced, moved or removed (G26): the one
/// rule every such change asks, under the one-write-at-a-time gate. The write's items the stash still lists are written
/// again as a copy of them would be now, or the clipboard is emptied when none is left, only while nothing has changed it
/// since that write. The items are read in one Store call once <c>RunningAdoptions</c> clears, a stopped Open with…
/// adoption or its Undo recovered first; one the stash cannot answer for is a named failure that leaves the clipboard as
/// it is (G27, G35), and only an item deleted or gone is left out.
/// </summary>
public sealed partial class Handoff
{
    /// <summary>The subject of a change that names no item of its own.</summary>
    private const string AnyWrite = "the clipboard";

    /// <summary>
    /// After Store has removed the items <paramref name="removed"/> (G26): at the end of a Delete whose notice left
    /// without Undo (G18), or at an import's Undo (G12); never at the Delete itself, whose Undo brings back what the
    /// clipboard holds, nor for an item whose removal Store refused, which keeps its file names (State: A live failure). A
    /// clipboard holding none of them, or changed since, is left as it is. A failure is named here, as an act of its own so
    /// that a later Delete's notice does not take its place, and the removal stands (G35).
    /// </summary>
    public async Task<Outcome> RefreshAfterRemoval(IReadOnlyCollection<long> removed)
    {
        using var acting = UserAct.BeginNew(RefreshAction);
        return await Follow(new WrittenChange(removed.ToHashSet(), AnyWrite, Removed: true));
    }

    /// <summary>
    /// After an Open with… adoption of <paramref name="item"/>, or its Undo, has been published (G26, G27), one a live
    /// failure had stopped once it is finished; asking nothing while a step of it is still refused, as Store may have
    /// placed its file and yet not recorded it (State: A live failure). A failure is named here, as an act of its own so
    /// that a later adoption's notification does not take its place, and above the tray, since the person is in another
    /// program as a rule; the adoption or its Undo stands (G35).
    /// </summary>
    public async Task<Outcome> RefreshAfterAdoption(long item)
    {
        using var acting = UserAct.BeginNew(RefreshAction);
        return await Follow(new WrittenChange([item], AnyWrite, Adoption: true));
    }

    /// <summary>The refresh after a Save or a Rename of <paramref name="saved"/>, or after a Move when it is null: every item of the latest write.</summary>
    private Task<Outcome> RefreshWritten(StashItem? saved) =>
        Follow(saved is null ? new WrittenChange(null, AnyWrite) : new WrittenChange([saved.Id], Subject([saved])));

    private async Task<Outcome> Follow(WrittenChange change)
    {
        // Fast path when no identity-adding write is in flight, no refresh covering a changed item is in flight (which could
        // temporarily clear LastWritten between Forget and Remember on Windows), and none is on the clipboard:
        // avoids blocking an unrelated edit's Save behind another item's delayed clipboard refresh (G26).
        if (change.Items is { } changed
            && Volatile.Read(ref pendingNewWrites) == 0
            && !changed.Any(IsRefreshingItem)
            && !clipboard.LastWritten.Any(changed.Contains))
        {
            return Outcome.Done;
        }

        using var refresh = TrackRefresh(addsNewIdentities: change.Items is null);
        List<long> trackedIds = change.Items?.ToList() ?? [];
        TrackRefreshIds(trackedIds);
        var claims = Claims.Unchanged;
        try
        {
            (var outcome, claims) = await FollowLocked(change, trackedIds);
            return outcome;
        }
        finally
        {
            UntrackRefreshIds(trackedIds);
            if (claims.Changed)
            {
                NotifyClipboardClaimChanged(claims.Invalidated);
            }
        }
    }

    private async Task<(Outcome Outcome, Claims Claims)> FollowLocked(WrittenChange change, List<long> trackedIds)
    {
        await oneWriteAtATime.WaitAsync();
        try
        {
            // Read inside the gate: a copy that ran before it may have put other items there since the change was made.
            var written = clipboard.LastWritten.Distinct().ToList();
            var changed = change.Items is { } items ? written.Where(items.Contains).ToList() : written;
            if (changed.Count == 0 || listing.Store is not { } store)
            {
                return (Outcome.Done, Claims.Unchanged);
            }

            if (!clipboard.StillHolds())
            {
                return (Outcome.Done, Claims.Judged);
            }

            // Track every item in the current clipboard write before WriteAgain runs, since WindowsClipboardAndDrops
            // clears remembered between Forget() and Remember() while publishing the refreshed content (G26).
            var extraIds = written.Except(trackedIds).ToList();
            TrackRefreshIds(extraIds);
            trackedIds.AddRange(extraIds);

            SetBusy(change.Subject != AnyWrite ? $"Updating {change.Subject} on the clipboard…" : "Updating the clipboard…");
            // Single Store call after RunningAdoptions clears, holding NamesInHand across Content and WriteAgain.
            using var confirmed = await store.ConfirmByIds(written, RefreshAction, change.Subject);
            var stale = Claims.StaleOf(change.Items is null ? null : changed[0]);
            if (confirmed.Items.FirstOrDefault(answer => !answer.Succeeded && answer.Failure.Reason != ItemFactChange.NotInStash) is { } unconfirmed)
            {
                return (NamedWhileHeld(change, unconfirmed.Failure!), stale);
            }

            var current = confirmed.Items.Where(answer => answer.Succeeded).Select(answer => answer.Value!).ToList();
            if (change.Replaced && !current.Any(item => item.Id == changed[0]))
            {
                // The item was deleted since: while that Delete's Undo stands the clipboard keeps it, and its end asks again (G18).
                return (Outcome.Done, stale);
            }

            if (change.Adoption && current.Any(item => item.Id == changed[0] && item.StepsPendingWhenRead))
            {
                return (Outcome.Done, Claims.Unchanged);
            }

            if (current.Count == 0)
            {
                var emptied = Emptied(await clipboard.Empty(changed[0], heldClipboardRetry));
                return emptied.Succeeded ? (Outcome.Done, Claims.Judged) : (Named(change, emptied.Failure), stale);
            }

            var content = await Content(current);
            if (!content.Succeeded)
            {
                return (NamedWhileHeld(change, content.Failure), stale);
            }

            var again = await clipboard.WriteAgain(changed[0], content.Value!, heldClipboardRetry);
            return again.Succeeded
                ? (Outcome.Done, Claims.Judged)
                : (Named(change, again.Failure with { Action = RefreshAction, Subject = Subject(current) }), stale);
        }
        finally
        {
            // Release the write gate before raising Busy=null so a throwing subscriber never strands later writes (G35).
            oneWriteAtATime.Release();
            SetBusy(null);
        }
    }

    /// <summary>A failure to prepare the refresh, named only while the clipboard still holds the write it was for (G26, G35).</summary>
    private Outcome NamedWhileHeld(WrittenChange change, Failure failure) => clipboard.StillHolds() ? Named(change, failure) : Outcome.Done;

    private Outcome Named(WrittenChange change, Failure failure)
    {
        (change.Adoption ? notifications.Tray : notices).Raise(failure);
        return failure;
    }

    /// <summary>An emptying's outcome, a refusal named as the clipboard's own rather than the removal's (G16, G26, G35).</summary>
    private static Outcome Emptied(Outcome emptied) =>
        emptied.Succeeded ? Outcome.Done : emptied.Failure with { Action = EmptyAction, Subject = "" };

    /// <summary>
    /// What happened to files the clipboard may hold: the items whose files were replaced or, when
    /// <paramref name="Removed"/>, removed; every item's file moved when <paramref name="Items"/> is null.
    /// <paramref name="Adoption"/> says an Open with… adoption or its Undo replaced them. <paramref name="Subject"/> names
    /// it in the busy state and in a stash that cannot be read.
    /// </summary>
    private sealed record WrittenChange(HashSet<long>? Items, string Subject, bool Removed = false, bool Adoption = false)
    {
        public bool Replaced => Items is not null && !Removed;
    }

    /// <summary>
    /// What a refresh says to the capture cards that claim the clipboard (<see cref="ClipboardClaimChanged"/>): nothing;
    /// to judge their claim again; or that <paramref name="Invalidated"/>'s, or every one (<see cref="long.MinValue"/>), is stale.
    /// </summary>
    private readonly record struct Claims(bool Changed, long? Invalidated)
    {
        public static readonly Claims Unchanged = new(false, null);

        public static readonly Claims Judged = new(true, null);

        public static Claims StaleOf(long? item) => new(true, item ?? long.MinValue);
    }
}
