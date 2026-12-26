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

    /// <summary>Raised when a pending clipboard refresh starts or ends so whole-stash transfers wake without altering <see cref="Changed"/>.</summary>
    internal event Action? RefreshChanged;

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
        try
        {
            await oneWriteAtATime.WaitAsync();
            try
            {
                // Read inside the gate: a copy that ran before it may have put other items there since the Save was asked for.
                var written = clipboard.LastWritten;
                if ((saved is null ? written.Count == 0 : !written.Contains(saved.Id)) || listing.Store is not { } store || !clipboard.StillHolds())
                {
                    return Outcome.Done;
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
                // Only an item gone from the stash since is left out; one the store could not confirm (including a stopped
                // unlisted Open with… adoption or Undo whose recovery is still refused) stops the refresh, named, leaving
                // LastWritten untouched.
                if (confirmed.Items.FirstOrDefault(answer => !answer.Succeeded && answer.Failure.Reason != ItemFactChange.NotInStash) is { } unconfirmed)
                {
                    return clipboard.StillHolds() ? Named(unconfirmed.Failure!) : Outcome.Done;
                }

                var current = confirmed.Items.Where(answer => answer.Succeeded).Select(answer => answer.Value!).ToList();
                if (saved is null ? current.Count == 0 : current.All(item => item.Id != saved.Id))
                {
                    return Outcome.Done;
                }

                var content = await Content(current);
                if (!content.Succeeded)
                {
                    return clipboard.StillHolds() ? Named(content.Failure) : Outcome.Done;
                }

                var again = await clipboard.WriteAgain(saved?.Id ?? current[0].Id, content.Value!, heldClipboardRetry);
                return again.Succeeded ? Outcome.Done : Named(again.Failure with { Action = RefreshAction, Subject = Subject(current) });
            }
            finally
            {
                SetBusy(null);
                oneWriteAtATime.Release();
            }
        }
        finally
        {
            UntrackRefreshIds(trackedIds);
        }
    }

    private bool IsRefreshingItem(long id)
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
