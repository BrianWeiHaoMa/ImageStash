using ImageStash.Files;

namespace ImageStash.Store;

/// <summary>
/// The file steps of a change committed while the store is open that no window waits on (an Open with… adoption, which
/// a watcher asks for, and its Undo): one attempt per call on the store's thread, again while a file is held after the
/// held-file spacing, spent off that thread, for the store's held-file duration (G35), so the summon's listing runs
/// between the attempts (G1), while Edit's read and a handoff's confirmation of the item wait for the whole change
/// (<see cref="RunningAdoptions"/>). Until anything has committed since the change's commit, its steps are the row's
/// as committed (<see cref="StoreContext.Commits"/>); after, the row is read: a change another has finished meanwhile
/// is not run again, and one it recorded again is run as recorded now.
/// </summary>
internal static class LiveFileSteps
{
    /// <summary>
    /// Runs the change committed as <paramref name="asCommitted"/> with <paramref name="steps"/> once the store had made
    /// <paramref name="commits"/> commits: each attempt <paramref name="runSteps"/>, one try at the steps not done
    /// answering the refusal that stopped them, then <paramref name="complete"/>, the last transaction; steps the row
    /// holds are this change's while <paramref name="owns"/> says so. Then the item as the stash lists it, or as committed
    /// with the failure that stopped a step.
    /// </summary>
    public static async Task<Outcome<StashItem>> Run(
        StoreThread thread,
        StoreContext store,
        StashItem asCommitted,
        IReadOnlyList<PendingStep> steps,
        long commits,
        string action,
        Func<IReadOnlyList<PendingStep>, Failure?> runSteps,
        Func<IReadOnlyList<PendingStep>, Failure?> complete)
    {
        var subject = ItemQueries.Named(asCommitted.Name, asCommitted.FileName);
        var committedSteps = PendingStep.Encode(steps);
        var layerRevision = asCommitted.RenderedRevision;
        var attempted = await HeldFileRetry.RunSpaced(
            store.RetryDuration,
            () => thread.RunOrClosed(
                () => Attempt(store, asCommitted.Id, steps, committedSteps, layerRevision, commits, action, subject, runSteps, complete),
                () => new Attempted(Failure.Refusal(action, subject, StoreThread.ClosedReason), Held: false)),
            attempt => attempt.Held);
        if (attempted.Deleted)
        {
            return Outcome<StashItem>.Fail(attempted.Failure!);
        }

        return await thread.RunOrClosed(
            () => ItemQueries.AfterCommit(store, asCommitted, attempted.Failure, action),
            () => Outcome<StashItem>.FailAfterCommit(attempted.Failure ?? Failure.Refusal(action, subject, StoreThread.ClosedReason), asCommitted));
    }

    private static Attempted Attempt(
        StoreContext store,
        long id,
        IReadOnlyList<PendingStep> steps,
        string committedSteps,
        long layerRevision,
        long commits,
        string action,
        string subject,
        Func<IReadOnlyList<PendingStep>, Failure?> runSteps,
        Func<IReadOnlyList<PendingStep>, Failure?> complete)
    {
        if (store.Commits != commits)
        {
            var now = store.Read(action, () => store.Query(
                "SELECT deleted, pending_steps, layer_revision FROM items WHERE id = $id",
                r => (Deleted: r.GetBoolean(0), PendingSteps: r.IsDBNull(1) ? null : r.GetString(1), LayerRevision: r.GetInt64(2)),
                ("$id", id)));
            if (!now.Succeeded)
            {
                return new(now.Failure, Held: false);
            }

            if (now.Value!.Count == 0 || now.Value[0].Deleted)
            {
                return new(Failure.Refusal(action, subject, ItemFactChange.NotInStash), Held: false, Deleted: true);
            }

            var current = now.Value[0];
            // Completion is bound to the exact committed layer revision and step list: if another operation already
            // finished or superseded this revision, stop; if an edited adoption Undo re-rendered and re-recorded its
            // own steps at the same revision, continue with the updated Undo steps.
            if (current.LayerRevision != layerRevision || current.PendingSteps is null)
            {
                return new(null, Held: false);
            }

            if (current.PendingSteps != committedSteps)
            {
                var recorded = PendingStep.Decode(current.PendingSteps);
                if (!AdoptionSteps.IsUndo(steps) || !AdoptionSteps.IsUndo(recorded))
                {
                    return new(null, Held: false);
                }

                steps = recorded;
            }
        }

        if (runSteps(steps) is { } refused)
        {
            return new(refused, Held: refused.Reason == HeldFileRetry.HeldReason);
        }

        return new(complete(steps), Held: false);
    }

    /// <summary>What one attempt at the steps left: the failure that stopped it, if any, whether a file it needs is still held, and whether the row was deleted.</summary>
    private sealed record Attempted(Failure? Failure, bool Held, bool Deleted = false);
}
