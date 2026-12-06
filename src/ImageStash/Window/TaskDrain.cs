namespace ImageStash.Window;

/// <summary>
/// Tracks active and retiring background tasks (such as decoders closing file handles) so a withdrawal or shutdown can
/// await every one of them until all have finished, including tasks added while earlier ones are awaited (G36).
/// </summary>
internal sealed class TaskDrain
{
    private readonly object gate = new();
    private readonly HashSet<Task> active = [];

    /// <summary>Registers <paramref name="task"/> until it completes; an already-completed task is ignored.</summary>
    public void Track(Task task)
    {
        if (task.IsCompleted)
        {
            return;
        }

        lock (gate)
        {
            active.Add(task);
        }

        _ = task.ContinueWith(
            static (completed, state) =>
            {
                var drain = (TaskDrain)state!;
                lock (drain.gate)
                {
                    drain.active.Remove(completed);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Completes once every tracked task, and any task registered before those finish, has completed.</summary>
    public async Task Idle()
    {
        while (true)
        {
            Task[] snapshot;
            lock (gate)
            {
                if (active.Count == 0)
                {
                    return;
                }

                snapshot = [.. active];
            }

            try
            {
                await Task.WhenAll(snapshot);
            }
            catch
            {
                // Draining waits for completion so file handles close; callers handle task failures on their own paths.
            }
        }
    }
}
