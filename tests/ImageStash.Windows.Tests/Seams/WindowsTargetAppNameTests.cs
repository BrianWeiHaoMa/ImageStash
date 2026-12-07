using System.Diagnostics;
using ImageStash.Seams;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Cached, deduplicated, bounded-concurrency off-thread executable app-name resolution, seeded <c>Loop</c> startup,
/// and bounded <see cref="WindowsTarget.Dispose"/> join (G1, G3, G8, G35).
/// </summary>
[TestClass]
public sealed class WindowsTargetAppNameTests
{
    [TestMethod]
    public async Task FastLocalExecutableReturnsFileDescriptionSynchronouslyCachesResultAndRefreshesOnlyOnTimestampChange()
    {
        var nowMs = 1_000L;
        var timestamp = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var description = "Chat App";
        var timestampCalls = 0;
        var descriptionCalls = 0;

        var cache = new WindowsTarget.AppNameCache(
            readLastWriteTimeUtc: _ =>
            {
                Interlocked.Increment(ref timestampCalls);
                return timestamp;
            },
            readFileDescription: _ =>
            {
                Interlocked.Increment(ref descriptionCalls);
                return description;
            },
            syncWaitBudget: TimeSpan.FromSeconds(2),
            refreshInterval: TimeSpan.FromSeconds(10),
            tickCount64: () => Volatile.Read(ref nowMs));

        const string path = @"C:\Apps\chat.exe";
        Assert.AreEqual("Chat App", cache.Resolve(path), "first call resolves FileDescription synchronously");
        Assert.AreEqual(1, Volatile.Read(ref timestampCalls));
        Assert.AreEqual(1, Volatile.Read(ref descriptionCalls));

        // Within refreshInterval: zero disk I/O.
        Assert.AreEqual("Chat App", cache.Resolve(path));
        Assert.AreEqual(1, Volatile.Read(ref timestampCalls));
        Assert.AreEqual(1, Volatile.Read(ref descriptionCalls));

        // Past refreshInterval with unchanged timestamp: checks timestamp in background, skips FileVersionInfo.
        Volatile.Write(ref nowMs, 20_000L);
        Assert.AreEqual("Chat App", cache.Resolve(path));
        await Eventually(() => Volatile.Read(ref timestampCalls) == 2 && cache.LiveReaders == 0);
        Assert.AreEqual(1, Volatile.Read(ref descriptionCalls), "unchanged timestamp skips FileVersionInfo");

        // Past refreshInterval with updated timestamp: refreshes FileDescription in background.
        timestamp = timestamp.AddMinutes(5);
        description = "Chat App v2";
        Volatile.Write(ref nowMs, 40_000L);
        Assert.AreEqual("Chat App", cache.Resolve(path), "warm hit returns cached value without blocking");
        await Eventually(() => Volatile.Read(ref descriptionCalls) == 2 && cache.LiveReaders == 0);
        Assert.AreEqual("Chat App v2", cache.Resolve(path), "updated FileDescription is served after background refresh");

        // Transient FileVersionInfo I/O failure does not permanently poison the cache once the lock clears.
        var failVersionRead = true;
        var transientCache = new WindowsTarget.AppNameCache(
            readLastWriteTimeUtc: _ => timestamp,
            readFileDescription: _ => failVersionRead ? throw new IOException("held by scanner") : "Recovered App",
            syncWaitBudget: TimeSpan.FromSeconds(2),
            refreshInterval: TimeSpan.FromSeconds(10),
            tickCount64: () => Volatile.Read(ref nowMs));
        Assert.AreEqual("scanner", transientCache.Resolve(@"C:\Apps\scanner.exe"), "transient read error falls back to filename stem");
        failVersionRead = false;
        Volatile.Write(ref nowMs, 60_000L);
        Assert.AreEqual("scanner", transientCache.Resolve(@"C:\Apps\scanner.exe"));
        await Eventually(() => transientCache.LiveReaders == 0);
        Assert.AreEqual("Recovered App", transientCache.Resolve(@"C:\Apps\scanner.exe"), "refresh retries version read when prior read failed despite unchanged timestamp");

        // Real local Windows executable resolves synchronously on first call.
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var realCache = new WindowsTarget.AppNameCache();
        Assert.AreEqual("Windows Explorer", realCache.Resolve(explorer));
    }

    [TestMethod]
    public async Task StalledMetadataAndVersionIoFallsBackToFilenameStemAndCapsConcurrentReaders()
    {
        using var releaseStall = new ManualResetEventSlim(false);
        using var fourEntered = new CountdownEvent(4);
        var entered = 0;
        var peakLive = 0;
        var gate = new object();

        WindowsTarget.AppNameCache? cache = null;
        cache = new WindowsTarget.AppNameCache(
            readLastWriteTimeUtc: _ =>
            {
                var count = Interlocked.Increment(ref entered);
                lock (gate)
                {
                    peakLive = Math.Max(peakLive, cache!.LiveReaders);
                }

                if (count <= 4)
                {
                    fourEntered.Signal();
                }

                releaseStall.Wait(TimeSpan.FromSeconds(10));
                return new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            },
            readFileDescription: path => $"Resolved {Path.GetFileNameWithoutExtension(path)}",
            syncWaitBudget: TimeSpan.FromMilliseconds(40),
            maxConcurrentReads: 4);

        try
        {
            // Cold stalled call falls back to filename stem within ~40 ms.
            var clock = Stopwatch.StartNew();
            var first = cache.Resolve(@"\\nas\share\SlowTool.exe");
            Assert.AreEqual("SlowTool", first);
            Assert.IsLessThan(300, clock.ElapsedMilliseconds, "stalled path falls back within milliseconds");

            // Repeated call on the same stalled path is deduplicated and returns immediately.
            clock.Restart();
            Assert.AreEqual("SlowTool", cache.Resolve(@"\\nas\share\SlowTool.exe"));
            Assert.IsLessThan(50, clock.ElapsedMilliseconds, "deduplicated in-flight path returns without waiting again");
            Assert.AreEqual(1, Volatile.Read(ref entered), "duplicate call did not start a second reader");

            // 9 more distinct slow paths cap total live readers to <= 4.
            for (var i = 1; i <= 9; i++)
            {
                var name = cache.Resolve($@"\\nas\share\SlowTool{i}.exe");
                Assert.AreEqual($"SlowTool{i}", name);
            }

            Assert.IsTrue(fourEntered.Wait(TimeSpan.FromSeconds(2)), "four concurrent readers started");
            Assert.AreEqual(4, Volatile.Read(ref entered), "at most 4 concurrent readers across 10 distinct slow paths");
            Assert.IsLessThanOrEqualTo(4, peakLive);
            Assert.AreEqual(4, cache.LiveReaders);
        }
        finally
        {
            releaseStall.Set();
        }

        await Eventually(() => cache.LiveReaders == 0);
        Assert.AreEqual("Resolved SlowTool", cache.Resolve(@"\\nas\share\SlowTool.exe"), "completed background read populates cache");
    }

    [TestMethod]
    public void LoopStartupSeedsInitialForegroundHistoryBeforeReadySetAndCompletesQuicklyWhenIoStalls()
    {
        const nint appWindow = 0x5100;
        const nint ownWindow = 0x5200;
        using var releaseStall = new ManualResetEventSlim(false);
        var clock = Stopwatch.StartNew();

        var slowCache = new WindowsTarget.AppNameCache(
            readLastWriteTimeUtc: _ =>
            {
                releaseStall.Wait(TimeSpan.FromSeconds(10));
                return null;
            },
            readFileDescription: _ => "Slow Remote App",
            syncWaitBudget: TimeSpan.FromMilliseconds(40));

        var foreground = appWindow;
        var probes = new WindowsTarget.TargetProbes
        {
            GetForegroundWindow = () => foreground,
            ReadWindow = hwnd => hwnd switch
            {
                appWindow => new ForegroundReading(false, new PasteTarget(appWindow, slowCache.Resolve(@"\\nas\share\RemoteChat.exe"))),
                ownWindow => new ForegroundReading(true, null),
                _ => new ForegroundReading(false, null),
            },
            CaughtUp = () => true,
            TickCount = () => 1000,
        };

        try
        {
            using var target = new WindowsTarget(_ => 0x2000, probes, startHook: true);
            var startupMs = clock.ElapsedMilliseconds;
            Assert.IsLessThan(500, startupMs, "Loop startup completed within milliseconds despite stalled I/O");

            // Initial foreground window was already seeded before ready.Set(), so moving to ownWindow finds it immediately.
            foreground = ownWindow;
            target.Report(ownWindow, 1001);
            var beforeMine = target.LastBeforeMine();
            Assert.AreEqual(new PasteTarget(appWindow, "RemoteChat"), beforeMine, "Loop seeded initial foreground history before ready.Set()");
        }
        finally
        {
            releaseStall.Set();
        }
    }

    [TestMethod]
    public void DisposeReturnsWithinItsBoundWhenHookThreadIsStalled()
    {
        var probes = new WindowsTarget.TargetProbes
        {
            GetForegroundWindow = () => 0,
            ReadWindow = _ => new ForegroundReading(false, null),
            DisposeJoinBound = TimeSpan.FromMilliseconds(100),
        };

        var target = new WindowsTarget(_ => 0x2000, probes, startHook: true);
        using (HeldThread.Suspended(target.HookThread))
        {
            var clock = Stopwatch.StartNew();
            target.Dispose();
            Assert.IsLessThan(600, clock.ElapsedMilliseconds, "Dispose returns within its bounded thread.Join");
        }
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.IsLessThan(5000, clock.ElapsedMilliseconds, "condition did not come true");
            await Task.Delay(10);
        }
    }
}
