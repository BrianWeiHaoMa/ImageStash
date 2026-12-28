using ImageStash.Files;

namespace ImageStash.Store;

/// <summary>
/// The last step before an import's record (G26, G36, State: Import stash…), which is its asker's, not Store's: once only
/// the record is left to write, the import says so (<see cref="Reached"/>) and keeps the store's thread until it is
/// answered (<see cref="Answer"/>), so no change runs in between, while the reads queued meanwhile are answered (G1). Store
/// calls nothing of the asker's: the asker waits, does the step, and answers. A step that failed refuses the import, which
/// has changed nothing yet.
/// </summary>
public sealed class ImportLastStep
{
    // How long the reads are answered between two looks at the answer.
    private static readonly TimeSpan ReadsBetweenLooks = TimeSpan.FromMilliseconds(20);

    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Task<Outcome>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the import has only its record left to write; never, for an import that ends before that.</summary>
    public Task Reached => reached.Task;

    /// <summary>The step as it runs, given once <see cref="Reached"/> has completed; the import goes on, or is refused, by its outcome.</summary>
    public void Answer(Task<Outcome> step) => answer.SetResult(step);

    /// <summary>
    /// On the store's thread: the import's refusal of <paramref name="subject"/> for the step's own reason, or null once the
    /// record may be written. A quit ends the wait: the asker's thread may by then be waiting for this one to end (G3).
    /// </summary>
    internal Failure? Take(StoreContext store, string subject, CancellationToken cancel)
    {
        reached.SetResult();
        var step = answer.Task.Unwrap();
        while (!step.IsCompleted && !cancel.IsCancellationRequested)
        {
            store.Thread.WaitAnsweringReads(ReadsBetweenLooks);
        }

        var reason = cancel.IsCancellationRequested ? HeldFileRetry.CancelledReason : step.GetAwaiter().GetResult().Failure?.Reason;
        return reason is null ? null : Failure.Refusal(StashImport.Action, subject, reason);
    }
}
