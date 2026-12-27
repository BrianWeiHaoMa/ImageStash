namespace ImageStash.Store;

/// <summary>
/// The settings in effect while ImageStash runs, and their one writer (State: Settings). A change takes effect at once;
/// it is written off the UI thread after a short quiet spell, so a window dragged across the screen is written once,
/// not once per pixel, and changes made meanwhile go into the same write, the latest winning. <see cref="Flush"/>
/// writes at once what is still unwritten, so a Quit right after a resize keeps it (G2, G3). <see cref="ChangeNow"/>
/// writes one change at once and answers whether it landed, for a step that must not go on before it has (State: Move).
/// </summary>
public sealed class SettingsKeeper
{
    /// <summary>How long changes collect before they are written.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);

    private readonly object gate = new();
    private readonly string folder;
    private readonly bool writable;
    private readonly TimeSpan heldFileRetry;
    private readonly TimeSpan quiet;
    private readonly Action<Failure> failed;
    private readonly Failure? unwritable;
    private Settings current;
    private Settings saved;
    private long revision;
    private long savedRevision;
    private long writingRevision;
    private int inFlight;
    private Outcome lastWrite = Outcome.Done;
    private Failure? lastWriteFailure;
    private readonly Queue<Failure> issuedWriteFailures = new();
    private Failure? detachedStartWithWindowsFailure;
    private bool scheduled;
    // Ends the quiet spell of the write scheduled, once a ChangeNow or Flush is waiting behind it.
    private CancellationTokenSource? hurry;
    private Task writes = Task.CompletedTask;
    private Task startWithWindowsQueue = Task.CompletedTask;
    private int startWithWindowsInFlight;
    private event Action<Outcome, bool>? startWithWindowsCompleted;

    /// <param name="load">The settings start read. While the file there could not be read or parsed, nothing is
    /// written: the defaults standing in would replace the user's own choices, the stash location among them.</param>
    /// <param name="failed">Told, on the writing thread, of a write still refused after the held-file retry (G35).</param>
    public SettingsKeeper(string folder, SettingsLoad load, TimeSpan heldFileRetry, TimeSpan quiet, Action<Failure> failed)
    {
        this.folder = folder;
        writable = load.AsSaved;
        unwritable = writable ? null : load.Failure ?? new Failure("Save settings", Settings.FileName, "the file could not be read at start, so ImageStash does not write over it");
        this.heldFileRetry = heldFileRetry;
        this.quiet = quiet;
        this.failed = failed;
        current = load.Settings;
        saved = load.Settings;
    }

    public Settings Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>The last settings confirmed written to <c>settings.json</c> (or loaded at start), which the next start will read (G32).</summary>
    public Settings Saved
    {
        get
        {
            lock (gate)
            {
                return saved;
            }
        }
    }

    /// <summary>The latest refused background write until the next change or successful write clears it (G35).</summary>
    internal Failure? LastWriteFailure
    {
        get
        {
            lock (gate)
            {
                return lastWriteFailure;
            }
        }
    }

    /// <summary>True when <paramref name="failure"/> was issued by an earlier background write that a newer change or successful write already superseded.</summary>
    internal bool IsStaleWriteFailure(Failure failure)
    {
        lock (gate)
        {
            if (ReferenceEquals(failure, lastWriteFailure))
            {
                return false;
            }

            foreach (var issued in issuedWriteFailures)
            {
                if (ReferenceEquals(issued, failure))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The latest Start-with-Windows refusal that completed while no Settings page was open, until a newer outcome replaces or clears it (G32, G35).</summary>
    internal Failure? DetachedStartWithWindowsFailure
    {
        get
        {
            lock (gate)
            {
                return detachedStartWithWindowsFailure;
            }
        }
    }

    /// <summary>True when a <see cref="Change"/> revision failed to persist and has not yet been saved on disk.</summary>
    internal bool HasUnsavedWriteFailure
    {
        get
        {
            lock (gate)
            {
                return writable && revision > savedRevision && !lastWrite.Succeeded;
            }
        }
    }

    /// <summary>True while one or more serialized Start-with-Windows updates are in flight (G36).</summary>
    internal bool StartWithWindowsInFlight
    {
        get
        {
            lock (gate)
            {
                return startWithWindowsInFlight > 0;
            }
        }
    }

    /// <summary>Raised when the serialized Start-with-Windows queue becomes idle.</summary>
    internal event Action? StartWithWindowsChanged;

    /// <summary>Raised when a background write fails or succeeds after an earlier write failure.</summary>
    internal event Action? WriteSettled;

    /// <summary>Raised on completion of each serialized Start-with-Windows toggle for any open Settings page (G16, G32).</summary>
    internal event Action<Outcome, bool>? StartWithWindowsCompleted
    {
        add
        {
            lock (gate)
            {
                startWithWindowsCompleted += value;
            }
        }
        remove
        {
            lock (gate)
            {
                startWithWindowsCompleted -= value;
            }
        }
    }

    /// <summary>Delivers a Start-with-Windows completion to every open Settings page, returning true when at least one received it.</summary>
    internal bool PublishStartWithWindowsOutcome(Outcome outcome, bool writeSucceeded)
    {
        Action<Outcome, bool>? handlers;
        lock (gate)
        {
            handlers = startWithWindowsCompleted;
            detachedStartWithWindowsFailure = handlers is null && !outcome.Succeeded ? outcome.Failure : null;
        }

        if (handlers is null)
        {
            return false;
        }

        handlers(outcome, writeSucceeded);
        return true;
    }

    /// <summary>Forwards a failure when no Settings page is open to display it (G16, G35).</summary>
    internal void NotifyDetachedFailure(Failure failure) => failed(failure);

    /// <summary>True while a write or Start-with-Windows update is scheduled or in flight, or an earlier <see cref="Change"/> revision has not yet landed on disk.</summary>
    public bool HasPendingWrite
    {
        get
        {
            lock (gate)
            {
                return (writable && (scheduled || inFlight > 0 || revision > savedRevision)) || startWithWindowsInFlight > 0;
            }
        }
    }

    /// <summary>
    /// Serializes <c>StartWithWindows</c> toggles on the shared keeper across Settings window close/reopen and lets
    /// <see cref="Flush"/> await any in-flight toggle before shutdown.
    /// </summary>
    internal Task<Outcome> RunStartWithWindows(Func<Task<Outcome>> work)
    {
        lock (gate)
        {
            startWithWindowsInFlight++;
            var previous = startWithWindowsQueue;
            var next = RunSerialized(previous, work);
            startWithWindowsQueue = next;
            return next;
        }

        async Task<Outcome> RunSerialized(Task previous, Func<Task<Outcome>> action)
        {
            try
            {
                await previous;
                return await action();
            }
            finally
            {
                bool idle;
                lock (gate)
                {
                    startWithWindowsInFlight--;
                    idle = startWithWindowsInFlight == 0;
                }

                if (idle)
                {
                    StartWithWindowsChanged?.Invoke();
                }
            }
        }
    }

    public void Change(Func<Settings, Settings> change)
    {
        lock (gate)
        {
            current = change(current);
            if (!writable)
            {
                return;
            }

            lastWriteFailure = null;
            revision++;
            if (scheduled)
            {
                return;
            }

            ScheduleWriteLocked(immediate: false);
        }
    }

    /// <summary>
    /// Writes <paramref name="change"/> applied to the settings as they are when its turn comes, after every write asked
    /// before it (a write still waiting for quiet is written at once), and answers that write's outcome.
    /// <see cref="Current"/> takes the change only once it is written, so a refused one leaves nothing to put back and no
    /// later write carries it; a change made meanwhile through <see cref="Change"/> is kept either way. While the keeper
    /// writes nothing (start could not read the file) it answers that failure and changes nothing.
    /// </summary>
    public Task<Outcome> ChangeNow(Func<Settings, Settings> change)
    {
        lock (gate)
        {
            if (unwritable is { } refused)
            {
                return Task.FromResult<Outcome>(refused);
            }

            if (scheduled)
            {
                hurry!.Cancel();
            }

            inFlight++;
            var written = writes.ContinueWith(_ => WriteNow(change), TaskScheduler.Default);
            writes = written;
            return written;
        }
    }

    /// <summary>
    /// Writes what is still unwritten without waiting for quiet, retrying any earlier failed <see cref="Change"/>
    /// revision without replaying a refused <see cref="ChangeNow"/>; completes with the final write's outcome.
    /// </summary>
    public Task<Outcome> Flush()
    {
        Task pending;
        Task togglePending;
        lock (gate)
        {
            if (scheduled)
            {
                hurry!.Cancel();
            }
            else if (writable && revision > savedRevision && revision > writingRevision)
            {
                ScheduleWriteLocked(immediate: true);
            }

            pending = writes;
            togglePending = startWithWindowsQueue;
        }

        return AwaitFlush(pending, togglePending);
    }

    private void ScheduleWriteLocked(bool immediate)
    {
        scheduled = true;
        inFlight++;
        hurry = new CancellationTokenSource();
        var quietEnds = hurry;
        if (immediate)
        {
            quietEnds.Cancel();
        }

        writes = writes.ContinueWith(_ => WriteLatest(quietEnds), TaskScheduler.Default).Unwrap();
    }

    private async Task<Outcome> AwaitFlush(Task pending, Task togglePending)
    {
        while (true)
        {
            await togglePending.ConfigureAwait(false);
            await pending.ConfigureAwait(false);
            lock (gate)
            {
                if (startWithWindowsInFlight > 0 && togglePending != startWithWindowsQueue)
                {
                    togglePending = startWithWindowsQueue;
                    pending = writes;
                    continue;
                }

                if (scheduled)
                {
                    hurry!.Cancel();
                    pending = writes;
                    togglePending = startWithWindowsQueue;
                    continue;
                }

                if (inFlight > 0 && pending != writes)
                {
                    pending = writes;
                    togglePending = startWithWindowsQueue;
                    continue;
                }

                return revision > savedRevision ? lastWrite : Outcome.Done;
            }
        }
    }

    private async Task WriteLatest(CancellationTokenSource quietEnds)
    {
        try
        {
            try
            {
                await Task.Delay(quiet, quietEnds.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            Settings latest;
            long targetRevision;
            lock (gate)
            {
                scheduled = false;
                // Nothing cancels it once scheduled is false, which is read and set under the same lock.
                quietEnds.Dispose();
                if (revision <= savedRevision)
                {
                    return;
                }

                latest = current;
                targetRevision = revision;
                writingRevision = targetRevision;
            }

            try
            {
                var written = Settings.Write(folder, latest, heldFileRetry);
                bool notifySettled;
                lock (gate)
                {
                    var hadFailure = !lastWrite.Succeeded || lastWriteFailure is not null;
                    lastWrite = written;
                    if (written.Succeeded)
                    {
                        saved = latest;
                        lastWriteFailure = null;
                        if (targetRevision > savedRevision)
                        {
                            savedRevision = targetRevision;
                        }

                        notifySettled = hadFailure;
                    }
                    else
                    {
                        lastWriteFailure = written.Failure;
                        if (issuedWriteFailures.Count >= 16)
                        {
                            issuedWriteFailures.Dequeue();
                        }

                        issuedWriteFailures.Enqueue(written.Failure);
                        notifySettled = true;
                    }
                }

                if (!written.Succeeded)
                {
                    failed(written.Failure);
                }

                if (notifySettled)
                {
                    WriteSettled?.Invoke();
                }
            }
            finally
            {
                lock (gate)
                {
                    writingRevision = 0;
                }
            }
        }
        finally
        {
            lock (gate)
            {
                inFlight--;
            }
        }
    }

    // Its caller names a refusal itself, so it is not told to failed as well.
    private Outcome WriteNow(Func<Settings, Settings> change)
    {
        try
        {
            Settings changed;
            long baseRevision;
            lock (gate)
            {
                changed = change(current);
                baseRevision = revision;
            }

            var written = Settings.Write(folder, changed, heldFileRetry);
            var notifySettled = false;
            if (written.Succeeded)
            {
                lock (gate)
                {
                    var hadFailure = !lastWrite.Succeeded || lastWriteFailure is not null;
                    saved = changed;
                    current = change(current);
                    if (revision == baseRevision)
                    {
                        revision++;
                        savedRevision = revision;
                        lastWrite = Outcome.Done;
                        lastWriteFailure = null;
                        notifySettled = hadFailure;
                    }
                    else
                    {
                        // A concurrent Change arrived mid-write; its scheduled WriteLatest will persist both.
                        revision++;
                    }
                }
            }

            if (notifySettled)
            {
                WriteSettled?.Invoke();
            }

            return written;
        }
        finally
        {
            lock (gate)
            {
                inFlight--;
            }
        }
    }
}
