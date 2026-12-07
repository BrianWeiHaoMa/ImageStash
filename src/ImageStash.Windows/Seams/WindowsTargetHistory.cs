using System.Runtime.InteropServices;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

/// <summary>
/// Opaque identity stamp for a <see cref="PasteTarget"/> on Windows: process ID, thread ID, and process creation
/// timestamp so a recycled HWND owned by a new window or process is rejected by <see cref="WindowsTarget.Confirm"/> and
/// <see cref="WindowsTarget.ActivateAndPaste"/> (G8, E6, N3, R6).
/// </summary>
internal sealed record TargetIdentity(uint ProcessId, uint ThreadId, long? ProcessStartTime);

public sealed partial class WindowsTarget
{
    // More reports than one activation, the shell's task switcher it came through (three reports seen for one Alt+Tab)
    // and the windows of ImageStash's own around it make.
    private const int Remembered = 16;

    /// <summary>Optional native hooks for deterministic seam tests.</summary>
    internal sealed record TargetProbes
    {
        public Func<nint>? GetForegroundWindow { get; init; }
        public Func<nint, bool>? IsWindow { get; init; }
        public Func<nint, bool>? IsIconic { get; init; }
        public Func<nint, bool>? SetForegroundWindow { get; init; }
        public Func<nint, int, bool>? ShowWindowAsync { get; init; }
        public Func<int, bool>? IsKeyDown { get; init; }
        public Func<int, uint>? SendPasteCount { get; init; }
        public Func<nint, ForegroundReading?>? ReadWindow { get; init; }
        public Func<nint, TargetIdentity?>? IdentityOf { get; init; }
        public Func<bool>? CaughtUp { get; init; }
        public Func<int>? TickCount { get; init; }
        public AppNameCache? AppNames { get; init; }
        public Func<nint, string?>? ImagePathOf { get; init; }
        public TimeSpan? DisposeJoinBound { get; init; }
    }

    private readonly record struct ReportEntry(long Sequence, int Time, nint Window, ForegroundReading? Reading);

    // The latest reports, oldest first, each stamped with a monotonic sequence number and WinEvent timestamp, read as
    // it came (null for the shell's task switcher); touched under lock (reported).
    private readonly List<ReportEntry> reported = [];
    private long nextSequence;
    // Unresolved HoldBeforeMine occurrences waiting for their specific activation report to arrive and settle.
    private readonly List<WeakReference<HeldOccurrence>> pendingHeld = [];
    // When LastBeforeMine or HoldBeforeMine last answered, on the hook's GetTickCount clock, and whether it has.
    private int lastAnswered;
    private volatile bool answered;

    /// <summary>
    /// While another window is in front, that window under G8's rule; while one of ImageStash's is, the window reported
    /// in front just before this activation of it, passing over the shell's task switcher, and none when that one too
    /// was ImageStash's own, a notification or a dialog included (G8). Anchored to <c>now</c>'s activation occurrence at
    /// the moment of the call so an app arriving after <c>now</c> during <see cref="CaughtUp"/> (including a second
    /// activation of <c>now</c> after that app) is never returned, and an older report of <c>now</c> is never bound
    /// while the current activation's report is still queued.
    /// </summary>
    public PasteTarget? LastBeforeMine()
    {
        var captureTime = Answering();
        var now = getForegroundWindow();
        var current = readWindow(now);
        if (current is { IsMine: false } other)
        {
            return other.Target;
        }

        if (!caughtUpCheck())
        {
            return null;
        }

        lock (reported)
        {
            if (current is null)
            {
                var tail = PassingOver(reported.Count - 1);
                return tail < 0 ? null : reported[tail].Reading!.Value.Target;
            }

            return TryResolveAnchoredLocked(now, captureTime, out var resolved) ? resolved : null;
        }
    }

    /// <summary>
    /// The window in front now, held to its specific activation occurrence: while it is one of ImageStash's, answers
    /// and caches the resolved <see cref="PasteTarget"/> (<c>null</c> included) once that occurrence is observed, so
    /// neither subsequent reactivations of the same HWND nor ring-buffer eviction can change it; while the hook is still
    /// behind, answers <c>null</c> until the occurrence settles and then caches it.
    /// </summary>
    public HeldBefore HoldBeforeMine()
    {
        var held = getForegroundWindow();
        if (readWindow(held) is not { IsMine: true })
        {
            var answer = LastBeforeMine();
            return new HeldBefore(() => answer);
        }

        var occurrence = new HeldOccurrence(this, held);
        occurrence.Capture();
        return new HeldBefore(occurrence.Read);
    }

    /// <summary>
    /// Resolves the target before <paramref name="mine"/>'s activation at <paramref name="captureTime"/> under
    /// <c>lock (reported)</c>. Returns false when <paramref name="mine"/>'s current activation report has not arrived
    /// yet (even if an older report of <paramref name="mine"/> sits earlier in <see cref="reported"/>).
    /// </summary>
    private bool TryResolveAnchoredLocked(nint mine, int captureTime, out PasteTarget? target)
    {
        // Locate the latest non-switcher report at or before captureTime first so an activation of another app B (and
        // even a later reactivation B -> mine) arriving during CaughtUp cannot replace the sampled occurrence.
        var atOrBefore = LatestNonSwitcherAtOrBeforeLocked(captureTime);
        if (atOrBefore >= 0 && reported[atOrBefore].Window == mine)
        {
            target = ReportedBefore(atOrBefore, mine);
            return true;
        }

        var tail = PassingOver(reported.Count - 1);
        // If mine is still the live foreground window while the latest non-switcher report at or before captureTime is
        // another window (or none) and no newer report has moved focus away, mine's current activation report has not
        // reached the hook yet: do not bind an older [A, mine] entry.
        if (getForegroundWindow() == mine && (tail < 0 || reported[tail].Window != mine))
        {
            target = null;
            return false;
        }

        // Focus already moved on after mine (e.g. [A, mine, B] or [A, mine, B, mine]): prefer mine's latest report at or
        // before captureTime; if none exists, locate mine's latest report in the buffer.
        var at = FindWindowBackwardLocked(atOrBefore >= 0 ? atOrBefore : tail, mine);
        if (at < 0 && atOrBefore < tail)
        {
            at = FindWindowBackwardLocked(tail, mine);
        }

        if (at < 0)
        {
            target = null;
            return false;
        }

        target = ReportedBefore(at, mine);
        return true;
    }

    private int LatestNonSwitcherAtOrBeforeLocked(int captureTime)
    {
        var at = reported.Count - 1;
        while (at >= 0 && (reported[at].Reading is null || unchecked(reported[at].Time - captureTime) > 0))
        {
            at--;
        }

        return at;
    }

    private int FindWindowBackwardLocked(int start, nint window)
    {
        var at = start;
        while (at >= 0 && (reported[at].Window != window || reported[at].Reading is null))
        {
            at--;
        }

        return at;
    }

    // An answer about the window before ImageStash's is being made now: a report of an earlier change heard after it is late.
    private int Answering()
    {
        var now = tickCount();
        Volatile.Write(ref lastAnswered, now);
        answered = true;
        return now;
    }

    // The target of the report before window's reports that end at at, passing over the shell's task switcher; none
    // when there is none. Called under the lock.
    private PasteTarget? ReportedBefore(int at, nint window)
    {
        while (at >= 0 && reported[at].Window == window)
        {
            at--;
        }

        at = PassingOver(at);
        return at < 0 ? null : reported[at].Reading!.Value.Target;
    }

    // The index of the latest report up to at that is not of the shell's task switcher, or -1; called under the lock.
    private int PassingOver(int at)
    {
        while (at >= 0 && reported[at].Reading is null)
        {
            at--;
        }

        return at;
    }

    internal void Report(nint window, int time)
    {
        // Every report of the switcher is kept, however late, since the hook can report late (the staging window seen 31
        // to 78 ms late, or after the switch is over while the hook's thread is busy); left out, a switch cancelled back to
        // ImageStash's own window would leave the app before it as the target (G8). The one the shell makes again after
        // the window switched to (observed on build 26300 a millisecond after a held Alt+Tab ended) is passed over by
        // LastBeforeMine.
        var reading = readWindow(window);
        lock (reported)
        {
            var seq = ++nextSequence;
            reported.Add(new ReportEntry(seq, time, window, reading));
            if (reported.Count > Remembered)
            {
                reported.RemoveAt(0);
            }

            if (reading is not null && pendingHeld.Count > 0)
            {
                for (var i = pendingHeld.Count - 1; i >= 0; i--)
                {
                    if (!pendingHeld[i].TryGetTarget(out var occurrence))
                    {
                        pendingHeld.RemoveAt(i);
                    }
                    else if (occurrence.OnReportLocked(seq, time, window, reported.Count - 1))
                    {
                        pendingHeld.RemoveAt(i);
                    }
                }
            }
        }

        // A change that came before LastBeforeMine's latest answer, heard only now: that answer may have missed it.
        if (answered && unchecked(time - Volatile.Read(ref lastAnswered)) <= 0)
        {
            ReportedLate?.Invoke();
        }
    }

    private sealed class HeldOccurrence(WindowsTarget owner, nint mine)
    {
        private bool resolved;
        private PasteTarget? cached;
        private bool hasCandidate;
        private PasteTarget? candidate;
        private int captureTime;
        private long minSequence;
        private bool seedFromHistory;

        public void Capture()
        {
            captureTime = owner.Answering();
            var caught = owner.caughtUpCheck();
            lock (owner.reported)
            {
                if (caught && owner.TryResolveAnchoredLocked(mine, captureTime, out var found))
                {
                    cached = found;
                    resolved = true;
                    return;
                }

                // When CaughtUp() timed out, mine's activation may ALREADY be in the ring buffer (if the hook stalled
                // right after recording it), or one or more newer [A, mine, B, mine] reports may still be queued. Seed
                // the candidate from the latest report at or before captureTime when CaughtUp() timed out, and wait
                // until CaughtUp() succeeds or a report past captureTime arrives before finalizing.
                seedFromHistory = !caught;
                if (seedFromHistory)
                {
                    var existing = owner.FindWindowBackwardLocked(owner.LatestNonSwitcherAtOrBeforeLocked(captureTime), mine);
                    if (existing >= 0)
                    {
                        hasCandidate = true;
                        candidate = owner.ReportedBefore(existing, mine);
                    }
                }

                minSequence = owner.nextSequence;
                owner.pendingHeld.Add(new WeakReference<HeldOccurrence>(this));
            }
        }

        public bool OnReportLocked(long sequence, int time, nint window, int index)
        {
            if (resolved)
            {
                return true;
            }

            if (sequence <= minSequence)
            {
                return false;
            }

            var pastCapture = unchecked(time - captureTime) > 0;
            if (!pastCapture)
            {
                // Still draining events from at or before captureTime: each matching report of mine supersedes an
                // earlier queued activation of mine so [A, N, B, N] keeps B rather than A.
                if (window == mine)
                {
                    hasCandidate = true;
                    candidate = owner.ReportedBefore(index, mine);
                }

                return false;
            }

            // First event strictly after captureTime: every queued event up to captureTime has now been delivered.
            if (hasCandidate)
            {
                cached = candidate;
                resolved = true;
                return true;
            }

            // If mine's report was slightly stamped after captureTime (clock granularity) and no earlier candidate was
            // observed, latch this first matching report of mine.
            if (window == mine)
            {
                cached = owner.ReportedBefore(index, mine);
                resolved = true;
                return true;
            }

            return false;
        }

        public PasteTarget? Read()
        {
            lock (owner.reported)
            {
                if (resolved)
                {
                    return cached;
                }
            }

            owner.Answering();
            var caught = owner.caughtUpCheck();
            lock (owner.reported)
            {
                if (resolved)
                {
                    return cached;
                }

                if (!caught)
                {
                    return null;
                }

                if (hasCandidate)
                {
                    cached = candidate;
                    resolved = true;
                    return cached;
                }

                if (owner.TryResolveAnchoredLocked(mine, captureTime, out var found))
                {
                    cached = found;
                    resolved = true;
                    return cached;
                }

                return null;
            }
        }
    }

    private bool MatchesIdentity(PasteTarget target)
    {
        if (target.Identity is null)
        {
            // Plain unstamped PasteTarget(handle, appName) callers stay compatible.
            return true;
        }

        return target.Identity is TargetIdentity expected && identityOf(target.Handle) == expected;
    }

    internal static TargetIdentity? ReadIdentity(nint window)
    {
        if (window == 0)
        {
            return null;
        }

        var thread = GetWindowThreadProcessId(window, out var process);
        return thread == 0 || process == 0 ? null : new TargetIdentity(process, thread, ProcessStartTimeOf(process));
    }

    private static long? ProcessStartTimeOf(uint process)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, process);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            return GetProcessTimes(handle, out var created, out _, out _, out _) ? created : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(nint process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);
}
