namespace ImageStash.Seams;

/// <summary>One running ImageStash per user session (G3).</summary>
public interface IOneInstance
{
    /// <summary>Takes the session's instance for as long as this process runs; false when another process holds it.</summary>
    bool TryHold();

    /// <summary>
    /// Asks the running instance to show its window and waits until it answers that it has (false), or until the
    /// session's instance is let go unanswered and this process takes it instead (true) (G3).
    /// </summary>
    bool SignalOrHold();

    /// <summary>
    /// Calls <paramref name="showRequested"/> each time another launch asks this instance to show its window,
    /// on a thread of the seam's own; the caller moves it to the UI thread and calls its argument once the window has shown.
    /// </summary>
    void ListenForShowRequests(Action<Action> showRequested);

    /// <summary>
    /// Closes show-request admission once this instance begins shutting down so waiting launches receive no answer and
    /// take over once the mutex is released (G3).
    /// </summary>
    void StopShowing();
}
