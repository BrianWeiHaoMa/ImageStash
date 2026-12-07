namespace ImageStash.Windows.Seams;

public static partial class WindowsCaret
{
    internal const int MaxAccessibilityWorkers = 2;
    private static readonly CaretPool SharedPool = new(MaxAccessibilityWorkers);

    internal sealed record AccessibilityContext(nint Root, uint Process, IReadOnlyList<nint> FocusedCandidates, uint FocusedProcess);

    internal readonly record struct Step1Result(CaretFound? Found, AccessibilityContext? Accessibility);

    /// <summary>
    /// Runs Step 1 under <c>PerMonitorAwareV2</c> (restoring the caller's DPI context in <c>finally</c>) before
    /// acquiring one of at most <paramref name="maxWorkers"/> MTA worker slots held until the worker thread exits.
    /// </summary>
    internal sealed class CaretPool(int maxWorkers)
    {
        private readonly SemaphoreSlim slots = new(maxWorkers, maxWorkers);
        private int liveWorkers;

        internal int LiveWorkers => Volatile.Read(ref liveWorkers);

        public async Task<CaretFound?> Find(
            nint window,
            TimeSpan bound,
            Func<nint, Step1Result> step1,
            Func<AccessibilityContext, TimeSpan, CaretFound?> accessibility,
            Func<nint, nint>? setThreadDpiAwarenessContext = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var setDpi = setThreadDpiAwarenessContext ?? SetThreadDpiAwarenessContext;
            Step1Result first;
            // Every rectangle in physical pixels, whatever awareness the process itself declared (E1).
            var previousDpi = setDpi(PerMonitorAwareV2);
            try
            {
                first = step1(window);
            }
            finally
            {
                if (previousDpi != 0)
                {
                    setDpi(previousDpi);
                }
            }

            if (first.Found is { } found)
            {
                return found;
            }

            if (first.Accessibility is not { } context)
            {
                return null;
            }

            var remaining = bound - clock.Elapsed;
            if (remaining <= TimeSpan.Zero || !slots.Wait(0))
            {
                return null;
            }

            var answer = new TaskCompletionSource<CaretFound?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref liveWorkers);
            try
            {
                var lookup = new Thread(() =>
                {
                    try
                    {
                        SetThreadDpiAwarenessContext(PerMonitorAwareV2);
                        answer.TrySetResult(accessibility(context, remaining));
                    }
                    catch (Exception)
                    {
                        answer.TrySetResult(null);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref liveWorkers);
                        slots.Release();
                    }
                })
                { IsBackground = true, Name = "Caret lookup" };
                lookup.SetApartmentState(ApartmentState.MTA);
                lookup.Start();
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref liveWorkers);
                slots.Release();
                return null;
            }

            remaining = bound - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return answer.Task.IsCompletedSuccessfully ? answer.Task.Result : null;
            }

            try
            {
                return await answer.Task.WaitAsync(remaining);
            }
            catch (TimeoutException)
            {
                // Slot stays held by the running MTA worker until it exits its own finally block.
                return null;
            }
        }
    }
}
