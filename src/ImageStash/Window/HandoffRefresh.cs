namespace ImageStash.Window;

/// <summary>
/// What is in flight on the clipboard, for the refresh (<c>HandoffFollowing.cs</c>), the whole-stash transfers that wait
/// for it (G26, G36) and the capture cards' claims (G16): the writes and refreshes running, the items each refresh
/// covers, and the word that a claim may be stale.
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
