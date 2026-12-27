using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Why a capture-card selection intent did not land its item, kept so queued keys never silently act on a prior selection
/// (G8, G16, G35); <paramref name="Named"/> when a notice already names what stopped it, so those keys name nothing more.
/// </summary>
internal sealed record FailedSelectionIntent(long Token, long Input, string ItemName, string Reason, bool FailedRead, bool Named = false);

/// <summary>Live handle for an in-flight capture-card body click resolving its item on All (G1, G5, G16).</summary>
internal sealed class ListingSelectionIntent
{
    private readonly Listing listing;
    internal long Token { get; }
    internal long Input { get; }
    internal long ItemId { get; }
    internal string ItemName { get; set; }
    internal StashStore Store { get; }
    internal int Replacements { get; }
    internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal FailedSelectionIntent? TerminalFailure { get; set; }

    internal ListingSelectionIntent(Listing listing, long token, long input, long itemId, string itemName, StashStore store, int replacements)
    {
        this.listing = listing;
        Token = token;
        Input = input;
        ItemId = itemId;
        ItemName = itemName;
        Store = store;
        Replacements = replacements;
    }

    internal bool IsCurrent => listing.IsSelectionIntentCurrent(this);

    internal void Complete() => listing.CompleteSelectionIntent(this);

    internal void Fail(string reason, bool failedRead, bool named = false) => listing.FailSelectionIntent(this, reason, failedRead, named);

    internal void Cancel() => listing.CancelSelectionIntent(this);

    internal void EnsureEnded() => listing.CancelSelectionIntent(this);
}

public sealed partial class Listing
{
    private ListingSelectionIntent? activeSelectionIntent;
    private FailedSelectionIntent? failedSelectionIntent;
    private long selectionIntentTokens;
    private long lastSelectionIntentInput;

    /// <summary>The input order of the currently pending capture-card body click, or 0 when none is pending (G12, G16).</summary>
    internal long ActiveSelectionIntentInput
    {
        get
        {
            lock (gate)
            {
                return activeSelectionIntent?.Input ?? 0;
            }
        }
    }

    internal ListingSelectionIntent? ActiveSelectionIntent
    {
        get
        {
            lock (gate)
            {
                return activeSelectionIntent;
            }
        }
    }

    /// <summary>The input order of the latest selection reset whose read actually applied to the displayed items (G5, G7).</summary>
    internal long LastAppliedSelectionReset { get; private set; }

    /// <summary>Whether a capture-card body click is currently resolving its item selection before queued keys may act (G1, G8, G16).</summary>
    internal bool SelectionIntentPending
    {
        get
        {
            lock (gate)
            {
                return activeSelectionIntent is not null;
            }
        }
    }

    private long FailedSelectionIntentToken
    {
        get
        {
            lock (gate)
            {
                return failedSelectionIntent?.Token ?? 0;
            }
        }
    }

    internal FailedSelectionIntent? CurrentFailedIntentRead
    {
        get
        {
            lock (gate)
            {
                return failedSelectionIntent is { FailedRead: true } failed ? failed : null;
            }
        }
    }

    private bool WasSupersededLocked(long clickInput, int? replacements) =>
        (replacements is { } expected && expected != Replacements)
        || store is null
        || LastPersonChange > clickInput
        || LastSelectionInput > clickInput
        || lastSelectionIntentInput > clickInput;

    internal bool WasSupersededSince(long clickInput, int? replacements = null)
    {
        lock (gate)
        {
            return WasSupersededLocked(clickInput, replacements);
        }
    }

    internal ListingSelectionIntent? BeginSelectionIntent(long itemId, string itemName, int? replacements = null, long? clickInput = null)
    {
        lock (gate)
        {
            if (clickInput is { } clickedAt
                && activeSelectionIntent is { } existing
                && existing.Input == clickedAt
                && existing.ItemId == itemId
                && existing.Replacements == Replacements
                && ReferenceEquals(existing.Store, store))
            {
                existing.ItemName = itemName;
                return existing;
            }

            if (clickInput is { } at ? WasSupersededLocked(at, replacements) : (replacements is { } expected && expected != Replacements))
            {
                return null;
            }

            if (store is not { } openStore)
            {
                return null;
            }

            CancelSelectionIntentLocked();
            ActedOn();
            var input = clickInput ?? NextInput();
            LastSelectionReset = Math.Max(LastSelectionReset, input);
            lastSelectionIntentInput = Math.Max(lastSelectionIntentInput, input);
            var intent = new ListingSelectionIntent(this, ++selectionIntentTokens, input, itemId, itemName, openStore, Replacements);
            activeSelectionIntent = intent;
            failedSelectionIntent = null;
            return intent;
        }
    }

    internal bool IsSelectionIntentCurrent(ListingSelectionIntent intent)
    {
        lock (gate)
        {
            return ReferenceEquals(activeSelectionIntent, intent)
                && ReferenceEquals(store, intent.Store)
                && Replacements == intent.Replacements;
        }
    }

    internal void CompleteSelectionIntent(ListingSelectionIntent intent)
    {
        lock (gate)
        {
            if (!ReferenceEquals(activeSelectionIntent, intent))
            {
                return;
            }

            activeSelectionIntent = null;
            failedSelectionIntent = null;
        }

        intent.Done.TrySetResult();
    }

    internal void FailSelectionIntent(ListingSelectionIntent intent, string reason, bool failedRead, bool named = false)
    {
        lock (gate)
        {
            if (!ReferenceEquals(activeSelectionIntent, intent))
            {
                return;
            }

            activeSelectionIntent = null;
            var failure = new FailedSelectionIntent(intent.Token, intent.Input, intent.ItemName, reason, failedRead, named);
            intent.TerminalFailure = failure;
            failedSelectionIntent = failure;
        }

        intent.Done.TrySetResult();
    }

    internal void CancelSelectionIntent(ListingSelectionIntent intent)
    {
        lock (gate)
        {
            if (!ReferenceEquals(activeSelectionIntent, intent))
            {
                return;
            }

            activeSelectionIntent = null;
        }

        intent.Done.TrySetResult();
    }

    internal void CancelSelectionIntentForClick(long? clickInput)
    {
        ListingSelectionIntent? matching;
        lock (gate)
        {
            if (clickInput is not { } at || activeSelectionIntent is not { } active || active.Input != at)
            {
                return;
            }

            matching = active;
            activeSelectionIntent = null;
        }

        matching.Done.TrySetResult();
    }

    internal void ReportFailure(Failure failure) => failed(failure);

    private void ClearFailedSelectionIntentLocked(long? supersededBy = null)
    {
        if (failedSelectionIntent is { } failedIntent && (supersededBy is null || supersededBy.Value > failedIntent.Input))
        {
            failedSelectionIntent = null;
        }
    }

    private void ClearFailedSelectionIntentForTokenLocked(long token)
    {
        if (token > 0 && failedSelectionIntent is { } failedIntent && failedIntent.Token == token)
        {
            failedSelectionIntent = null;
        }
    }

    private void CancelSelectionIntentLocked(long? supersededBy = null)
    {
        if (activeSelectionIntent is { } active && (supersededBy is null || supersededBy.Value > active.Input))
        {
            activeSelectionIntent = null;
            active.Done.TrySetResult();
        }

        ClearFailedSelectionIntentLocked(supersededBy);
    }

    /// <summary>
    /// Waits for pending tag choices, selection intents, and the latest load so keys act on the resulting selection (G5, G7, G16).
    /// </summary>
    public Task Settle() => (TagChoicePending || SelectionIntentPending) ? SettleAll() : SettleRead();

    private Task SettleReadAndTagChoices() => TagChoicePending ? SettleAfterTagChoices() : SettleRead();

    private async Task SettleAfterTagChoices()
    {
        do
        {
            await order.Tags.PendingChoice;
            await SettleRead();
        }
        while (!Settled || TagChoicePending);
    }

    private Task SettleRead()
    {
        lock (gate)
        {
            if (applied == started)
            {
                return Task.CompletedTask;
            }

            settling ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return settling.Task;
        }
    }

    /// <summary>Lets every <see cref="Settle"/> go once the latest load has been applied and shown.</summary>
    private void EndSettling()
    {
        TaskCompletionSource? waiting;
        lock (gate)
        {
            if (applied != started)
            {
                return;
            }

            (waiting, settling) = (settling, null);
        }

        waiting?.TrySetResult();
    }

    private Task SettleSelectionIntent()
    {
        lock (gate)
        {
            return activeSelectionIntent?.Done.Task ?? Task.CompletedTask;
        }
    }

    private async Task SettleAll()
    {
        do
        {
            await SettleReadAndTagChoices();
            await SettleSelectionIntent();
        }
        while (!Settled || TagChoicePending || SelectionIntentPending);
    }
}
