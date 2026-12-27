using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Clipboard refresh after a published Save, Revert, Rename, or Move (G17, G26, G27, G35): resolves and confirms all
/// remembered <c>LastWritten</c> identities in one Store call after <c>RunningAdoptions</c> clears, recovering stopped
/// unlisted Open with… adoptions/Undos or failing named while preserving <c>LastWritten</c>, and omitting only items
/// genuinely deleted or missing from the stash.
/// </summary>
public sealed partial class Handoff
{
    private readonly object refreshTrackingGate = new();
    private readonly Dictionary<long, int> activeRefreshIds = [];
    private int pendingNewWrites;
    private int pendingRefreshes;
    private int clipboardMutations;

    /// <summary>Raised when a pending clipboard refresh starts or ends so whole-stash transfers wake without altering <see cref="Changed"/>.</summary>
    internal event Action? RefreshChanged;

    /// <summary>
    /// Raised after ImageStash writes, refreshes, clears, or forgets the clipboard so active capture cards can retire
    /// stale paste claims without reading clipboard data or polling (G16, G26, N9, R5). Passes an invalidated item id
    /// (or <see cref="long.MinValue"/> for all items) when a refresh failed while the old payload remained on screen.
    /// </summary>
    internal event Action<long?>? ClipboardClaimChanged;

    /// <summary>Whether ImageStash has performed a clipboard write, clear, refresh, or forget in this session.</summary>
    internal bool HasWrittenClipboard => Volatile.Read(ref clipboardMutations) > 0;

    /// <summary>Whether ImageStash's latest completed clipboard write still holds <paramref name="itemId"/> alone (G16, G26, N9, R5).</summary>
    internal bool HoldsCapture(long itemId) => clipboard.StillHolds(itemId);

    internal void NotifyClipboardClaimChanged(long? invalidatedItemId = null)
    {
        Interlocked.Increment(ref clipboardMutations);
        ClipboardClaimChanged?.Invoke(invalidatedItemId);
    }

    /// <summary>Whether any clipboard write or queued refresh is in flight, waited on by whole-stash transfers (G26, G36).</summary>
    internal bool WritingOrRefreshing => Busy is not null || Volatile.Read(ref pendingRefreshes) > 0;

    /// <summary>
    /// Reserves <see cref="WritingOrRefreshing"/> before an edit closes and awaits listing refresh, preventing Move or
    /// Import from starting in the gap before <see cref="RefreshAfterSave"/> enters (G26, G36).
    /// </summary>
    internal IDisposable BeginPendingRefresh() => TrackRefresh();

    private IDisposable TrackNewWrite()
    {
        Interlocked.Increment(ref pendingNewWrites);
        return new ClipboardOpLease(this, countsNewWrite: true, countsRefresh: false);
    }

    private IDisposable TrackRefresh(bool addsNewIdentities = false)
    {
        if (addsNewIdentities)
        {
            Interlocked.Increment(ref pendingNewWrites);
        }

        if (Interlocked.Increment(ref pendingRefreshes) == 1)
        {
            RefreshChanged?.Invoke();
        }

        return new ClipboardOpLease(this, countsNewWrite: addsNewIdentities, countsRefresh: true);
    }

    private sealed class ClipboardOpLease(Handoff owner, bool countsNewWrite, bool countsRefresh) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1)
            {
                return;
            }

            if (countsNewWrite)
            {
                Interlocked.Decrement(ref owner.pendingNewWrites);
            }

            if (countsRefresh && Interlocked.Decrement(ref owner.pendingRefreshes) == 0)
            {
                owner.RefreshChanged?.Invoke();
            }
        }
    }

    /// <summary>The refresh after a Save or a Rename of <paramref name="saved"/>, or after a Move when it is null: every item of the latest write.</summary>
    private async Task<Outcome> RefreshWritten(StashItem? saved)
    {
        // Fast path when no identity-adding write is in flight, no refresh covering saved.Id is in flight (which could
        // temporarily clear LastWritten between Forget and Remember on Windows), and saved.Id is not on the clipboard:
        // avoids blocking an unrelated edit's Save behind another item's delayed clipboard refresh (G26).
        if (saved is not null
            && Volatile.Read(ref pendingNewWrites) == 0
            && !IsRefreshingItem(saved.Id)
            && !clipboard.LastWritten.Contains(saved.Id))
        {
            return Outcome.Done;
        }

        using var refresh = TrackRefresh(addsNewIdentities: saved is null);
        List<long> trackedIds = saved is { } s ? [s.Id] : [];
        TrackRefreshIds(trackedIds);
        var notify = (ShouldNotify: false, InvalidatedItemId: (long?)null);
        try
        {
            var result = await RunRefreshLocked(saved, trackedIds);
            notify = (result.ShouldNotify, result.InvalidatedItemId);
            return result.Outcome;
        }
        finally
        {
            UntrackRefreshIds(trackedIds);
            if (notify.ShouldNotify)
            {
                NotifyClipboardClaimChanged(notify.InvalidatedItemId);
            }
        }
    }

    private async Task<(Outcome Outcome, bool ShouldNotify, long? InvalidatedItemId)> RunRefreshLocked(StashItem? saved, List<long> trackedIds)
    {
        long? invalidatedItemId = null;
        var shouldNotify = false;
        await oneWriteAtATime.WaitAsync();
        try
        {
            // Read inside the gate: a copy that ran before it may have put other items there since the Save was asked for.
            var written = clipboard.LastWritten;
            if ((saved is null ? written.Count == 0 : !written.Contains(saved.Id)) || listing.Store is not { } store)
            {
                return (Outcome.Done, shouldNotify, invalidatedItemId);
            }

            if (!clipboard.StillHolds())
            {
                shouldNotify = true;
                return (Outcome.Done, shouldNotify, invalidatedItemId);
            }

            // Track every item in the current clipboard write before WriteAgain runs, since WindowsClipboardAndDrops
            // clears remembered between Forget() and Remember() while publishing the refreshed content (G26).
            var extraIds = written.Distinct().Where(id => !trackedIds.Contains(id)).ToList();
            if (extraIds.Count > 0)
            {
                TrackRefreshIds(extraIds);
                trackedIds.AddRange(extraIds);
            }

            var subject = saved is null ? "the clipboard" : Subject([saved]);
            SetBusy(saved is null ? "Updating the clipboard…" : $"Updating {subject} on the clipboard…");
            var distinctIds = written.Distinct().ToList();
            // Single Store call after RunningAdoptions clears, holding NamesInHand across Content and WriteAgain.
            using var confirmed = await store.ConfirmByIds(distinctIds, RefreshAction, subject);
            if (confirmed.Items.FirstOrDefault(answer => !answer.Succeeded && answer.Failure.Reason != ItemFactChange.NotInStash) is { } unconfirmed)
            {
                shouldNotify = true;
                invalidatedItemId = saved?.Id ?? long.MinValue;
                return (clipboard.StillHolds() ? Named(unconfirmed.Failure!) : Outcome.Done, shouldNotify, invalidatedItemId);
            }

            var current = confirmed.Items.Where(answer => answer.Succeeded).Select(answer => answer.Value!).ToList();
            if (saved is null ? current.Count == 0 : current.All(item => item.Id != saved.Id))
            {
                shouldNotify = true;
                invalidatedItemId = saved?.Id ?? long.MinValue;
                return (Outcome.Done, shouldNotify, invalidatedItemId);
            }

            var content = await Content(current);
            if (!content.Succeeded)
            {
                shouldNotify = true;
                invalidatedItemId = saved?.Id ?? long.MinValue;
                return (clipboard.StillHolds() ? Named(content.Failure) : Outcome.Done, shouldNotify, invalidatedItemId);
            }

            var again = await clipboard.WriteAgain(saved?.Id ?? current[0].Id, content.Value!, heldClipboardRetry);
            shouldNotify = true;
            if (!again.Succeeded)
            {
                invalidatedItemId = saved?.Id ?? long.MinValue;
                return (Named(again.Failure with { Action = RefreshAction, Subject = Subject(current) }), shouldNotify, invalidatedItemId);
            }

            return (Outcome.Done, shouldNotify, invalidatedItemId);
        }
        finally
        {
            // Release the write gate before raising Busy=null so a throwing subscriber never strands later writes (G35).
            oneWriteAtATime.Release();
            SetBusy(null);
        }
    }

    internal bool IsRefreshingItem(long id)
    {
        lock (refreshTrackingGate)
        {
            return activeRefreshIds.TryGetValue(id, out var count) && count > 0;
        }
    }

    private void TrackRefreshIds(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        lock (refreshTrackingGate)
        {
            foreach (var id in ids)
            {
                activeRefreshIds[id] = activeRefreshIds.GetValueOrDefault(id) + 1;
            }
        }
    }

    private void UntrackRefreshIds(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        lock (refreshTrackingGate)
        {
            foreach (var id in ids)
            {
                if (activeRefreshIds.TryGetValue(id, out var count))
                {
                    if (count <= 1)
                    {
                        activeRefreshIds.Remove(id);
                    }
                    else
                    {
                        activeRefreshIds[id] = count - 1;
                    }
                }
            }
        }
    }
}
