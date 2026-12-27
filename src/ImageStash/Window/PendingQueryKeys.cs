using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Keyboard movement and acts on its selection resolve in press order (G5, G7). A later accepted selection or
/// filter cancels unresolved input. Operations that have acquired their items start immediately and can finish
/// while the person moves on. Listing remains the owner of the displayed selection.
/// </summary>
public sealed class PendingQueryKeys(Listing listing, Func<(IReadOnlyList<GridRow> Rows, double ViewportHeight)> gridLayout,
    Editing editing, Func<Direction, long, bool, bool>? handleOutsideGrid = null, Func<bool>? fieldOwnsSelection = null,
    Func<bool>? importRunning = null)
{
    private readonly Queue<Pressed> pressed = new();
    private bool draining;
    private Task drained = Task.CompletedTask;
    private long lastSelectionKey;
    private (long Key, long BeforeInput) discardedSelection;

    internal Task PendingScopeChoice { get; private set; } = Task.CompletedTask;

    public Task Move(Direction direction, Action? revealUnmovedFocus = null, bool extendSelection = false) => Dispatch(input =>
    {
        if (handleOutsideGrid?.Invoke(direction, input, extendSelection) == true)
        {
            if (extendSelection)
            {
                DiscardDependents(input);
            }

            return;
        }

        var (rows, height) = gridLayout();
        var previous = listing.Focused;
        listing.MoveFocus(direction, rows, input, height, extendSelection);
        if (previous is not null && previous == listing.Focused)
        {
            revealUnmovedFocus?.Invoke();
        }
    }, direction is Direction.Up or Direction.Down or Direction.Left or Direction.Right ? WaitFor.ArrowLayout : WaitFor.Layout);

    internal async Task ChooseScope(Scope scope, Func<bool> browsing)
    {
        var reading = Task.CompletedTask;
        var decided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingScopeChoice = decided.Task;
        await Dispatch(input =>
        {
            if (browsing())
            {
                reading = listing.ChooseScope(scope, input);
            }
        }, WaitFor.ScopeChoice, decided);
        await reading;
    }

    /// <summary>
    /// Whether an overlay selection key must enter <see cref="PendingQueryKeys"/> while a capture-card body click is
    /// closing the preview to select its capture (G8, G16).
    /// </summary>
    internal static bool RoutesOverlayThroughQueue(KeyAction action, KeyPlace place, Listing listing) =>
        place is KeyPlace.Preview or KeyPlace.PreviewButton && listing.SelectionIntentPending
        && action is KeyAction.Handoff or KeyAction.Copy or KeyAction.Edit or KeyAction.Delete or KeyAction.ToggleFavorite or KeyAction.AddTags;

    /// <summary>
    /// Where a key pressed at <paramref name="place"/> goes: a click on a capture card leaves focus in the preview's name
    /// or tag field until its capture shows, and Enter and Del pressed meanwhile are for that capture, so they go as the
    /// preview's own, into the queue (G8, G16); every other press, and these with no card followed, stays the field's (G19).
    /// </summary>
    internal static KeyPlace PlaceWhileFollowing(Key key, KeyModifiers modifiers, KeyPlace place, Listing listing) =>
        place is KeyPlace.PreviewName or KeyPlace.PreviewTags
        && (key, modifiers) is (Key.Enter or Key.Delete, KeyModifiers.None)
        && listing.SelectionIntentPending
            ? KeyPlace.Preview : place;

    /// <summary>Starts the act with the selected and focused items before the next queued key can move either.</summary>
    internal async Task<Outcome> ActOnSelection(Func<KeySelection, Task<Outcome>> act, bool allowExplicitTile = false,
        Func<Outcome>? viewUnavailable = null, Func<FailedSelectionIntent, Outcome>? intentFailed = null)
    {
        var finished = Task.FromResult(Outcome.Done);
        await WithSelection(selection => finished = act(selection), allowExplicitTile,
            viewUnavailable is null ? null : () => finished = Task.FromResult(viewUnavailable()),
            intentFailed is null ? null : failed => finished = Task.FromResult(intentFailed(failed)));
        return await finished;
    }

    internal Task<Outcome> HandOverOnSelection(Handoff handoff, PasteTarget? target, Func<KeySelection, Task<Outcome>> act)
    {
        var handoffAct = target is null ? Handoff.Action : Handoff.HandOverAct;
        return ActOnSelection(act, allowExplicitTile: true,
            viewUnavailable: () => handoff.UnreadSelection(handoffAct),
            intentFailed: failed => handoff.UnreadSelection(handoffAct, failed.ItemName, failed.Reason));
    }

    internal Task<Outcome> CopyOnSelection(Handoff handoff, Func<KeySelection, Task<Outcome>> act) =>
        ActOnSelection(act, allowExplicitTile: true,
            viewUnavailable: () => handoff.UnreadSelection(Handoff.Action),
            intentFailed: failed => handoff.UnreadSelection(Handoff.Action, failed.ItemName, failed.Reason));

    internal Task<Outcome> DeleteOnSelection(Deletion deletion, Func<KeySelection, Task<Outcome>> delete) =>
        ActOnSelection(selection => DeleteWhileBrowsing(() => delete(selection)),
            viewUnavailable: () => deletion.UnreadSelection(),
            intentFailed: failed => deletion.UnreadSelection(failed.ItemName, failed.Reason));

    internal Task<Outcome> ToggleFavoriteOnSelection(Organising organising, Func<KeySelection, Task<Outcome>> toggle) =>
        ActOnSelection(toggle,
            viewUnavailable: () => organising.UnreadSelection(),
            intentFailed: failed => organising.UnreadSelection(failed.ItemName, failed.Reason));

    internal Task<Outcome> DeleteWhileBrowsing(Func<Task<Outcome>> delete) =>
        editing.TakesDeleteKey ? Task.FromResult(Outcome.Done) : delete();

    internal Task WithSelection(Action<KeySelection> apply, bool allowExplicitTile = false, Action? viewUnavailable = null,
        Action<FailedSelectionIntent>? intentFailed = null)
    {
        // A tile chosen during a scope load already has an identity, even if the arriving scope will omit it, unless a
        // later filter applies before dispatch. After a failed read, a fresh handoff can take the selection still on
        // screen unless a newer move needed the failed view, a capture-card read failed, or a queued filter subsequently
        // publishes (G5, G7, G8, G16).
        var fromFailedView = allowExplicitTile && listing.ShowsPriorViewAfterFailure && !listing.SelectionIntentPending
            && listing.CurrentFailedIntentRead is null && lastSelectionKey <= listing.LastSelectionReset;
        var fromPendingExplicit = !fromFailedView && listing.SelectionReadPending && !listing.SelectionIntentPending
            && listing.HasExplicitSelectionAfter(lastSelectionKey);
        (IReadOnlyList<StashItem> Items, StashItem? Focused)? chosen =
            fromFailedView || fromPendingExplicit ? ReadSelection() : null;
        long? explicitAt = fromPendingExplicit ? listing.LastSelectionInput
            : fromFailedView && listing.TagChoicePending ? Math.Max(listing.LastSelectionInput, listing.LastSelectionReset)
            : null;
        var waitFor = chosen is not null ? WaitFor.ShownSelection
            : allowExplicitTile ? WaitFor.ExplicitTileOrSelection : WaitFor.Selection;
        return Dispatch(input =>
        {
            var useChosen = chosen is not null && ShownSnapshotStillValid(fromFailedView, explicitAt);
            var selection = useChosen ? chosen!.Value : ReadSelection();
            apply(new KeySelection(selection.Items, selection.Focused, input));
        }, waitFor, viewUnavailable: viewUnavailable, intentFailed: intentFailed,
            allowExplicitTile: allowExplicitTile, explicitAt: explicitAt, fromFailedView: fromFailedView);
    }

    internal Task WithCurrentView(Action<long> act) => Dispatch(act, WaitFor.CurrentView);

    private (IReadOnlyList<StashItem> Items, StashItem? Focused) ReadSelection()
    {
        var items = listing.SelectedItems;
        return (items, items.FirstOrDefault(item => item.Id == listing.Focused));
    }

    /// <summary>An ordered command that has no item target, such as Escape or the notice's Undo.</summary>
    public void Then(Action act) => _ = Dispatch(_ => act(), WaitFor.EarlierKeys);

    // A new search can supersede a scope without cancelling a separate request to import or paste.
    internal void AfterScopeChoice(Action act) => _ = Dispatch(_ => act(), WaitFor.AfterScopeChoice);

    private Task Dispatch(Action<long> act, WaitFor waitFor, TaskCompletionSource? decided = null, Action? viewUnavailable = null,
        Action<FailedSelectionIntent>? intentFailed = null, bool allowExplicitTile = false, long? explicitAt = null, bool fromFailedView = false)
    {
        var input = listing.NextInput();
        if (waitFor is WaitFor.Layout or WaitFor.ArrowLayout or WaitFor.CurrentView or WaitFor.ScopeChoice)
        {
            lastSelectionKey = input;
        }

        var pendingIntent = NeedsSelection(waitFor) ? listing.ActiveSelectionIntent : null;
        // Snapshot an already-failed capture-card read on queued selection acts unless a newer selection key already
        // stands ahead of it, so a later summon clearing the failure cannot release this earlier press onto another item.
        var failedIntent = pendingIntent is null
            && waitFor is WaitFor.Selection or WaitFor.ExplicitTileOrSelection
            && listing.CurrentFailedIntentRead is { } currentFailed
            && lastSelectionKey <= currentFailed.Input
            ? currentFailed
            : null;
        var next = new Pressed(act, waitFor, input, lastSelectionKey, listing.Store, listing.Replacements, decided,
            viewUnavailable, intentFailed, allowExplicitTile, explicitAt, fromFailedView, pendingIntent, failedIntent);
        if (!draining && Ready(next))
        {
            Run(next);
            return Task.CompletedTask;
        }

        pressed.Enqueue(next);
        if (!draining)
        {
            drained = Drain();
        }

        return drained;
    }

    private async Task Drain()
    {
        draining = true;
        try
        {
            while (pressed.TryPeek(out var next))
            {
                while (Current(next) && !Ready(next))
                {
                    await listing.Settle();
                }

                pressed.Dequeue();
                Run(next);
            }
        }
        finally
        {
            draining = false;
        }
    }

    // At the front of the queue, a scope can replace a pending tag choice or capture-card intent and recover from a failed listing.
    private bool Ready(Pressed next)
    {
        if (next.WaitFor == WaitFor.ScopeChoice)
        {
            return true;
        }

        if (listing.TagChoicePending || listing.SelectionIntentPending)
        {
            return false;
        }

        if (next.WaitFor == WaitFor.ShownSelection)
        {
            return next.ExplicitAt is not { } at || at > listing.LastSelectionReset || !listing.SelectionReadPending;
        }

        return next.WaitFor switch
        {
            WaitFor.Layout => listing.Settled,
            // Use the displayed view during an import so the person can choose before the batch takes over.
            WaitFor.ArrowLayout => listing.Settled ||
                (importRunning?.Invoke() == true && listing.ShowsRequestedView && !listing.SelectionReadPending),
            // During a selection-preserving refresh, an act takes the selection the person can still see.
            WaitFor.CurrentView or WaitFor.Selection or WaitFor.ExplicitTileOrSelection => !listing.SelectionReadPending,
            _ => true,
        };
    }

    private bool Current(Pressed next) =>
        ReferenceEquals(next.Store, listing.Store) && next.Replacements == listing.Replacements &&
        (next.WaitFor == WaitFor.AfterScopeChoice ||
            next.Input >= listing.LastSelectionReset && next.Input >= listing.LastPersonChange && next.Input >= listing.LastSelectionInput);

    private void Run(Pressed next)
    {
        try
        {
            if (!Current(next) || SelectionBlocked(next))
            {
                return;
            }

            if (NeedsSelection(next.WaitFor) && FailedIntentFor(next) is { } failed)
            {
                if (failed.Named)
                {
                    return;
                }

                if (next.IntentFailed is not null)
                {
                    next.IntentFailed(failed);
                }
                else
                {
                    next.ViewUnavailable?.Invoke();
                }

                return;
            }

            if (HasSelectionFor(next))
            {
                next.Act(next.Input);
            }
            else if (listing.ShowsPriorViewAfterFailure)
            {
                next.ViewUnavailable?.Invoke();
            }
        }
        finally
        {
            next.Decided?.SetResult();
        }
    }

    private bool SelectionBlocked(Pressed next)
    {
        if (next.WaitFor is WaitFor.EarlierKeys or WaitFor.AfterScopeChoice)
        {
            return false;
        }

        if (next.SelectionKey == discardedSelection.Key && next.Input < discardedSelection.BeforeInput)
        {
            return true;
        }

        if (fieldOwnsSelection?.Invoke() != true)
        {
            return false;
        }

        if (next.Input == next.SelectionKey)
        {
            DiscardDependents(next.Input);
        }

        return true;
    }

    // Keys already waiting for a blocked selection change cannot use another item if Escape closes its overlay.
    private void DiscardDependents(long input) => discardedSelection = (input, listing.NextInput());

    private static bool NeedsSelection(WaitFor waitFor) =>
        waitFor is not (WaitFor.EarlierKeys or WaitFor.ScopeChoice or WaitFor.AfterScopeChoice);

    private bool ShownSnapshotStillValid(bool fromFailedView, long? explicitAt) =>
        (!fromFailedView || !listing.ShowsRequestedView)
        && (explicitAt is null || listing.LastAppliedSelectionReset < explicitAt.Value);

    private FailedSelectionIntent? SnapshotFailedIntent(Pressed next) =>
        next.FailedIntent is { } snapshot
        && listing.LastAppliedSelectionReset <= snapshot.Input
        && listing.LastPersonChange <= snapshot.Input
        && listing.LastSelectionInput <= snapshot.Input
            ? snapshot
            : null;

    private FailedSelectionIntent? FailedIntentFor(Pressed next) =>
        next.PendingIntent is not null
            ? next.PendingIntent.TerminalFailure
            : next.WaitFor is WaitFor.Selection or WaitFor.ExplicitTileOrSelection
                && (SnapshotFailedIntent(next) ?? listing.CurrentFailedIntentRead) is { } failedRead
                && !(next.AllowExplicitTile && listing.HasExplicitSelectionAfter(next.SelectionKey))
                ? failedRead
                : null;

    private bool HasSelectionFor(Pressed next) =>
        next.WaitFor is WaitFor.EarlierKeys or WaitFor.ScopeChoice or WaitFor.AfterScopeChoice
        || (next.WaitFor == WaitFor.ShownSelection && ShownSnapshotStillValid(next.FromFailedView, next.ExplicitAt))
        || listing.ShowsRequestedView
        || ((next.WaitFor == WaitFor.ExplicitTileOrSelection || (next.WaitFor == WaitFor.ShownSelection && next.AllowExplicitTile))
            && listing.HasExplicitSelectionAfter(next.SelectionKey));

    private sealed record Pressed(Action<long> Act, WaitFor WaitFor, long Input, long SelectionKey, StashStore? Store, int Replacements,
        TaskCompletionSource? Decided, Action? ViewUnavailable, Action<FailedSelectionIntent>? IntentFailed, bool AllowExplicitTile,
        long? ExplicitAt, bool FromFailedView, ListingSelectionIntent? PendingIntent, FailedSelectionIntent? FailedIntent);

    private enum WaitFor { EarlierKeys, ShownSelection, Selection, ExplicitTileOrSelection, CurrentView, Layout, ArrowLayout, ScopeChoice, AfterScopeChoice }
}

internal sealed record KeySelection(IReadOnlyList<StashItem> Items, StashItem? Focused, long Input);
