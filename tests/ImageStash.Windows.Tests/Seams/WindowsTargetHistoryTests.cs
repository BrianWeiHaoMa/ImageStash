using ImageStash.Seams;
using ImageStash.Windows.Seams;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Anchored <see cref="WindowsTarget.LastBeforeMine"/> and occurrence-latched <see cref="WindowsTarget.HoldBeforeMine"/>
/// history checks (G8): verifies <c>[A, own, B]</c> and <c>[A, own, B, own]</c> never return <c>B</c>, queued
/// <c>[B, own]</c> returns <c>null</c> rather than stale <c>A</c>, and <see cref="WindowsTarget.HoldBeforeMine"/>
/// caches its resolved target (including <c>null</c>) across already-reported, catch-up-timed-out, and
/// pending-at-capture occurrences (including two queued activations of the same window), reactivations, and 17-report
/// eviction.
/// </summary>
[TestClass]
public sealed class WindowsTargetHistoryTests
{
    private const nint WindowA = 0x1001;
    private const nint WindowB = 0x1002;
    private const nint WindowC = 0x1003;
    private const nint OwnWindow = 0x2001;
    private const nint OtherOwnWindow = 0x2002;
    private const nint SwitcherWindow = 0x3001;

    private static readonly PasteTarget AppA = new(WindowA, "Slack");
    private static readonly PasteTarget AppB = new(WindowB, "Discord");
    private static readonly PasteTarget AppC = new(WindowC, "Teams");

    private static ForegroundReading? ReadStub(nint hwnd) => hwnd switch
    {
        WindowA => new ForegroundReading(false, AppA),
        WindowB => new ForegroundReading(false, AppB),
        WindowC => new ForegroundReading(false, AppC),
        OwnWindow => new ForegroundReading(true, null),
        OtherOwnWindow => new ForegroundReading(true, null),
        SwitcherWindow => null,
        _ => new ForegroundReading(false, new PasteTarget(hwnd, $"App-{hwnd}")),
    };

    [TestMethod]
    public void LastBeforeMineReturnsAButNeverBWhenBArrivesAfterOwnDuringCaughtUp()
    {
        var calls = 0;
        var nowTick = 115;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                // First GetForegroundWindow sees OwnWindow; during CaughtUp focus moves to WindowB.
                GetForegroundWindow = () => calls++ == 0 ? OwnWindow : WindowB,
                ReadWindow = ReadStub,
                CaughtUp = () => true,
                TickCount = () => nowTick,
            },
            startHook: false);

        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);
        seam.Report(WindowB, 120);

        Assert.AreEqual(AppA, seam.LastBeforeMine(), "must anchor to OwnWindow and return A, never B that came after");
    }

    [TestMethod]
    public void LastBeforeMineStaysAnchoredToSampledOccurrenceWhenBAndSecondOwnArriveDuringCaughtUp()
    {
        var nowTick = 115;
        WindowsTarget? seamRef = null;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () =>
                {
                    // During CaughtUp, focus moves to B and back to OwnWindow after captureTime (115).
                    seamRef!.Report(WindowB, 130);
                    seamRef!.Report(OwnWindow, 140);
                    return true;
                },
                TickCount = () => nowTick,
            },
            startHook: false);
        seamRef = seam;

        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);

        Assert.AreEqual(AppA, seam.LastBeforeMine(), "second activation after captureTime must not replace A");
    }

    [TestMethod]
    public void LastBeforeMineReturnsNullWhileCurrentActivationIsQueuedEvenWithOlderOwnInHistory()
    {
        var caughtUp = true;
        var nowTick = 135;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => caughtUp,
                TickCount = () => nowTick,
            },
            startHook: false);

        // Older [A, own] followed by switch to B; user clicked back to OwnWindow, whose new hook report has not arrived yet.
        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);
        seam.Report(WindowB, 120);

        Assert.IsNull(seam.LastBeforeMine(), "OwnWindow is live foreground while tail is B: must not bind stale [A, own]");

        // Once the pending OwnWindow report arrives, LastBeforeMine resolves to B.
        seam.Report(OwnWindow, 130);
        Assert.AreEqual(AppB, seam.LastBeforeMine());

        // While CaughtUp times out, LastBeforeMine also returns null even if [B, own] is already at the tail.
        caughtUp = false;
        Assert.IsNull(seam.LastBeforeMine());
    }

    [TestMethod]
    public void HoldBeforeMineCachesResolvedTargetAcrossReactivationAnd17ReportEviction()
    {
        var nowTick = 115;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => true,
                TickCount = () => nowTick,
            },
            startHook: false);

        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);

        var held = seam.HoldBeforeMine();
        Assert.AreEqual(AppA, held.Read());

        // Reactivate OwnWindow from B and push 18 additional reports to evict the 16-entry ring buffer.
        seam.Report(WindowB, 120);
        seam.Report(OwnWindow, 130);
        for (var i = 0; i < 18; i++)
        {
            seam.Report(0x4000 + i, 200 + i);
        }

        Assert.AreEqual(AppA, held.Read(), "cached occurrence survives reactivation and 17+ report eviction");
    }

    [TestMethod]
    public void HoldBeforeMineCachesResolvedNullAcrossReactivationAnd17ReportEviction()
    {
        var nowTick = 115;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => true,
                TickCount = () => nowTick,
            },
            startHook: false);

        seam.Report(OtherOwnWindow, 100);
        seam.Report(OwnWindow, 110);

        var held = seam.HoldBeforeMine();
        Assert.IsNull(held.Read(), "window before OwnWindow was another own window, so resolved target is null");

        seam.Report(WindowB, 120);
        seam.Report(OwnWindow, 130);
        for (var i = 0; i < 18; i++)
        {
            seam.Report(0x4000 + i, 200 + i);
        }

        Assert.IsNull(held.Read(), "resolved null stays cached across reactivation and eviction");
    }

    [TestMethod]
    public void HoldBeforeMinePreservesAlreadyRecordedReportWhenCaughtUpTimesOut()
    {
        var caughtUp = false;
        var nowTick = 115;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => caughtUp,
                TickCount = () => nowTick,
            },
            startHook: false);

        // A -> OwnWindow was already recorded before CaughtUp() timed out.
        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);

        var held = seam.HoldBeforeMine();
        Assert.IsNull(held.Read(), "null while hook catch-up is still failing");

        // Later catch-up succeeds; even if B -> OwnWindow arrives afterwards, the original A stands.
        caughtUp = true;
        Assert.AreEqual(AppA, held.Read(), "resolves to A once catch-up succeeds");

        seam.Report(WindowB, 150);
        seam.Report(OwnWindow, 160);
        Assert.AreEqual(AppA, held.Read(), "stays A after later reactivation from B");
    }

    [TestMethod]
    public void HoldBeforeMinePendingAtCaptureLatchesToExactArrivalAndSurvivesReactivationAndEviction()
    {
        var caughtUp = false;
        var nowTick = 135;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => caughtUp,
                TickCount = () => nowTick,
            },
            startHook: false);

        // Older [A, own] already in history while [B, own] (at t=120..130 <= 135) is still queued in the hook.
        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);

        var held = seam.HoldBeforeMine();
        Assert.IsNull(held.Read(), "must return null while queued [B, own] has not arrived");

        // Queued reports arrive, followed immediately by reactivation from C (t > 135) and 18 more reports before Read().
        caughtUp = true;
        seam.Report(WindowB, 120);
        seam.Report(SwitcherWindow, 125);
        seam.Report(OwnWindow, 130);
        seam.Report(WindowC, 140);
        seam.Report(OwnWindow, 150);
        for (var i = 0; i < 18; i++)
        {
            seam.Report(0x5000 + i, 200 + i);
        }

        Assert.AreEqual(AppB, held.Read(), "latched to the exact [B, own] arrival and ignored later [C, own] and eviction");
    }

    [TestMethod]
    public void HoldBeforeMineWithTwoQueuedActivationsOfSameOwnWindowSelectsLatestBeforeCapture()
    {
        var caughtUp = false;
        var nowTick = 135;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => caughtUp,
                TickCount = () => nowTick,
            },
            startHook: false);

        // Both [A, OwnWindow] and [B, OwnWindow] are still queued when HoldBeforeMine captures at t=135.
        var held = seam.HoldBeforeMine();
        Assert.IsNull(held.Read());

        caughtUp = true;
        seam.Report(WindowA, 90);
        seam.Report(OwnWindow, 100);
        seam.Report(WindowB, 120);
        seam.Report(OwnWindow, 130);

        Assert.AreEqual(AppB, held.Read(), "selects B from the second queued activation before captureTime, not A");
    }

    [TestMethod]
    public void HoldBeforeMinePendingAtCaptureResolvingToNullCachesNullAcrossLaterReactivation()
    {
        var caughtUp = false;
        var nowTick = 135;
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                GetForegroundWindow = () => OwnWindow,
                ReadWindow = ReadStub,
                CaughtUp = () => caughtUp,
                TickCount = () => nowTick,
            },
            startHook: false);

        seam.Report(WindowA, 100);
        seam.Report(OwnWindow, 110);

        var held = seam.HoldBeforeMine();
        Assert.IsNull(held.Read());

        // Pending occurrence came from OtherOwnWindow (null target) at t=130 <= 135, then later C -> OwnWindow at t=150.
        caughtUp = true;
        seam.Report(OtherOwnWindow, 120);
        seam.Report(OwnWindow, 130);
        seam.Report(WindowC, 140);
        seam.Report(OwnWindow, 150);

        Assert.IsNull(held.Read(), "pending occurrence that resolved to null stays null across later reactivation");
    }
}
