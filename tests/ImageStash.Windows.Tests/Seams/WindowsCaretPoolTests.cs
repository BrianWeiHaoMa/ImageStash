using System.Diagnostics;
using Avalonia;
using ImageStash.Windows.Seams;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Bounded MTA accessibility pool, independent <c>PerMonitorAwareV2</c> Step 1, <c>IUIAutomation2</c> timeout
/// configuration, and <c>Marshal.ReleaseComObject</c> lifetime for <see cref="WindowsCaret"/> (G1, G35).
/// </summary>
[TestClass]
public sealed class WindowsCaretPoolTests
{
    [TestMethod]
    public async Task TwentyRapidFindsOverAHungAccessibilityLookupCapLiveMtaWorkersToTwoUntilWorkerExit()
    {
        var pool = new WindowsCaret.CaretPool(WindowsCaret.MaxAccessibilityWorkers);
        using var releaseHung = new ManualResetEventSlim(false);
        using var twoStarted = new CountdownEvent(WindowsCaret.MaxAccessibilityWorkers);
        var totalStarted = 0;
        var peakLive = 0;
        var apartments = new List<ApartmentState>();
        var gate = new object();

        WindowsCaret.Step1Result NoWin32Caret(nint hwnd) =>
            new(null, new WindowsCaret.AccessibilityContext(hwnd, 100, [hwnd], 100));

        CaretFound? HungAccessibility(WindowsCaret.AccessibilityContext context, TimeSpan bound)
        {
            var current = Interlocked.Increment(ref totalStarted);
            lock (gate)
            {
                apartments.Add(Thread.CurrentThread.GetApartmentState());
                peakLive = Math.Max(peakLive, pool.LiveWorkers);
            }

            if (current <= WindowsCaret.MaxAccessibilityWorkers)
            {
                twoStarted.Signal();
            }

            releaseHung.Wait(TimeSpan.FromSeconds(10));
            return new CaretFound(new PixelRect(1, 2, 3, 20), CaretStep.AccessibleCaret);
        }

        try
        {
            var bound = TimeSpan.FromMilliseconds(30);
            for (var i = 0; i < 20; i++)
            {
                var found = await pool.Find(0x1000 + i, bound, NoWin32Caret, HungAccessibility);
                Assert.IsNull(found, $"call {i}: hung accessibility lookup returns null");
            }

            Assert.IsTrue(twoStarted.Wait(TimeSpan.FromSeconds(2)), "two MTA workers started");
            Assert.AreEqual(2, Volatile.Read(ref totalStarted), "at most 2 MTA worker threads spawned across 20 rapid calls");
            Assert.AreEqual(2, pool.LiveWorkers, "both slots remain held while workers are blocked");
            Assert.IsLessThanOrEqualTo(2, peakLive, "live MTA workers never exceeded 2");
            CollectionAssert.AreEqual(new[] { ApartmentState.MTA, ApartmentState.MTA }, apartments);

            // Saturated calls return null immediately without waiting for the bound.
            var clock = Stopwatch.StartNew();
            var saturated = await pool.Find(0x2000, TimeSpan.FromSeconds(5), NoWin32Caret, HungAccessibility);
            Assert.IsNull(saturated);
            Assert.IsLessThan(200, clock.ElapsedMilliseconds, "saturated pool returns immediately instead of waiting for bound");
        }
        finally
        {
            releaseHung.Set();
        }

        // Once the blocked workers exit, slots are released and a subsequent lookup succeeds.
        var deadline = Stopwatch.StartNew();
        while (pool.LiveWorkers > 0 && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(10);
        }

        Assert.AreEqual(0, pool.LiveWorkers, "all worker slots released after workers exited");
        var recovered = await pool.Find(
            0x3000,
            TimeSpan.FromSeconds(2),
            NoWin32Caret,
            (_, _) => new CaretFound(new PixelRect(10, 20, 1, 18), CaretStep.Selection));
        Assert.AreEqual(new CaretFound(new PixelRect(10, 20, 1, 18), CaretStep.Selection), recovered);
    }

    [TestMethod]
    public async Task Step1Win32CaretResolvesImmediatelyUnderPerMonitorAwareV2EvenWhileBothMtaSlotsAreHung()
    {
        const nint perMonitorAwareV2 = -4;
        const nint callerOriginalDpi = -2;
        var pool = new WindowsCaret.CaretPool(WindowsCaret.MaxAccessibilityWorkers);
        using var releaseHung = new ManualResetEventSlim(false);
        using var twoStarted = new CountdownEvent(WindowsCaret.MaxAccessibilityWorkers);

        try
        {
            for (var i = 0; i < 2; i++)
            {
                await pool.Find(
                    0x1000 + i,
                    TimeSpan.FromMilliseconds(20),
                    hwnd => new WindowsCaret.Step1Result(null, new WindowsCaret.AccessibilityContext(hwnd, 100, [hwnd], 100)),
                    (_, _) =>
                    {
                        twoStarted.Signal();
                        releaseHung.Wait(TimeSpan.FromSeconds(10));
                        return null;
                    });
            }

            Assert.IsTrue(twoStarted.Wait(TimeSpan.FromSeconds(2)));
            Assert.AreEqual(2, pool.LiveWorkers);

            var dpiTransitions = new List<nint>();
            nint currentDpi = callerOriginalDpi;
            nint FakeSetDpi(nint requested)
            {
                dpiTransitions.Add(requested);
                var previous = currentDpi;
                currentDpi = requested;
                return previous;
            }

            var expected = new CaretFound(new PixelRect(40, 50, 2, 22), CaretStep.WindowsCaret);
            var clock = Stopwatch.StartNew();
            var found = await pool.Find(
                0x4000,
                TimeSpan.FromSeconds(2),
                _ =>
                {
                    Assert.AreEqual(perMonitorAwareV2, currentDpi, "Step 1 executes under PerMonitorAwareV2");
                    return new WindowsCaret.Step1Result(expected, null);
                },
                (_, _) =>
                {
                    Assert.Fail("Step 2/3 must not run when Step 1 finds a Win32 caret");
                    return null;
                },
                FakeSetDpi);

            Assert.AreEqual(expected, found);
            Assert.IsLessThan(200, clock.ElapsedMilliseconds, "Step 1 bypasses the saturated MTA pool");
            Assert.AreEqual(callerOriginalDpi, currentDpi, "caller thread DPI awareness context is restored in finally");
            CollectionAssert.AreEqual(new nint[] { perMonitorAwareV2, callerOriginalDpi }, dpiTransitions);
        }
        finally
        {
            releaseHung.Set();
        }
    }

    [TestMethod]
    public void UiAutomation2ConfiguresConnectionAndTransactionTimeoutsOnWindows11()
    {
        (bool Supported, uint ConnectionMs, uint TransactionMs) result = default;
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                result = WindowsCaret.ProbeUiAutomationTimeouts(TimeSpan.FromMilliseconds(250));
            }
            catch (Exception error)
            {
                failure = error;
            }
        })
        { IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(result.Supported, "CUIAutomation8 implements IUIAutomation2 on Windows 11");
        Assert.AreEqual(250u, result.ConnectionMs, "IUIAutomation2.ConnectionTimeout set to bound");
        Assert.AreEqual(250u, result.TransactionMs, "IUIAutomation2.TransactionTimeout set to bound");
    }
}
