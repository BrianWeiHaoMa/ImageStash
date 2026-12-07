using Avalonia;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="InactiveFlyoutWatch"/>: when a summoned window starts inactive (for example after Start Menu or Search
/// closes), it retries foreground activation shortly afterwards while no mouse button is held, and while it stays an
/// unfocused flyout a fresh primary click outside its bounds hands off to <see cref="FocusLossHide"/> so one click
/// outside closes it (G1, G2, G11).
/// </summary>
[TestClass]
public sealed class InactiveFlyoutWatchTests
{
    [TestMethod]
    public void AnAlreadyActiveWindowStartsNoWatchOrRetry()
    {
        var desk = new Desk { ShowingInactive = false };

        desk.Watch.Start();
        desk.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.IsFalse(desk.Watch.Watching);
        Assert.IsNull(desk.Clock.NextDue);
        Assert.AreEqual(0, desk.Retries);
        Assert.AreEqual(0, desk.OutsidePresses);
    }

    [TestMethod]
    public void AnInactiveSummonRetriesActivationAtFiftyMillisecondsAndStopsOnceActive()
    {
        var desk = new Desk { ActivateOnAttempt = 1 };

        desk.Watch.Start();
        Assert.IsTrue(desk.Watch.Watching);

        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(0, desk.Retries, "waits for the 50 ms retry tick");

        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(1, desk.Retries, "retried at 50 ms");
        Assert.IsFalse(desk.Watch.Watching, "stopped once active");
        Assert.IsNull(desk.Clock.NextDue);

        desk.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(1, desk.Retries, "no further retry");
    }

    [TestMethod]
    public void AnInactiveSummonRetriesAgainAtOneHundredFiftyMillisecondsWhenTheFirstRetryFails()
    {
        var desk = new Desk { ActivateOnAttempt = 2 };

        desk.Watch.Start();
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 2);
        Assert.AreEqual(1, desk.Retries);
        Assert.IsTrue(desk.Watch.Watching);

        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 4);
        Assert.AreEqual(2, desk.Retries, "second retry at 150 ms");
        Assert.IsFalse(desk.Watch.Watching, "stopped once active");
        Assert.IsNull(desk.Clock.NextDue);
    }

    [TestMethod]
    public void AFreshPrimaryPressOutsideAnUnfocusedFlyoutDismissesItAndCancelsPendingRetries()
    {
        var desk = new Desk { Pointer = new PixelPoint(10, 10) };

        desk.Watch.Start();
        desk.ButtonHeld = true;
        desk.Clock.Advance(InactiveFlyoutWatch.Reading);

        Assert.AreEqual(1, desk.OutsidePresses, "one outside click hands off to FocusLossHide (G2)");
        Assert.AreEqual(0, desk.Retries, "does not steal focus after the user clicked outside");
        Assert.IsFalse(desk.Watch.Watching);
        Assert.IsNull(desk.Clock.NextDue);
    }

    [TestMethod]
    public void AButtonAlreadyHeldAtSummonDoesNotDismissUntilReleasedAndPressedAgainOutside()
    {
        var desk = new Desk { ButtonHeld = true, Pointer = new PixelPoint(10, 10) };

        desk.Watch.Start();
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 6);
        Assert.AreEqual(0, desk.OutsidePresses, "a button still down from clicking Start Menu does not dismiss");
        Assert.AreEqual(0, desk.Retries, "never steals focus while the button is held");

        desk.ButtonHeld = false;
        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(0, desk.OutsidePresses);

        desk.ButtonHeld = true;
        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(1, desk.OutsidePresses, "a fresh outside press after release dismisses it");
        Assert.IsFalse(desk.Watch.Watching);
    }

    [TestMethod]
    public void APressInsideTheFlyoutDoesNotTriggerOutsideDismissal()
    {
        var desk = new Desk { Pointer = new PixelPoint(250, 250) };

        desk.Watch.Start();
        desk.ButtonHeld = true;
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 3);

        Assert.AreEqual(0, desk.OutsidePresses, "a press inside the flyout activates it instead of hiding it");
        Assert.IsTrue(desk.Watch.Watching);
    }

    [TestMethod]
    public void APinnedOrGuardedWindowRetriesActivationThenStopsWithoutDismissingOnOutsideClicks()
    {
        var desk = new Desk { FocusLeft = false, Pointer = new PixelPoint(10, 10) };

        desk.Watch.Start();
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 6);

        Assert.AreEqual(2, desk.Retries, "both activation retries ran for a pinned window");
        Assert.IsFalse(desk.Watch.Watching, "stops once retries finish when FocusLeft is false");
        Assert.IsNull(desk.Clock.NextDue);
        Assert.AreEqual(0, desk.OutsidePresses);
    }

    [TestMethod]
    public void HoldingTheButtonAtSummonPausesRetriesInsteadOfExhaustingThem()
    {
        var desk = new Desk { FocusLeft = false, ButtonHeld = true, ActivateOnAttempt = 1 };

        desk.Watch.Start();
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 8);
        Assert.AreEqual(0, desk.Retries, "no retry while the button stays held");
        Assert.IsTrue(desk.Watch.Watching, "retries are paused, not exhausted");

        desk.ButtonHeld = false;
        desk.Clock.Advance(InactiveFlyoutWatch.Reading * 2);
        Assert.AreEqual(1, desk.Retries, "retries after the button comes up");
        Assert.IsFalse(desk.Watch.Watching, "and stops once active");
        Assert.IsNull(desk.Clock.NextDue);
    }

    [TestMethod]
    public void StopCancelsPendingRetriesAndOutsideClickWatching()
    {
        var desk = new Desk { Pointer = new PixelPoint(10, 10) };

        desk.Watch.Start();
        desk.Watch.Stop();
        desk.ButtonHeld = true;
        desk.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.IsFalse(desk.Watch.Watching);
        Assert.IsNull(desk.Clock.NextDue);
        Assert.AreEqual(0, desk.Retries);
        Assert.AreEqual(0, desk.OutsidePresses);
    }

    [TestMethod]
    public void AQueuedTickFromAnEarlierSummonDoesNotAdvanceAFreshStart()
    {
        Desk? desk = null;
        var restarted = false;
        desk = new Desk(run =>
        {
            if (!restarted)
            {
                // A second summon starts on the UI thread before the first summon's already-posted tick executes.
                restarted = true;
                desk!.Watch.Start();
            }

            run();
        });

        desk.Watch.Start();
        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.IsTrue(restarted);
        Assert.AreEqual(0, desk.Retries, "the stale tick from the earlier summon was ignored");

        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(0, desk.Retries, "fresh start is only at its first tick (25 ms), not its 50 ms retry");

        desk.Clock.Advance(InactiveFlyoutWatch.Reading);
        Assert.AreEqual(1, desk.Retries, "fresh start retries on its own second tick (50 ms)");
    }

    private sealed class Desk
    {
        public Desk(Action<Action>? onUiThread = null) => Watch = new InactiveFlyoutWatch(
            () => ShowingInactive,
            () => FocusLeft,
            () => ButtonHeld,
            () => Pointer,
            () => Bounds,
            () =>
            {
                Retries++;
                if (ActivateOnAttempt == Retries)
                {
                    ShowingInactive = false;
                    return true;
                }

                return false;
            },
            () => OutsidePresses++,
            Clock,
            onUiThread ?? (run => run()));

        public SteppedClock Clock { get; } = new();

        public InactiveFlyoutWatch Watch { get; }

        public bool ShowingInactive { get; set; } = true;

        public bool FocusLeft { get; set; } = true;

        public bool ButtonHeld { get; set; }

        public PixelPoint? Pointer { get; set; } = new(10, 10);

        public PixelRect Bounds { get; set; } = new(200, 200, 460, 640);

        public int? ActivateOnAttempt { get; set; }

        public int Retries { get; private set; }

        public int OutsidePresses { get; private set; }
    }
}
