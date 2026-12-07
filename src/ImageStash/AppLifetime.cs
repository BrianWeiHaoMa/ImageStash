using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash;

/// <summary>
/// Tracks open and in-flight <see cref="StashStore"/> instances, disposes <see cref="Window.OpenWith"/> watchers
/// before draining any store at shutdown, and disposes any store whose async open finishes after shutdown begins
/// without needing a live UI dispatcher (G27, G28, G35).
/// </summary>
internal sealed class StoreLifetime
{
    private readonly object gate = new();
    private readonly HashSet<StashStore> tracked = [];
    private IDisposable? beforeStoreDispose;
    private bool exiting;

    public void DisposeBeforeStore(IDisposable resource)
    {
        bool disposeNow;
        lock (gate)
        {
            disposeNow = exiting;
            if (!disposeNow)
            {
                beforeStoreDispose = resource;
            }
        }

        if (disposeNow)
        {
            resource.Dispose();
        }
    }

    public async Task<StoreOpening> Open(Func<Task<StoreOpening>> open)
    {
        lock (gate)
        {
            if (exiting)
            {
                return Closing();
            }
        }

        // Run open() off the caller's SynchronizationContext so inner awaits (e.g. StashStore.Open) never wait on a dead UI dispatcher.
        var opening = await Task.Run(open).ConfigureAwait(false);
        if (opening.Store is not { } opened)
        {
            return opening;
        }

        bool disposeNow;
        lock (gate)
        {
            disposeNow = exiting;
            if (!disposeNow)
            {
                tracked.Add(opened);
            }
        }

        if (disposeNow)
        {
            opened.Dispose();
            return Closing();
        }

        return opening;
    }

    public void Keep(StashStore? current)
    {
        lock (gate)
        {
            if (exiting)
            {
                return;
            }

            tracked.Clear();
            if (current is not null)
            {
                tracked.Add(current);
            }
        }
    }

    public void Shutdown()
    {
        IDisposable? first;
        StashStore[] toDispose;
        lock (gate)
        {
            if (exiting)
            {
                return;
            }

            exiting = true;
            first = beforeStoreDispose;
            beforeStoreDispose = null;
            toDispose = [.. tracked];
            tracked.Clear();
        }

        first?.Dispose();
        foreach (var store in toDispose)
        {
            store.Dispose();
        }
    }

    private static StoreOpening Closing() =>
        new(null, [new Failure("Open the stash", "the stash", "ImageStash is closing")]);
}

/// <summary>
/// Closes show-request admission atomically when shutdown begins so a waiting launch receives no answer and takes
/// over once the mutex is released, without blocking the listener thread on the UI dispatcher (G3).
/// </summary>
internal sealed class ShowRequestGate
{
    private int closed;

    public void Listen(IOneInstance oneInstance, Action<Action> postToUi, Action showWindow, Func<bool>? isQuitting = null) =>
        oneInstance.ListenForShowRequests(acknowledge =>
        {
            if (IsClosing(oneInstance, isQuitting))
            {
                return;
            }

            postToUi(() =>
            {
                if (IsClosing(oneInstance, isQuitting))
                {
                    return;
                }

                showWindow();
                acknowledge();
            });
        });

    public void Close(IOneInstance oneInstance)
    {
        if (Interlocked.Exchange(ref closed, 1) == 0)
        {
            oneInstance.StopShowing();
        }
    }

    private bool IsClosing(IOneInstance oneInstance, Func<bool>? isQuitting)
    {
        if (Volatile.Read(ref closed) != 0)
        {
            return true;
        }

        if (isQuitting?.Invoke() == true)
        {
            Close(oneInstance);
            return true;
        }

        return false;
    }
}
