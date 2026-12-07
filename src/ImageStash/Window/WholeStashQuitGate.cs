namespace ImageStash.Window;

/// <summary>
/// Tracks one whole-stash transfer owner's quit cancellation and monotonic active-copying identity (G3, G8, G35):
/// once <see cref="CancelForQuit"/> runs, no new transfer may begin and any in-flight wait or store copy receives
/// cancellation; <see cref="ActiveId"/> is non-null only from the moment copying begins until the transfer ends.
/// </summary>
internal sealed class WholeStashQuitGate
{
    private readonly object gate = new();
    private CancellationTokenSource? activeCancel;
    private long nextId;
    private long? activeId;
    private bool quitting;

    public bool Quitting
    {
        get
        {
            lock (gate)
            {
                return quitting;
            }
        }
    }

    public long? ActiveId
    {
        get
        {
            lock (gate)
            {
                return activeId;
            }
        }
    }

    /// <summary>Starts a cancellation scope for one asked transfer; returns an already-cancelled token if quitting.</summary>
    public CancellationToken BeginRun()
    {
        lock (gate)
        {
            activeCancel?.Dispose();
            activeCancel = new CancellationTokenSource();
            if (quitting)
            {
                activeCancel.Cancel();
            }

            return activeCancel.Token;
        }
    }

    /// <summary>Marks that the current transfer has passed its wait and begun copying (G3, G8).</summary>
    public void MarkBegun()
    {
        lock (gate)
        {
            activeId = ++nextId;
        }
    }

    /// <summary>Ends the current transfer's copying identity and releases its cancellation scope.</summary>
    public void EndRun()
    {
        CancellationTokenSource? toDispose;
        lock (gate)
        {
            activeId = null;
            toDispose = activeCancel;
            activeCancel = null;
        }

        toDispose?.Dispose();
    }

    /// <summary>Closes admission permanently and cancels any in-flight transfer wait or store copy.</summary>
    public void CancelForQuit()
    {
        CancellationTokenSource? toCancel;
        lock (gate)
        {
            quitting = true;
            toCancel = activeCancel;
        }

        try
        {
            toCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // EndRun raced with CancelForQuit after the transfer had already completed.
        }
    }
}
