using ImageStash.Seams;

namespace ImageStash.Tests.Support;

/// <summary>A One-instance seam that records what a start asked of it, the instance free or held by another process as the check sets.</summary>
public sealed class RecordingOneInstance : IOneInstance
{
    private Action<Action>? showHandler;

    public List<string> Calls { get; } = [];

    /// <summary>Whether no other process holds the session's instance, so a hold succeeds.</summary>
    public bool Free { get; init; } = true;

    /// <summary>Whether the running instance answers a show request (true) or lets go of the mutex unanswered (false, so this launch takes over).</summary>
    public bool Answered { get; init; } = true;

    public bool TryHold()
    {
        Calls.Add("hold");
        return Free;
    }

    public bool SignalOrHold()
    {
        Calls.Add("signal");
        return !Answered;
    }

    public void ListenForShowRequests(Action<Action> showRequested)
    {
        Calls.Add("listen");
        showHandler = showRequested;
    }

    public void StopShowing() => Calls.Add("stop");

    /// <summary>Delivers one show request to the registered listener and returns whether the handler acknowledged it.</summary>
    public bool DeliverShowRequest(Action? runPosted = null)
    {
        var acknowledged = false;
        showHandler?.Invoke(() => acknowledged = true);
        runPosted?.Invoke();
        return acknowledged;
    }
}
