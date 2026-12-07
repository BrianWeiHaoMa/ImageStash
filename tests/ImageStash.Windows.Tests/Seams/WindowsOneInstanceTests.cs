using ImageStash.Windows.Seams;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>G3, S7: one holder per name; a second launch is refused and its signal reaches the holder; a new holder after the first ends.</summary>
[TestClass]
public sealed class WindowsOneInstanceTests
{
    private readonly string name = "ImageStash.Tests." + Guid.NewGuid().ToString("N");

    [TestMethod]
    public void ASecondLaunchIsRefusedAndItsSignalReachesTheRunningInstance()
    {
        using var running = new WindowsOneInstance(name);
        Assert.IsTrue(running.TryHold());
        using var asked = new ManualResetEventSlim();
        running.ListenForShowRequests(acknowledge =>
        {
            asked.Set();
            acknowledge();
        });

        // A mutex is re-entrant on its owning thread; the second launch is another process, so another thread here.
        var (secondHeld, tookOver) = OnOtherThread(() =>
        {
            using var second = new WindowsOneInstance(name);
            var held = second.TryHold();
            var acquired = !held && second.SignalOrHold();
            return (held, acquired);
        });

        Assert.IsFalse(secondHeld);
        Assert.IsFalse(tookOver, "the running instance answered so the second launch must exit without taking over (G3)");
        Assert.IsTrue(asked.Wait(TimeSpan.FromSeconds(5)), "the running instance was not asked to show its window");
    }

    [TestMethod]
    public void QuittingWhileAShowRequestIsHandledWaitsForItAndEndsTheListener()
    {
        var running = new WindowsOneInstance(name);
        Assert.IsTrue(running.TryHold());
        using var entered = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        running.ListenForShowRequests(acknowledge =>
        {
            entered.Set();
            Thread.Sleep(300);
            finished.Set();
            acknowledge();
        });
        var secondThread = new Thread(() =>
        {
            using var second = new WindowsOneInstance(name);
            if (!second.TryHold())
            {
                second.SignalOrHold();
            }
        });
        secondThread.Start();
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

        running.Dispose();
        Assert.IsTrue(secondThread.Join(TimeSpan.FromSeconds(5)));

        Assert.IsTrue(finished.IsSet, "Dispose returned while the show request was still being handled");
    }

    [TestMethod]
    public void ALaunchDuringShutdownWaitsForTheMutexAndTakesOverOnceTheExitingInstanceDisposes()
    {
        var exiting = new WindowsOneInstance(name);
        Assert.IsTrue(exiting.TryHold());
        exiting.ListenForShowRequests(_ => Assert.Fail("no show request should be handled after StopShowing"));
        exiting.StopShowing();

        using var waitingStarted = new ManualResetEventSlim();
        var secondTookOver = false;
        var secondThread = new Thread(() =>
        {
            using var second = new WindowsOneInstance(name);
            Assert.IsFalse(second.TryHold());
            waitingStarted.Set();
            secondTookOver = second.SignalOrHold();
        });
        secondThread.Start();
        Assert.IsTrue(waitingStarted.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(250);
        Assert.IsTrue(secondThread.IsAlive, "second launch must wait until the exiting instance releases the mutex (G3, G33)");

        exiting.Dispose();
        Assert.IsTrue(secondThread.Join(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(secondTookOver, "waiting launch must take over once the exiting instance releases the mutex unanswered (G3)");
    }

    [TestMethod]
    public void TwoLaunchesWaitingDuringShutdownHandOffToTheWinner()
    {
        var exiting = new WindowsOneInstance(name);
        Assert.IsTrue(exiting.TryHold());
        exiting.StopShowing();

        using var winnerShown = new ManualResetEventSlim();
        using var loserExited = new ManualResetEventSlim();
        using var bothWaiting = new CountdownEvent(2);
        var winners = 0;
        var losers = 0;
        void RunLaunch()
        {
            using var launch = new WindowsOneInstance(name);
            Assert.IsFalse(launch.TryHold());
            bothWaiting.Signal();
            if (launch.SignalOrHold())
            {
                Interlocked.Increment(ref winners);
                launch.ListenForShowRequests(acknowledge =>
                {
                    acknowledge();
                    winnerShown.Set();
                });
                Assert.IsTrue(loserExited.Wait(TimeSpan.FromSeconds(5)));
            }
            else
            {
                Interlocked.Increment(ref losers);
                loserExited.Set();
            }
        }

        var t1 = new Thread(RunLaunch);
        var t2 = new Thread(RunLaunch);
        t1.Start();
        t2.Start();
        Assert.IsTrue(bothWaiting.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(150);

        exiting.Dispose();
        Assert.IsTrue(t1.Join(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(t2.Join(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(1, winners);
        Assert.AreEqual(1, losers);
        Assert.IsTrue(winnerShown.IsSet);
    }

    [TestMethod]
    public void AnInstanceKilledBeforeAnsweringLetsTheWaitingLaunchTakeOver()
    {
        using var killedHeld = new ManualResetEventSlim();
        using var releaseKilled = new ManualResetEventSlim();
        var killedThread = new Thread(() =>
        {
            var killed = new WindowsOneInstance(name);
            Assert.IsTrue(killed.TryHold());
            killedHeld.Set();
            releaseKilled.Wait(TimeSpan.FromSeconds(5));
            // Thread exits without calling ReleaseMutex/Dispose, abandoning the mutex as a killed process does.
        });
        killedThread.Start();
        Assert.IsTrue(killedHeld.Wait(TimeSpan.FromSeconds(5)));

        using var secondWaiting = new ManualResetEventSlim();
        var tookOver = false;
        var secondThread = new Thread(() =>
        {
            using var second = new WindowsOneInstance(name);
            Assert.IsFalse(second.TryHold());
            secondWaiting.Set();
            tookOver = second.SignalOrHold();
        });
        secondThread.Start();
        Assert.IsTrue(secondWaiting.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(150);

        releaseKilled.Set();
        Assert.IsTrue(killedThread.Join(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(secondThread.Join(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(tookOver);
    }

    [TestMethod]
    public void AfterTheRunningInstanceEndsANewLaunchHoldsTheInstance()
    {
        var first = new WindowsOneInstance(name);
        Assert.IsTrue(first.TryHold());
        first.Dispose();

        Assert.IsTrue(OnOtherThread(() =>
        {
            using var next = new WindowsOneInstance(name);
            return next.TryHold();
        }));
    }

    [TestMethod]
    public void AnInstanceKilledWhileHoldingLeavesItToTheNextLaunch()
    {
        // A thread that ends while holding stands in for a killed process: the mutex is abandoned.
        using var killed = new WindowsOneInstance(name);
        Assert.IsTrue(OnOtherThread(killed.TryHold));

        Assert.IsTrue(OnOtherThread(() =>
        {
            using var next = new WindowsOneInstance(name);
            return next.TryHold();
        }));
    }

    private static T OnOtherThread<T>(Func<T> work)
    {
        T result = default!;
        var thread = new Thread(() => result = work());
        thread.Start();
        thread.Join();
        return result;
    }
}
