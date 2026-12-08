using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// A click on the preview's ‹ or › (G19): the arrows' step (<see cref="PreviewStepping"/>) for the pointer, after a name or
/// tag typed in a field is committed as Enter would commit it there. The buttons take no focus, so the click moves no
/// focus out of the field and commits nothing by itself; its act decides the next item from the grid's list as it is,
/// then commits the draft, waits for the store's answer, and moves to the item it decided, so a rename that takes the
/// item out of a search's results never changes which item comes next. A refused commit leaves the preview on its item,
/// the refusal named where the item it names still shows (G35). Clicks run in the order made, each from the item shown
/// when its turn comes; a move whose commit answers once the preview is closed or closing, an edit opens or opening on
/// its item, or the preview has moved to another item meanwhile, is dropped, the commit standing (G2, G20). Each button
/// is available exactly where its step shows an item (<see cref="Available"/>).
/// </summary>
public sealed class PreviewStepClicks
{
    private readonly PreviewStepping stepping;
    private readonly Func<StashItem?> shown;
    private readonly Func<bool> closing;
    private readonly Editing editing;
    private readonly Func<Task<Outcome>?>? pendingCommit;
    private readonly Func<long>? sessionEpoch;
    private readonly Func<(bool Showing, long HideEpoch)>? windowState;

    /// <summary>The latest click's turn, which the next click's waits for; carries its stamp so a fresh session/restore is never cancelled by an older invalidated queue.</summary>
    private Task<TurnOutcome> turn = Task.FromResult(new TurnOutcome(true, default));

    /// <summary>Whether no step commit/move turn is currently in flight.</summary>
    public bool Idle => turn.IsCompleted;

    /// <param name="shown">The item the preview shows, null while it is closed.</param>
    /// <param name="closing">Whether a close asked while a commit was in flight waits for its answer (Esc, Space, Back).</param>
    /// <param name="editing">The window's edit, which an edit opening over the preview drops a waiting move for.</param>
    /// <param name="pendingCommit">An already-submitted name or tag commit still in flight (e.g. from Enter), or null when none runs.</param>
    /// <param name="sessionEpoch">Independent preview open/close generation, unchanged across queue-driven step moves.</param>
    /// <param name="windowState">Whether the window is currently showing and its monotonic hide/minimise epoch.</param>
    public PreviewStepClicks(
        PreviewStepping stepping,
        Func<StashItem?> shown,
        Func<bool> closing,
        Editing editing,
        Func<Task<Outcome>?>? pendingCommit = null,
        Func<long>? sessionEpoch = null,
        Func<(bool Showing, long HideEpoch)>? windowState = null)
    {
        this.stepping = stepping;
        this.shown = shown;
        this.closing = closing;
        this.editing = editing;
        this.pendingCommit = pendingCommit;
        this.sessionEpoch = sessionEpoch;
        this.windowState = windowState;
    }

    /// <summary>Whether the button stepping <paramref name="way"/> does anything now: where the step's rule gives an item (G19, G7).</summary>
    public bool Available(StepWay way) => stepping.Next(way) is not null;

    /// <summary>
    /// A click on the button stepping <paramref name="way"/>, a PageUp/PageDown from inside a preview field, or an
    /// outside-field step key pressed while an earlier turn runs, after every earlier turn: awaits any in-flight commit and
    /// commits what the preview's name or tag field holds via <paramref name="commitDraft"/> until settled, then
    /// recomputes the neighbor on the settled list (falling back to the item's former index if it left the list) and
    /// moves once nothing has closed, hidden, covered, or independently reopened the preview meanwhile, returning focus
    /// to the field captured by <paramref name="activeField"/> via <paramref name="restoreField"/>.
    /// </summary>
    public Task Click(StepWay way, Func<Task<Outcome>?> commitDraft, Func<PreviewField>? activeField = null, Action<PreviewField>? restoreField = null)
    {
        var queued = !turn.IsCompleted;
        var stamp = CaptureStamp();
        turn = Run(turn, queued, stamp, way, commitDraft, activeField, restoreField);
        return turn;
    }

    private async Task<TurnOutcome> Run(
        Task<TurnOutcome> earlier,
        bool queued,
        TurnStamp stamp,
        StepWay way,
        Func<Task<Outcome>?> commitDraft,
        Func<PreviewField>? activeField,
        Action<PreviewField>? restoreField)
    {
        var previous = await earlier;
        if (!previous.Succeeded && queued && previous.Stamp == stamp)
        {
            // A step queued in the same preview/window epoch behind a refused commit or invalidation stops with it.
            return new(false, stamp);
        }

        if (!SameTurn(stamp) || shown() is not { } from || !Stays(from))
        {
            return new(false, stamp);
        }

        // Capture which field held focus before any commit ends or moves it.
        var field = activeField?.Invoke() ?? PreviewField.None;

        // Await any already-submitted commit (e.g. Enter) before checking the boundary, since it may reorder the item (G17, G19).
        while (pendingCommit?.Invoke() is { } inFlight)
        {
            var outcome = await inFlight;
            if (!outcome.Succeeded || !SameTurn(stamp) || shown()?.Id != from.Id || !Stays(from))
            {
                return new(false, stamp);
            }
        }

        // G19: at the list's first or last item, the step that way does nothing and leaves any unsubmitted draft untouched.
        if (stepping.Next(way) is null)
        {
            return new(true, stamp);
        }

        // Commit any dirty draft (and any follow-up commit) before deciding the post-commit neighbor (G17, G19).
        var committed = false;
        while (true)
        {
            var commit = pendingCommit?.Invoke() ?? commitDraft();
            if (commit is null)
            {
                break;
            }

            committed = true;
            var outcome = await commit;
            if (!outcome.Succeeded || !SameTurn(stamp) || shown()?.Id != from.Id || !Stays(from))
            {
                return new(false, stamp);
            }
        }

        if (stepping.Next(way) is { } next)
        {
            if (stepping.MoveTo(next) && field != PreviewField.None)
            {
                restoreField?.Invoke(field);
            }
        }
        else if (committed && field != PreviewField.None)
        {
            // A rename that moved the item onto the boundary closed the name box on commit: keep focus in that field (G19).
            restoreField?.Invoke(field);
        }

        return new(true, stamp);
    }

    private readonly record struct TurnStamp(long Session, long HideEpoch);
    private readonly record struct TurnOutcome(bool Succeeded, TurnStamp Stamp);

    private TurnStamp CaptureStamp() => new(
        sessionEpoch?.Invoke() ?? 0,
        windowState?.Invoke().HideEpoch ?? 0);

    private bool SameTurn(TurnStamp stamp)
    {
        if (windowState is not null)
        {
            var (showing, hideEpoch) = windowState();
            if (!showing || hideEpoch != stamp.HideEpoch)
            {
                return false;
            }
        }

        return (sessionEpoch?.Invoke() ?? 0) == stamp.Session;
    }

    /// <summary>Whether a move from <paramref name="from"/> may still be made: no close waits and no edit opens or is open over it.</summary>
    private bool Stays(StashItem from) => !closing() && !editing.IsOpen && !editing.Occupies(from.Id);
}
