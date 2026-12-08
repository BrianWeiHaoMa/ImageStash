using System.Runtime.InteropServices;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

/// <summary>
/// One instance per Windows session: a <c>Local\</c> named mutex held for the process's lifetime, a <c>Local\</c> named
/// event a second launch signals, and a <c>Local\</c> named answer event the running instance sets once its window has
/// shown (G3, S7: <c>Local\</c> names are scoped to the caller's session).
/// </summary>
public sealed class WindowsOneInstance : IOneInstance, IDisposable
{
    public const string SessionName = "ImageStash";

    // Re-signal while waiting so a launch competing with another waiter still reaches the winner once it starts listening.
    private static readonly TimeSpan SignalRetryInterval = TimeSpan.FromMilliseconds(200);

    private readonly object gate = new();
    private readonly Mutex mutex;
    private readonly EventWaitHandle showRequests;
    private readonly EventWaitHandle showAnswered;
    private readonly ManualResetEvent stopping = new(false);
    private Thread? listener;
    private int? holdingThread;
    private bool acceptingShow = true;
    private bool handlesDisposed;
    private int disposed;

    /// <param name="name">The name the kernel objects are derived from; checks pass a name of their own.</param>
    public WindowsOneInstance(string name)
    {
        mutex = new Mutex(false, $@"Local\{name}.Instance");
        showRequests = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.ShowWindow");
        showAnswered = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.ShowAnswered");
    }

    public bool TryHold()
    {
        bool held;
        try
        {
            held = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance was killed; its mutex is now this one's.
            held = true;
        }

        holdingThread = held ? Environment.CurrentManagedThreadId : null;
        return held;
    }

    public bool SignalOrHold()
    {
        // Clear any stale answer left by a previous launch killed before consuming it.
        showAnswered.Reset();
        while (true)
        {
            // Transfer the second launch's foreground permission before the running instance handles its request (G3).
            AllowSetForegroundWindow(unchecked((uint)-1)); // ASFW_ANY
            showRequests.Set();

            int signaled;
            try
            {
                // Check mutex first so a released or abandoned mutex always takes priority over a stale answer event (G3).
                signaled = WaitHandle.WaitAny([mutex, showAnswered], SignalRetryInterval);
            }
            catch (AbandonedMutexException)
            {
                // Index 0 is the mutex; the previous instance died before answering, so this launch owns it now (G3).
                holdingThread = Environment.CurrentManagedThreadId;
                return true;
            }

            if (signaled == 0)
            {
                holdingThread = Environment.CurrentManagedThreadId;
                return true;
            }

            if (signaled == 1)
            {
                return false;
            }
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    public void ListenForShowRequests(Action<Action> showRequested)
    {
        lock (gate)
        {
            if (!acceptingShow || handlesDisposed)
            {
                return;
            }

            showAnswered.Reset();
        }

        listener = new Thread(() =>
        {
            // The stop is asked first: a waiting launch signals again every SignalRetryInterval, so a request taken ahead of
            // the stop whenever both are set would keep this thread handling them, and Dispose's wait for it, without end.
            while (WaitHandle.WaitAny([stopping, showRequests]) == 1)
            {
                showRequested(AcknowledgeShow);
            }
        })
        {
            IsBackground = true,
            Name = "Show requests",
        };
        listener.Start();
    }

    public void StopShowing()
    {
        lock (gate)
        {
            if (!acceptingShow)
            {
                return;
            }

            acceptingShow = false;
            if (!handlesDisposed && holdingThread is not null)
            {
                showAnswered.Reset();
            }

            if (!handlesDisposed)
            {
                stopping.Set();
            }
        }
    }

    private void AcknowledgeShow()
    {
        lock (gate)
        {
            if (!acceptingShow || handlesDisposed)
            {
                return;
            }

            showAnswered.Set();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        StopShowing();
        // The listener waits on the handles disposed below, so it ends first; a show request in flight completes.
        listener?.Join();

        lock (gate)
        {
            handlesDisposed = true;
        }

        // Only the thread that took a mutex can release it; any other holder is released when its thread ends.
        if (holdingThread == Environment.CurrentManagedThreadId)
        {
            mutex.ReleaseMutex();
        }

        holdingThread = null;

        mutex.Dispose();
        showRequests.Dispose();
        showAnswered.Dispose();
        stopping.Dispose();
    }
}
