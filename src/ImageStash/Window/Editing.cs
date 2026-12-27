using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>Where an edit was started, which its Save and its Cancel return to (G26).</summary>
public enum EditOrigin
{
    /// <summary><c>Ctrl+E</c> in the search box or the grid, or the item menu's Edit.</summary>
    Grid,

    /// <summary>The preview's Edit, its ⋯ Edit, or <c>Ctrl+E</c> in it.</summary>
    Preview,

    /// <summary>A capture notification's Edit or Trim.</summary>
    Notification,
}

/// <summary>Where the window shows the item once an edit has closed: the grid or the preview on it; no item once it has left the stash.</summary>
public sealed record EditReturn(EditOrigin Origin, StashItem? Item);

/// <summary>
/// Editing in the window (G20, G26, G35, G16; Composition: Window calls Editor, and owns the selection, the notices and
/// every clipboard write): the one path that opens the editor, for <c>Ctrl+E</c>, the item menu's Edit and the
/// preview's, on one item, and a capture notification's Edit or Trim on its own item, and the menus' Revert to original
/// and Save as new item on an edited item. It reads
/// what Edit opens on and opens the session (an item no longer in the stash, a list the store cannot read, or an
/// original held or unreadable is refused by name, and nothing opens), remembers where Edit was started and selects the
/// item alone; one edit at a time (Approach), so opening another first leaves the open one as Cancel would. Save renders,
/// commits and publishes before the edit closes and the window returns where Edit was started, the listing read again;
/// a refused Save is named with the edit kept open; a failure after the commit is named with the edit closed on the
/// item as committed (G35, R9). After a published Save the clipboard's copy of the item is replaced when nothing has
/// changed it since, and never after a failure after the commit (G26, State: A live failure). Save as new item goes on
/// with the new item, a preview beneath moving to it (G26); from a menu it saves the item's layers as the store records
/// them as a new item and opens the editor on that. Revert to original from a menu acts at once, with a notice whose
/// Undo saves the removed layers again (G26). Cancel,
/// the back arrow, Esc with nothing selected and Discard changes leave the item as it was and, when the edit differs
/// from the layers its finished picture was rendered from, put up a notice whose Undo opens the discarded edit again
/// (G20). The item leaving the stash, read again by its identity whenever the
/// listing changes, ends the edit without a notice (G16). Nothing here touches a file: the save is the session's.
/// </summary>
public sealed class Editing
{
    public const string Action = "Edit";

    public const string RevertAction = "Revert to original";

    public const string UndoRevertAction = "Undo Revert to original";

    /// <summary>Why a Revert's Undo is refused once the item's original is another picture than the one its layers were made over (G21, G27).</summary>
    public const string OriginalReplacedSinceRevert = "its original has been replaced since it was reverted";

    public const string SaveAsNewItemAction = "Save as new item";

    /// <summary>The editor's Save, as an act for the notices it raises (G16).</summary>
    public const string SaveAct = "Save";

    private const string NotInStash = "it is no longer in the stash";

    private readonly Listing listing;
    private readonly Notices notices;
    private readonly Handoff handoff;
    private readonly FinishedPictureRenderer renderer;
    private readonly ColorChoices colors;
    private readonly TimeSpan heldFileRetry;
    private int openings;
    private object? openingRequest;

    /// <summary>The item the latest open is reading, from its read of the item until its session opens or it ends; null otherwise.</summary>
    private long? openingOn;

    /// <summary>Items whose <see cref="OpenWhenReady"/> is waiting on <see cref="ChangesOf"/> before setting <see cref="openingOn"/>.</summary>
    private readonly List<long> waitingToOpen = [];
    private int reads;
    private readonly List<string> acting = [];

    /// <summary>A menu's Revert to original or its Undo while it runs, by its item's identity: Edit on that item opens once it has run (G20).</summary>
    private readonly List<(long Id, Task Done)> changing = [];

    /// <summary>When the latest menu change of each item began, counted by <see cref="changesBegun"/>: an open that read meanwhile opens again.</summary>
    private readonly Dictionary<long, int> lastBegun = [];
    private readonly TaskDrain drain = new();
    private int changesBegun;
    private string? busy;
    private (EditorSession Session, Task<Outcome> Task)? activeSave;
    private bool quitting;

    /// <param name="handoff">The window's one clipboard writer, which replaces its copy of a saved item (G26).</param>
    /// <param name="colors">The window's one set of recent colours, kept for the run (G21).</param>
    public Editing(Listing listing, Notices notices, Handoff handoff, FinishedPictureRenderer renderer, ColorChoices colors, TimeSpan heldFileRetry)
    {
        this.listing = listing;
        this.notices = notices;
        this.handoff = handoff;
        this.renderer = renderer;
        this.colors = colors;
        this.heldFileRetry = heldFileRetry;
        listing.Changed += () => _ = ReadAgain();
    }

    /// <summary>
    /// Raised when an edit opens, closes or goes on with a new item, when an open ends without one (refused, or overtaken
    /// by another), and when its busy state changes.
    /// </summary>
    public event Action? Changed;

    /// <summary>Raised once an edit has closed, with where the window shows its item now (G26).</summary>
    public event Action<EditReturn>? Returned;

    /// <summary>Raised when Save as new item goes on with the new item, which a preview beneath then shows (G26).</summary>
    public event Action<StashItem>? Continued;

    /// <summary>Raised when an edit's Save of its item has committed, whether or not it changed the item (G27).</summary>
    public event Action<StashItem>? ItemSaved;

    /// <summary>The open edit, or null.</summary>
    public EditorSession? Session { get; private set; }

    public bool IsOpen => Session is not null;

    /// <summary>Stops accepting new edits or changes to an open edit while ImageStash is shutting down (G3, G20).</summary>
    internal void StopAcceptingForQuit()
    {
        quitting = true;
        Session?.StopAcceptingForQuit();
    }

    // A superseded read can finish after Cancel returns the current edit's keys to the grid.
    internal bool TakesDeleteKey => IsOpen || openingOn is not null || openingRequest is not null;

    /// <summary>
    /// Whether the item of <paramref name="id"/> has an edit open, or one still opening, reading what it opens on: Store
    /// cannot see that read, so a change that replaces the item's original waits for both (G20).
    /// </summary>
    public bool Occupies(long id) => Session?.Item.Id == id || openingOn == id || waitingToOpen.Contains(id);

    /// <summary>
    /// An edit is open, or still opening, reading what it opens on, or a menu's Revert to original, its Undo or Save as
    /// new item runs: a Move waits for each, since the store it would go on with is going (State: Move, G20).
    /// </summary>
    public bool InProgress => Session is not null || openingOn is not null || Busy is not null;

    /// <summary>Where the open edit was started.</summary>
    public EditOrigin Origin { get; private set; }

    /// <summary>
    /// The running Save's busy state in words naming the item, else a menu's Revert to original, its Undo or Save as new
    /// item while one runs, or null while none runs (G35).
    /// </summary>
    public string? Busy => Session?.Busy ?? (acting.Count > 0 ? string.Join(" · ", acting) : null);

    /// <summary>
    /// Opens the editor on <paramref name="item"/>, started from <paramref name="from"/>, on the list the picture on disk
    /// was rendered from or on <paramref name="startOn"/> (the discarded edit a Cancel notice's Undo brings back); the edit
    /// open on another item is first left as Cancel would leave it. Answers the refusal, named, or done.
    /// </summary>
    public async Task<Outcome> Open(StashItem item, EditOrigin from, LayerList? startOn = null)
    {
        using var acting = UserAct.Begin(Action);
        return Named(await Opening(item, from, startOn));
    }

    /// <summary>
    /// A capture notification's Edit or Trim (G16, G20): the editor on the card's own item, whatever the grid selects,
    /// with the Trim tool selected for Trim where the item lists it (a still, a one-image recording among them, opens on
    /// Text); beneath it All, where every item is listed, so the window a notification opened is left with the item
    /// selected (G26). An item gone from the stash meanwhile is refused by name, and nothing opens (G35).
    /// </summary>
    public async Task<Outcome> OpenFromNotification(CaptureEdit asked)
    {
        using var acting = UserAct.Begin(Action);
        if (asked.Replacements is { } issued && listing.Replacements != issued)
        {
            return Outcome.Done;
        }

        var replacements = asked.Replacements ?? listing.Replacements;
        if (listing.WholeStashActAsked is null && listing.Store is { } store && (Session is null || Session.Item.Id != asked.Item.Id))
        {
            var exists = await store.Item(asked.Item.Id);
            if (listing.Replacements != replacements || !ReferenceEquals(listing.Store, store))
            {
                return Outcome.Done;
            }

            if (exists is { Succeeded: true, Value: null })
            {
                return Named(Failure.Refusal(Action, Name(asked.Item), "it is no longer in the stash"));
            }
        }

        var outcome = Named(await Opening(asked.Item, EditOrigin.Notification, startOn: null, trim: asked.Trim));
        if (outcome.Succeeded && listing.Replacements == replacements && Session is { Busy: null } current && current.Item.Id == asked.Item.Id)
        {
            await listing.ShowNewItems([asked.Item.Id], byPerson: true);
        }

        return outcome;
    }

    /// <summary>
    /// What <see cref="Open"/> does, answering a refusal unnamed: the Cancel notice's Undo has the notices name it. A new
    /// edit, unlike that Undo (<paramref name="startOn"/>) or the edit Save as new item goes on to
    /// (<paramref name="begins"/> false), is refused while a Move, an export or an import is asked (State: Move, G36).
    /// </summary>
    private async Task<Outcome> Opening(StashItem item, EditOrigin from, LayerList? startOn, bool trim = false, bool begins = true, byte[]? discardedFromOriginalSha256 = null)
    {
        if (quitting || listing.Quitting)
        {
            return Failure.Refusal(Action, Name(item), QuitGuard.QuittingReason);
        }

        if (begins && startOn is null && listing.WholeStashActAsked is { } asked && !Occupies(item.Id))
        {
            return Failure.Refusal(Action, Name(item), asked);
        }

        return await StartOpening(() => OpenWhenReady(item, from, startOn, trim, discardedFromOriginalSha256));
    }

    // Preview Edit can still be waiting for a field's commit before it has the item to open.
    internal async Task<Outcome> StartOpening(Func<Task<Outcome>> open)
    {
        var request = new object();
        openingRequest = request;
        try
        {
            return await open();
        }
        finally
        {
            if (ReferenceEquals(openingRequest, request))
            {
                openingRequest = null;
            }
        }
    }

    private async Task<Outcome> OpenWhenReady(StashItem item, EditOrigin from, LayerList? startOn, bool trim, byte[]? discardedFromOriginalSha256)
    {
        // The store cannot see a menu's change or rename while it runs, so Edit waits for it here while still
        // occupying item.Id so a waiting preview step or adoption sees the open in flight (G19, G20).
        var replacements = listing.Replacements;
        waitingToOpen.Add(item.Id);
        try
        {
            await ChangesOf(item.Id);
            if (replacements != listing.Replacements)
            {
                return Failure.Refusal(Action, Name(item), Listing.ReplacedSinceReason);
            }

            if (Session is { } open)
            {
                if (open.Item.Id == item.Id && startOn is null)
                {
                    // Already open on it: the edit stays as it is, on Trim when Trim asks for it.
                    SelectTrim(open, trim);
                    Changed?.Invoke();
                    return Outcome.Done;
                }

                if (!Cancel())
                {
                    return Failure.Refusal(Action, Name(item), $"“{Name(open.Item)}” is still being saved");
                }
            }

            if (listing.Store is not { } store)
            {
                return Failure.Refusal(Action, Name(item), listing.NotOpenReason!);
            }

            var opening = ++openings;
            openingOn = item.Id;
            waitingToOpen.Remove(item.Id);
            try
            {
                return await OpenSession(store, item, from, startOn, trim, opening, discardedFromOriginalSha256);
            }
            finally
            {
                if (opening == openings)
                {
                    openingOn = null;
                }

                // An open that ended without an edit of its item frees that item for a change waiting on it.
                if (Session?.Item.Id != item.Id)
                {
                    Changed?.Invoke();
                }
            }
        }
        finally
        {
            if (waitingToOpen.Remove(item.Id) && !Occupies(item.Id))
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary><see cref="Opening"/>'s read and the session's opening, for the open numbered <paramref name="opening"/>.</summary>
    private async Task<Outcome> OpenSession(StashStore store, StashItem item, EditOrigin from, LayerList? startOn, bool trim, int opening, byte[]? discardedFromOriginalSha256)
    {
        var begun = changesBegun;
        var read = await Read(store, item, Action);
        if (opening != openings)
        {
            return Outcome.Done;
        }

        if (!read.Succeeded)
        {
            return read.Failure;
        }

        var edit = read.Value!;
        var layersToOpen = startOn is not null && discardedFromOriginalSha256 is { } fromSha && !fromSha.AsSpan().SequenceEqual(edit.OriginalSha256)
            ? LayerFit.ForOriginal(startOn, edit.OriginalFacts.Width, edit.OriginalFacts.Height, edit.OriginalFacts.Animated ? edit.OriginalFacts.FrameCount : 1)
            : startOn;
        var openGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drain.Track(openGate.Task);
        Outcome<EditorSession> opened;
        try
        {
            opened = await EditorSession.Open(store, edit, renderer, colors, heldFileRetry, layersToOpen);
            if (opening != openings || IsOpen || quitting || listing.Quitting)
            {
                // Another opening went ahead meanwhile, or ImageStash began shutting down.
                Retire(opened.Value);
                return Outcome.Done;
            }

            if (!opened.Succeeded)
            {
                return opened.Failure;
            }

            // A menu's change or rename of the item begun while this open read it: opened again once that change has run (G20).
            if (lastBegun.TryGetValue(item.Id, out var at) && at > begun)
            {
                Retire(opened.Value);
                await ChangesOf(item.Id);
                return opening == openings ? await OpenSession(store, item, from, startOn, trim, opening, discardedFromOriginalSha256) : Outcome.Done;
            }

            // Revalidate in the store after decoding on the pool: the item may have been removed or replaced while
            // MediaDecoder read an already-opened FileShare.Delete handle (G16, G20, G27).
            var current = await store.ForEdit(item.Id);
            if (opening != openings || IsOpen || quitting || listing.Quitting)
            {
                Retire(opened.Value);
                return Outcome.Done;
            }

            if (!current.Succeeded)
            {
                Retire(opened.Value);
                return current.Failure;
            }

            if (current.Value is not { } now)
            {
                Retire(opened.Value);
                return Outcome.Done;
            }

            if (lastBegun.TryGetValue(item.Id, out var atAfter) && atAfter > begun)
            {
                Retire(opened.Value);
                await ChangesOf(item.Id);
                return opening == openings ? await OpenSession(store, now.Item, from, startOn, trim, opening, discardedFromOriginalSha256) : Outcome.Done;
            }

            if (!now.OriginalSha256.AsSpan().SequenceEqual(edit.OriginalSha256))
            {
                Retire(opened.Value);
                return await OpenSession(store, now.Item, from, startOn, trim, opening, discardedFromOriginalSha256);
            }

            Session = opened.Value!;
            Origin = from;
            busy = null;
            // Before the editor first shows, so it opens on the tool asked for.
            SelectTrim(Session, trim);
            Session.Changed += OnSessionChanged;
            listing.FocusIfListed(edit.Item.Id);
            Changed?.Invoke();
            return Outcome.Done;
        }
        finally
        {
            openGate.TrySetResult();
        }
    }

    /// <summary>Opens the editor on the one resolved grid item, when the key had a single selection (G20).</summary>
    internal Task<Outcome> OpenOnSelection(IReadOnlyList<StashItem> items) =>
        items is [var one] ? Open(one, EditOrigin.Grid) : Task.FromResult(Outcome.Done);

    /// <summary>Save (G26): the edit closes once the store has published it, and the window returns where Edit was started.</summary>
    public Task<Outcome> Save() => Ending(asNewItem: false);

    /// <summary>Save as new item (G26): the edit goes on with the new item.</summary>
    public Task<Outcome> SaveAsNewItem() => Ending(asNewItem: true);

    /// <summary>
    /// Cancel (G20): the item left as it was, the window back where Edit was started, and, when the edit differed from
    /// the layers its item's finished picture was rendered from, a notice whose Undo opens the discarded edit again;
    /// false, changing nothing, while a Save runs. Every way of leaving as Cancel does comes here.
    /// </summary>
    public bool Cancel()
    {
        if (Session is not { } session)
        {
            return true;
        }

        if (session.Cancel() is not { } discarded)
        {
            return false;
        }

        // Taken once the session has closed its field and put back its drag, as it does on the way out.
        var differed = session.Differs;
        var (item, origin, originalSha256) = (session.Item, Origin, session.ShownOriginalSha256);
        Close(session);
        ReturnTo(origin, item);
        if (differed)
        {
            notices.Raise($"Discarded the edit of “{Name(item)}”.", "Undo", () => Opening(item, origin, discarded, discardedFromOriginalSha256: originalSha256));
        }

        return true;
    }

    /// <summary>
    /// Leaves the open edit of item <paramref name="id"/> as Cancel would, before a change replaces the original that edit
    /// shows (an Open with… adoption's Undo, G27, G20), and supersedes any in-flight open on it without raising a Discard
    /// notice; while its Save or Save as new item runs, waits until that has ended.
    /// </summary>
    public async Task LeaveEditOf(long id)
    {
        if (openingOn == id)
        {
            openings++;
            openingOn = null;
            Changed?.Invoke();
        }

        while (Session?.Item.Id == id && !Cancel())
        {
            if (activeSave is not { Session: var savingSession, Task: var running }
                || !ReferenceEquals(savingSession, Session)
                || running.IsCompleted)
            {
                return;
            }

            await running;
        }
    }

    /// <summary>
    /// Closes an idle open edit of <paramref name="id"/> without saving or raising a Discard notice, and supersedes any
    /// in-flight open of it, once the item has left the stash (G16).
    /// </summary>
    internal void CloseRemovedItem(long id)
    {
        if (openingOn == id)
        {
            openings++;
            openingOn = null;
            Changed?.Invoke();
        }

        if (Session is { IsOpen: true, Busy: null } session && session.Item.Id == id)
        {
            Close(session);
            Returned?.Invoke(new EditReturn(EditOrigin.Grid, null));
        }
    }

    /// <summary>Registers a same-item change (such as a rename) so Edit on <paramref name="id"/> opens once it has run (G20).</summary>
    internal IDisposable TrackItemChange(long id) => new TrackedChange(this, id, ChangeBegun(id));

    private Task<Outcome> Ending(bool asNewItem)
    {
        using var acting = UserAct.Begin(asNewItem ? SaveAsNewItemAction : SaveAct);
        if (Session is not { IsOpen: true } session)
        {
            return Task.FromResult(Outcome.Done);
        }

        if (quitting || listing.Quitting)
        {
            return Task.FromResult<Outcome>(Failure.Refusal(asNewItem ? SaveAsNewItemAction : SaveAct, Name(session.Item), QuitGuard.QuittingReason));
        }

        // Coalesce repeated clicks for the same session's in-flight save only; a prior edit's delayed clipboard refresh
        // never blocks a subsequent edit from saving immediately (G20, G26).
        if (activeSave is { Session: var savingSession, Task: var running }
            && ReferenceEquals(savingSession, session)
            && !running.IsCompleted)
        {
            return running;
        }

        var phaseADone = false;
        var task = Saved(session, asNewItem, () =>
        {
            phaseADone = true;
            ClearActiveSave(session);
        });
        if (!phaseADone && !task.IsCompleted && ReferenceEquals(Session, session))
        {
            activeSave = (session, task);
        }

        return task;
    }

    private void ClearActiveSave(EditorSession session)
    {
        if (activeSave is { Session: var savingSession } && ReferenceEquals(savingSession, session))
        {
            activeSave = null;
        }
    }

    private async Task<Outcome> Saved(EditorSession session, bool asNewItem, Action onSavePhaseFinished)
    {
        var origin = Origin;
        EditResult result;
        IDisposable? pendingRefresh = null;
        try
        {
            try
            {
                result = await session.Save(asNewItem, failure =>
                {
                    // A refusal can leave a fully placed copy or finish a pending change of the source.
                    notices.Raise(failure);
                    return listing.Refresh();
                });
            }
            finally
            {
                // Release per-session Save coalescing as soon as session.Save returns so a Save as new item session
                // that already retargeted to its new copy never swallows a follow-up Ctrl+S during listing refresh (G25, G26).
                onSavePhaseFinished();
            }

            // Reserve Handoff.WritingOrRefreshing BEFORE Close(session) drops Editing.InProgress so Move/Import never
            // enters in the gap between closing the editor and calling RefreshAfterSave (G26, G36).
            var willRefresh = result.Ending switch
            {
                EditEnding.Refused or EditEnding.Continued or EditEnding.Gone => result.PublishedSource is not null,
                _ => result.Failure is null || result.PublishedSource is not null,
            };
            if (willRefresh)
            {
                pendingRefresh = handoff.BeginPendingRefresh();
            }

            switch (result.Ending)
            {
                case EditEnding.Refused:
                    break;
                case EditEnding.Continued:
                    await listing.Refresh();
                    await listing.ShowNewItem(result.Item!.Id);
                    Continued?.Invoke(result.Item);
                    Changed?.Invoke();
                    break;
                case EditEnding.Gone:
                    Close(session);
                    await listing.Refresh();
                    Returned?.Invoke(new EditReturn(EditOrigin.Grid, null));
                    break;
                default:
                    // Saved, or failed after the commit: closed on the item as the store has it, listed on the picture on disk.
                    Close(session);
                    ItemSaved?.Invoke(result.Item!);
                    if (result.Failure is { } failure)
                    {
                        notices.Raise(failure);
                    }

                    await listing.Refresh();
                    ReturnTo(origin, result.Item!);
                    break;
            }

            switch (result.Ending)
            {
                case EditEnding.Refused:
                    if (result.PublishedSource is { } refusedSource)
                    {
                        await handoff.RefreshAfterSave(refusedSource);
                    }

                    return result.Failure!;
                case EditEnding.Continued:
                    if (result.PublishedSource is { } continuedSource)
                    {
                        await handoff.RefreshAfterSave(continuedSource);
                    }

                    return Outcome.Done;
                case EditEnding.Gone:
                    if (result.PublishedSource is { } goneSource)
                    {
                        await handoff.RefreshAfterSave(goneSource);
                    }

                    return Outcome.Done;
                default:
                    if (result.Failure is { } failed)
                    {
                        if (result.PublishedSource is { } failedSource)
                        {
                            await handoff.RefreshAfterSave(failedSource);
                        }

                        return failed;
                    }

                    await handoff.RefreshAfterSave(result.Item!);
                    return Outcome.Done;
            }
        }
        finally
        {
            pendingRefresh?.Dispose();
        }
    }

    /// <summary>
    /// Revert to original from a menu (G26): every layer of <paramref name="item"/> removed at once, nothing opened, then,
    /// once the store has published the change, a notice whose Undo saves the removed layers again, rendered, and the
    /// clipboard's copy of the item replaced (R9). The layers removed are those its picture on disk shows, so a Revert a
    /// live failure left waiting is run again, finishing it, and its Undo brings them back; when a change left waiting
    /// that it finished first made another file the original, the notice offers no Undo. A pre-publication failure is
    /// named with no Undo so the user can retry; a failure after the original replaces visibility names the failure while
    /// offering guarded Undo so the item's editable layer history is not lost (G26, G28, G35).
    /// </summary>
    public async Task<Outcome> RevertToOriginal(StashItem item)
    {
        using var acting = UserAct.Begin(RevertAction);
        if (listing.CannotStartReason is { } refused)
        {
            return Named(Failure.Refusal(RevertAction, Name(item), refused));
        }

        var store = listing.Store!;

        RevertedItem reverted;
        var words = Acting($"Reverting “{Name(item)}” to its original…");
        var change = ChangeBegun(item.Id);
        try
        {
            var outcome = await store.Revert(item);
            await listing.Refresh();
            if (!outcome.Succeeded)
            {
                if (outcome.Value is { Undoable: true } partialRevert)
                {
                    notices.Raise(
                        outcome.Failure.Sentence,
                        "Undo",
                        () => UndoRevert(partialRevert.Item, partialRevert.RemovedLayers, partialRevert.OriginalSha256, partialRevert.Item.RenderedRevision),
                        namesAProblem: true);
                    return outcome.Failure;
                }

                return Named(outcome.Failure);
            }

            reverted = outcome.Value!;
            if (!reverted.Changed)
            {
                return Outcome.Done;
            }
        }
        finally
        {
            Acted(words);
            ChangeEnded(item.Id, change);
        }

        var text = $"Reverted “{Name(reverted.Item)}” to its original.";
        if (reverted.Undoable)
        {
            notices.Raise(text, "Undo", () => UndoRevert(reverted.Item, reverted.RemovedLayers, reverted.OriginalSha256, reverted.Item.RenderedRevision));
        }
        else
        {
            notices.Raise(text);
        }

        await handoff.RefreshAfterSave(reverted.Item);
        return Outcome.Done;
    }

    /// <summary>
    /// Save as new item from a menu (G26): a second item of <paramref name="item"/> carrying the layers the store records
    /// its picture on disk was rendered from, rendered, with its tags, not favorite, named with a counter; then the editor
    /// opened on it, started from <paramref name="from"/>, a preview beneath moving to it. A refusal, or a failure once
    /// the new item is inserted, is named and nothing opens (G35).
    /// </summary>
    public async Task<Outcome> SaveAsNewItem(StashItem item, EditOrigin from)
    {
        using var acting = UserAct.Begin(SaveAsNewItemAction);
        if (listing.CannotStartReason is { } refused)
        {
            return Named(Failure.Refusal(SaveAsNewItemAction, Name(item), refused));
        }

        var store = listing.Store!;

        SaveAsNewItemResult made;
        var words = Acting($"Saving “{Name(item)}” as a new item…");
        try
        {
            var read = await Read(store, item, SaveAsNewItemAction);
            made = read.Succeeded
                ? await SavedEdit.SaveAsNewWithSource(store, read.Value!.Item, read.Value, read.Value.RenderedLayers, renderer, heldFileRetry)
                : new SaveAsNewItemResult(read.Failure, null);
            await listing.Refresh();
            if (made.Copy.Succeeded)
            {
                // Listed and selected before the edit opens on it, so a Cancel leaves the copy selected (G26); still
                // busy meanwhile, so a Move asked now waits for the edit (State: Move).
                await listing.ShowNewItem(made.Copy.Value!.Id);
            }
        }
        finally
        {
            Acted(words);
        }

        if (!made.Copy.Succeeded)
        {
            if (made.PublishedSource is { } publishedSource)
            {
                await handoff.RefreshAfterSave(publishedSource);
            }

            return Named(made.Copy.Failure);
        }

        // Begun before any Move was asked, so Opening starts immediately before any clipboard refresh wait (G26).
        var opened = Named(await Opening(made.Copy.Value!, from, startOn: null, begins: false));
        if (made.PublishedSource is { } refreshedSource)
        {
            await handoff.RefreshAfterSave(refreshedSource);
        }

        if (Session?.Item is { } continued && continued.Id == made.Copy.Value!.Id)
        {
            Continued?.Invoke(continued);
        }

        return opened;
    }

    /// <summary>
    /// The Revert notice's Undo: the removed layers saved over the item again through the one save routine, rendered from
    /// its original where it is now, then the clipboard's copy replaced (G26); an item no longer in the stash, or one whose
    /// original is no longer <paramref name="under"/>, the picture those layers were made over (an Open with… adoption
    /// since, G27), refused by name, which the notices name (G21, G35).
    /// </summary>
    private async Task<Outcome> UndoRevert(StashItem item, LayerList removed, byte[] under, long expectedRenderedRevision)
    {
        if (listing.Store is not { } store)
        {
            return Failure.Refusal(UndoRevertAction, Name(item), listing.NotOpenReason!);
        }

        Outcome<StashItem> saved;
        var words = Acting($"Bringing back the edit of “{Name(item)}”…");
        var change = ChangeBegun(item.Id);
        try
        {
            var read = await Read(store, item, UndoRevertAction);
            saved = !read.Succeeded ? read.Failure
                : !read.Value!.OriginalSha256.AsSpan().SequenceEqual(under) ? Failure.Refusal(UndoRevertAction, Name(item), OriginalReplacedSinceRevert)
                : await SavedEdit.Save(store, read.Value.Item, read.Value, removed, renderer, heldFileRetry, expectedRenderedRevision: expectedRenderedRevision);
            await listing.Refresh();
        }
        finally
        {
            Acted(words);
            ChangeEnded(item.Id, change);
        }

        if (!saved.Succeeded)
        {
            // When Undo fails transiently before committing (for example the old render is still held open), keep Undo
            // offered on the failure notice so the user does not permanently lose their editable layer history (G26).
            if (saved.Value is null && !saved.Failure.Refused && saved.Failure.Reason != ItemSave.ChangedWhileRendered)
            {
                notices.Raise(
                    saved.Failure.Sentence,
                    "Undo",
                    () => UndoRevert(item, removed, under, expectedRenderedRevision),
                    namesAProblem: true);
                return Outcome.Done;
            }

            return saved.Failure;
        }

        await handoff.RefreshAfterSave(saved.Value!);
        return Outcome.Done;
    }

    /// <summary>The window back where Edit was started, with the item selected if it is listed.</summary>
    private void ReturnTo(EditOrigin origin, StashItem item)
    {
        listing.FocusIfListed(item.Id);
        Returned?.Invoke(new EditReturn(origin, item));
    }

    /// <summary>
    /// The edit's item read again by its identity, as the listing changes: gone from the stash, it ends the edit without a
    /// notice (G16); one merely out of the scope or the query stays, and what an Edit of it opens on is read again, which
    /// leaving compares the edit with (G20). A Save running decides the edit's end itself.
    /// </summary>
    private async Task ReadAgain()
    {
        if (Session is not { IsOpen: true, Busy: null } session || listing.Store is not { } store)
        {
            return;
        }

        var read = ++reads;
        var itemId = session.Item.Id;
        var found = await store.Item(itemId);
        if (read != reads || !ReferenceEquals(Session, session) || !session.IsOpen || session.Busy is not null || session.Item.Id != itemId)
        {
            return;
        }

        if (found is { Succeeded: true, Value: null })
        {
            Close(session);
            Returned?.Invoke(new EditReturn(EditOrigin.Grid, null));
        }
        else if (found.Succeeded)
        {
            // A menu's change of the item while it is open (a Revert's Undo) moves the layers its picture was rendered from.
            await session.Reread();
        }
    }

    /// <summary>Trim's tool, where the session lists it (an animated item, G20); otherwise, or while a Save runs, the tool stays as it is.</summary>
    private static void SelectTrim(EditorSession session, bool trim)
    {
        if (trim && session.Busy is null && session.Tools.OfType<TrimTool>().FirstOrDefault() is { } trimTool)
        {
            session.Tool = trimTool;
        }
    }

    /// <summary>
    /// An import is replacing the stash (G36): supersedes any in-flight open, closes any active session, and awaits all
    /// active, retiring, and unpublished editor decoders and size estimates until every file handle is closed.
    /// </summary>
    public Task LetGo()
    {
        openings++;
        openingOn = null;
        if (Session is { } open)
        {
            Close(open);
        }

        return drain.Idle();
    }

    private void Close(EditorSession session)
    {
        session.Changed -= OnSessionChanged;
        Retire(session);
        if (ReferenceEquals(Session, session))
        {
            Session = null;
            busy = null;
            Changed?.Invoke();
        }
    }

    private void Retire(EditorSession? session)
    {
        if (session is null)
        {
            return;
        }

        session.Dispose();
        drain.Track(session.Idle());
    }

    /// <summary>The session's own changes reach the window only as its busy state.</summary>
    private void OnSessionChanged()
    {
        if (Session?.Busy != busy)
        {
            busy = Session?.Busy;
            Changed?.Invoke();
        }
    }

    private Outcome Named(Failure failure)
    {
        notices.Raise(failure);
        return failure;
    }

    private Outcome Named(Outcome outcome) => outcome.Succeeded ? outcome : Named(outcome.Failure);

    /// <summary>What Edit opens on <paramref name="item"/>, read again by its identity; one no longer in the stash refused by name for <paramref name="action"/>.</summary>
    private async Task<Outcome<ItemForEdit>> Read(StashStore store, StashItem item, string action)
    {
        var read = await store.ForEdit(item.Id);
        return !read.Succeeded ? read.Failure : read.Value is { } edit ? Outcome<ItemForEdit>.Of(edit) : Failure.Refusal(action, Name(item), NotInStash);
    }

    /// <summary>A menu's change begun, its busy state shown beside any other's (G35); the words, for <see cref="Acted"/>.</summary>
    private string Acting(string words)
    {
        acting.Add(words);
        Changed?.Invoke();
        return words;
    }

    private void Acted(string words)
    {
        acting.Remove(words);
        Changed?.Invoke();
    }

    /// <summary>A menu's change of the item of <paramref name="id"/> begun, which Edit on that item waits for; ended by <see cref="ChangeEnded"/>.</summary>
    private TaskCompletionSource ChangeBegun(long id)
    {
        var change = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        changing.Add((id, change.Task));
        lastBegun[id] = ++changesBegun;
        return change;
    }

    private void ChangeEnded(long id, TaskCompletionSource change)
    {
        changing.Remove((id, change.Task));
        change.SetResult();
    }

    /// <summary>Once every menu change of the item of <paramref name="id"/> running now has run.</summary>
    private async Task ChangesOf(long id)
    {
        while (changing.FirstOrDefault(change => change.Id == id).Done is { } running)
        {
            await running;
        }
    }

    private static string Name(StashItem item) => ItemQueries.Named(item.Name, item.FileName);

    private sealed class TrackedChange(Editing editing, long id, TaskCompletionSource change) : IDisposable
    {
        private bool ended;

        public void Dispose()
        {
            if (!ended)
            {
                ended = true;
                editing.ChangeEnded(id, change);
            }
        }
    }
}
