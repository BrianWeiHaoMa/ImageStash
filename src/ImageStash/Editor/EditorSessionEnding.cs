using ImageStash.Layers;
using ImageStash.Store;

namespace ImageStash.Editor;

/// <summary>
/// How a session ends (Composition: Editor; G20, G26, G35, R9): Save rendered, committed and published inside the busy
/// state before it answers; Save as new item going on with the new item; Cancel answering the discarded layers; each
/// ending answered to the caller and, when it ends the session, raised as <see cref="Ended"/>.
/// </summary>
public sealed partial class EditorSession
{
    /// <summary>Why a Save is refused once the item's original is no longer the picture the edit shows (G21, G35).</summary>
    public const string OriginalReplaced = "its original was replaced while it was open in the editor";

    /// <summary>
    /// Saves the live layers over the item (G26): rendered in its finished format, committed and published by Store before
    /// it answers, inside <see cref="Busy"/>. Saved, failed after the commit and gone end the session; refused leaves it
    /// open on its layers. A second call while one runs answers the running one.
    /// </summary>
    public Task<EditResult> Save() => Save(asNewItem: false);

    /// <summary>
    /// Makes a second item from a copy of the original with the live layers and the same tags (G26), and continues the
    /// session on it with undo and redo emptied; the item edited until now stays as it was. A refusal, or a failure after
    /// the new item's insert, leaves the session on the item it was on.
    /// </summary>
    public Task<EditResult> SaveAsNewItem() => Save(asNewItem: true);

    /// <summary>
    /// Leaves the item as it was and ends the session, answering the discarded layers for the notice's Undo (G20); null,
    /// ending nothing, while a Save runs.
    /// </summary>
    public LayerList? Cancel()
    {
        ThrowIfEnded();
        if (saving is { IsCompleted: false })
        {
            return null;
        }

        tool.Abandon();
        EndTyping();
        var discarded = Layers;
        Close();
        Ended?.Invoke(new EditResult(EditEnding.Cancelled, Item, null, discarded));
        return discarded;
    }

    /// <summary>Ends the session without an ending, as when its item leaves the stash; a Save already running still answers its caller.</summary>
    public void Dispose()
    {
        if (!closed)
        {
            Close();
        }
    }

    /// <summary>Completes once the session's player, timeline, size estimate, and any in-flight save have closed their file handles.</summary>
    internal Task Idle() => Task.WhenAll(estimate.Idle(), FramesIdle(), saving ?? Task.CompletedTask);

    /// <summary>Lets the window name a refusal and refresh the listing before the editor accepts input again.</summary>
    internal Task<EditResult> Save(bool asNewItem, Func<Failure, Task>? beforeRefusal = null)
    {
        ThrowIfEnded();
        if (saving is { IsCompleted: false } running)
        {
            return running;
        }

        if (quitting)
        {
            return Task.FromResult(new EditResult(
                EditEnding.Refused,
                null,
                Failure.Refusal(asNewItem ? ItemSaveAsNewItem.Action : ItemSave.Action, Subject, Files.HeldFileRetry.CancelledReason),
                null));
        }

        return saving = Saved(asNewItem, beforeRefusal);
    }

    private async Task<EditResult> Saved(bool asNewItem, Func<Failure, Task>? beforeRefusal)
    {
        tool.Abandon();
        // What is being typed is on screen, so it is what Save saves.
        EndTyping();
        var layers = Layers;
        SetBusy(asNewItem ? $"Saving “{Subject}” as a new item…" : $"Saving “{Subject}”…");
        EditResult result;
        var ending = false;
        // An estimate holding the gate stops at the frame it is on rather than finishing the clip first (G24, G26).
        estimate.Cancel();
        await gate.WaitAsync();
        try
        {
            // Read where the original is now: a refused Save may have finished an earlier pending one on the way, moving
            // it and putting that one's render where it was (State: Save), and the render must read the original.
            var read = await Reread();
            // Other bytes than the picture this edit shows and placed its layers over (an Open with… Undo that ran while
            // the edit was opening): refused, so nothing renders onto a picture the editor did not show (G21).
            var replaced = read.Value is { } now && !now.OriginalSha256.AsSpan().SequenceEqual(shownOriginal);
            result = !read.Succeeded ? new EditResult(EditEnding.Refused, null, read.Failure, null)
                : read.Value is not { } edit ? new EditResult(EditEnding.Gone, null, null, null)
                : replaced ? new EditResult(EditEnding.Refused, null, Failure.Refusal(asNewItem ? ItemSaveAsNewItem.Action : ItemSave.Action, Subject, OriginalReplaced), null)
                : asNewItem ? await Continued(await SavedEdit.SaveAsNewWithSource(store, edit.Item, edit, layers, renderer, heldFileRetry), edit.Item)
                : await Judged(await SavedEdit.Save(store, edit.Item, edit, layers, renderer, heldFileRetry), edit.Item);
            if (result.Ending == EditEnding.Refused)
            {
                await Reread();
                if (beforeRefusal is not null)
                {
                    await beforeRefusal(result.Failure!);
                }
            }

            // Closed before the gate opens, so no estimate starts for an edit that has ended.
            if (result.Ends && !closed)
            {
                Close();
                ending = true;
            }
        }
        finally
        {
            gate.Release();
        }

        SetBusy(null);
        if (ending)
        {
            Ended?.Invoke(result);
        }
        else if (!closed)
        {
            // The Save cancelled any estimate; a session going on states its layers' size again (G24).
            estimate.Ask(Layers);
        }

        return result;
    }

    private async Task<EditResult> Judged(Outcome<StashItem> saved, StashItem item) =>
        saved.Succeeded ? new EditResult(EditEnding.Saved, saved.Value, null, null)
        : saved.Value is { } committed ? new EditResult(EditEnding.FailedAfterCommit, committed, saved.Failure, null)
        : await Gone(item) ? new EditResult(EditEnding.Gone, null, null, null)
        : new EditResult(EditEnding.Refused, null, saved.Failure, null);

    private async Task<EditResult> Continued(SaveAsNewItemResult outcome, StashItem item)
    {
        var saved = outcome.Copy;
        var source = outcome.PublishedSource;
        if (!saved.Succeeded)
        {
            // A refused copy leaves the editor on the source, even when the copy's files have all landed.
            return saved.Value is null && await Gone(item)
                ? new EditResult(EditEnding.Gone, null, null, null) { PublishedSource = source }
                : new EditResult(EditEnding.Refused, null, saved.Failure, null) { PublishedSource = source };
        }

        var made = saved.Value!;
        var reread = await store.ForEdit(made.Id);
        if (reread.Value is not { } next)
        {
            // The new item is in the stash, but the session cannot go on with it.
            return new EditResult(EditEnding.FailedAfterCommit, made, reread.Failure ?? new Failure("Save as new item", ItemQueries.Named(made.Name, made.FileName), "it is no longer in the stash"), null) { PublishedSource = source };
        }

        lock (editGate)
        {
            retargetingEdit = true;
            editGeneration++;
        }

        var retargeted = await RetargetFrames(next);
        if (!retargeted.Succeeded)
        {
            return new EditResult(EditEnding.FailedAfterCommit, made, retargeted.Failure, null) { PublishedSource = source };
        }

        // G25: after Save, the layers are the only history, and the stacks never belonged to the new item.
        undo.Clear();
        redo.Clear();
        RaiseChanged();
        return new EditResult(EditEnding.Continued, next.Item, null, null) { PublishedSource = source };
    }

    private async Task<bool> Gone(StashItem item) => (await store.Item(item.Id)) is { Succeeded: true, Value: null };

    /// <summary>What Edit opens on the session's item now, kept as <see cref="Edit"/> while the stash lists it.</summary>
    internal async Task<Outcome<ItemForEdit?>> Reread()
    {
        long expectedId;
        long expectedGeneration;
        long sequence;
        lock (editGate)
        {
            expectedId = edit.Item.Id;
            expectedGeneration = editGeneration;
            sequence = ++rereadSequence;
        }

        var read = await store.ForEdit(expectedId);
        if (read.Value is { } fresh)
        {
            lock (editGate)
            {
                // Ignore stale reads from before Close, Save as new item, or a newer Reread of the same item (G20, G26).
                if (!closed && !retargetingEdit && editGeneration == expectedGeneration
                    && edit.Item.Id == expectedId && sequence > appliedRereadSequence)
                {
                    appliedRereadSequence = sequence;
                    edit = fresh;
                    timeline?.UpdatePath(fresh.OriginalPath);
                }
            }
        }

        return read;
    }

    private bool CommitRetargetedEdit(ItemForEdit next, Action? onCommitted = null)
    {
        lock (editGate)
        {
            if (closed)
            {
                return false;
            }

            edit = next;
            shownOriginal = next.OriginalSha256;
            retargetingEdit = false;
            editGeneration++;
            appliedRereadSequence = rereadSequence;
            onCommitted?.Invoke();
            return true;
        }
    }

    private bool TryCaptureEditTarget(int expectedTimelineGeneration, out long expectedGeneration, out string previousPath)
    {
        lock (editGate)
        {
            if (expectedTimelineGeneration != Volatile.Read(ref timelineGeneration) || closed || retargetingEdit)
            {
                expectedGeneration = 0;
                previousPath = "";
                return false;
            }

            expectedGeneration = editGeneration;
            previousPath = edit.OriginalPath;
            return true;
        }
    }

    private bool IsCurrentEditTarget(int expectedTimelineGeneration, long expectedEditGeneration)
    {
        lock (editGate)
        {
            return !closed
                && !retargetingEdit
                && editGeneration == expectedEditGeneration
                && expectedTimelineGeneration == Volatile.Read(ref timelineGeneration);
        }
    }

    private void SetBusy(string? busy)
    {
        Busy = busy;
        RaiseChanged();
    }


    private void Close()
    {
        lock (editGate)
        {
            closed = true;
            editGeneration++;
        }

        textField = null;
        estimate.Dispose();
        EndFrames();
        EndLeaving();
        undo.Clear();
        redo.Clear();
    }

    private void ThrowIfEnded()
    {
        if (closed)
        {
            throw new InvalidOperationException("The edit has ended.");
        }
    }
}

/// <summary>How a Save, a Save as new item or a Cancel came out (Composition: Editor).</summary>
public enum EditEnding
{
    /// <summary>Rendered, committed and published: the session has ended on the item as listed.</summary>
    Saved,

    /// <summary>Refused before the commit (E4, a held or unreadable original, a refused write, the store held): named, the session open on its layers.</summary>
    Refused,

    /// <summary>Committed, then a step refused: named, the session ended, the item as committed and listed on the picture on disk.</summary>
    FailedAfterCommit,

    /// <summary>The item is no longer in the stash: the session ended, nothing to name (G16).</summary>
    Gone,

    /// <summary>Left as it was: the session ended with the discarded layers for the notice's Undo (G20).</summary>
    Cancelled,

    /// <summary>Save as new item made the new item, and the session goes on with it (G26).</summary>
    Continued,
}

/// <summary>
/// An ending: the item it leaves (saved, as committed, the new one, or the cancelled one), the failure to name, and for
/// a Cancel the discarded layers.
/// </summary>
public sealed record EditResult(EditEnding Ending, StashItem? Item, Failure? Failure, LayerList? Discarded)
{
    /// <summary>Whether the session has ended with it.</summary>
    public bool Ends => Ending is EditEnding.Saved or EditEnding.FailedAfterCommit or EditEnding.Gone or EditEnding.Cancelled;

    /// <summary>The source item when Save as new item implicitly published a pending Save, Revert, or Rename on it (G17, G26).</summary>
    internal StashItem? PublishedSource { get; init; }
}
