using Avalonia;

namespace ImageStash.Window;

/// <summary>
/// Watches a summoned stash window that did not become active right away (G1, G2): retries bringing it to the foreground
/// shortly after launch (covering a launcher such as Start Menu or Windows Search finishing its close) while no mouse
/// button is held, and while it remains an unfocused flyout watches for a fresh primary-button press outside its bounds
/// so a single outside click hands off to <see cref="FocusLossHide"/> and dismisses it (still waiting while the button is
/// held for a drag-drop onto the flyout, G11). Stops immediately once the window activates, hides, or is pinned past its
/// activation retries. UI thread only; the timer hands its firing to it.
/// </summary>
public sealed class InactiveFlyoutWatch
{
    /// <summary>How often the watch polls while the summoned window stays inactive.</summary>
    public static readonly TimeSpan Reading = TimeSpan.FromMilliseconds(25);

    private const int FirstRetryTick = 2;
    private const int LastRetryTick = 6;
    private const int MaxGuardedTicks = 20;

    private readonly Func<bool> isShowingInactive;
    private readonly Func<bool> focusLeft;
    private readonly Func<bool> primaryButtonHeld;
    private readonly Func<PixelPoint?> pointerPosition;
    private readonly Func<PixelRect> windowBounds;
    private readonly Func<bool> retryActivate;
    private readonly Action outsidePressed;
    private readonly ITimer timer;
    private bool watching;
    private int generation;
    private int ticks;
    private int idleTicks;
    private bool buttonWasHeld;

    public InactiveFlyoutWatch(
        Func<bool> isShowingInactive,
        Func<bool> focusLeft,
        Func<bool> primaryButtonHeld,
        Func<PixelPoint?> pointerPosition,
        Func<PixelRect> windowBounds,
        Func<bool> retryActivate,
        Action outsidePressed,
        TimeProvider clock,
        Action<Action> onUiThread)
    {
        this.isShowingInactive = isShowingInactive;
        this.focusLeft = focusLeft;
        this.primaryButtonHeld = primaryButtonHeld;
        this.pointerPosition = pointerPosition;
        this.windowBounds = windowBounds;
        this.retryActivate = retryActivate;
        this.outsidePressed = outsidePressed;
        timer = clock.CreateTimer(_ =>
        {
            var run = Volatile.Read(ref generation);
            onUiThread(() => Tick(run));
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Whether the watch is currently polling an inactive summoned window.</summary>
    public bool Watching => watching;

    /// <summary>Starts watching after a summon when the window did not become active; does nothing if already active.</summary>
    public void Start()
    {
        Stop();
        if (!isShowingInactive())
        {
            return;
        }

        watching = true;
        ticks = 0;
        idleTicks = 0;
        buttonWasHeld = primaryButtonHeld();
        timer.Change(Reading, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Stops watching (window activated, hid, or closed).</summary>
    public void Stop()
    {
        Interlocked.Increment(ref generation);
        watching = false;
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void Tick(int run)
    {
        if (run != Volatile.Read(ref generation))
        {
            return;
        }

        if (!watching || !isShowingInactive())
        {
            Stop();
            return;
        }

        var held = primaryButtonHeld();
        if (!buttonWasHeld && held && focusLeft() && pointerPosition() is { } pointer && !windowBounds().Contains(pointer))
        {
            Stop();
            outsidePressed();
            return;
        }

        buttonWasHeld = held;
        ticks++;
        if (!held)
        {
            idleTicks++;
            if (idleTicks == FirstRetryTick || idleTicks == LastRetryTick)
            {
                if (retryActivate() || !isShowingInactive())
                {
                    Stop();
                    return;
                }
            }
        }

        if ((idleTicks >= LastRetryTick || ticks >= MaxGuardedTicks) && !focusLeft())
        {
            Stop();
            return;
        }

        timer.Change(Reading, Timeout.InfiniteTimeSpan);
    }
}
