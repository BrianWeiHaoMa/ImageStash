using System.Diagnostics;

namespace ImageStash.Windows.Seams;

public sealed partial class WindowsTarget
{
    private static readonly AppNameCache SharedAppNames = new();

    /// <summary>The app's name for <paramref name="window"/> (What crosses every boundary).</summary>
    internal static string AppNameOf(nint window) => AppNameOf(window, SharedAppNames, ResolveWindowImagePath);

    internal static string AppNameOf(nint window, AppNameCache cache, Func<nint, string?> imagePathOf)
    {
        var path = imagePathOf(window);
        return path is null ? UnnamedApp : cache.Resolve(path);
    }

    private static string? ResolveWindowImagePath(nint window)
    {
        GetWindowThreadProcessId(window, out var process);
        var path = HostedAppWindow.ImagePath(process);
        if (HostedAppWindow.IsFrameHostPath(path))
        {
            path = HostedAppWindow.FindInFrame(window, process) is { } hosted ? HostedAppWindow.ImagePath(hosted.ProcessId) : null;
        }

        return path;
    }

    /// <summary>
    /// Cached, deduplicated, bounded-concurrency off-thread executable app-name resolver. Runs both
    /// <c>LastWriteTimeUtc</c> and <c>FileVersionInfo</c> off the hook and shortcut threads with a short synchronous
    /// wait budget so responsive local executables return <c>FileDescription</c> on the first call while slow SMB/AV
    /// paths fall back to the filename stem within milliseconds without piling up unbounded background reads (G1, G8).
    /// </summary>
    internal sealed class AppNameCache
    {
        internal const int DefaultMaxConcurrentReads = 4;
        private const int MaxCacheEntries = 512;
        internal static readonly TimeSpan DefaultSyncWaitBudget = TimeSpan.FromMilliseconds(75);
        internal static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(30);

        private readonly record struct CacheEntry(string Name, DateTime? LastWriteTimeUtc, long CheckedTickMs);
        private readonly record struct InFlightRead(Task<string> Task, long StartedTickMs);

        private readonly Func<string, DateTime?> readLastWriteTimeUtc;
        private readonly Func<string, string?> readFileDescription;
        private readonly TimeSpan syncWaitBudget;
        private readonly TimeSpan refreshInterval;
        private readonly Func<long> tickCount64;
        private readonly SemaphoreSlim readerSlots;
        private readonly object gate = new();
        private readonly Dictionary<string, CacheEntry> cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, InFlightRead> inFlight = new(StringComparer.OrdinalIgnoreCase);
        private int liveReaders;

        public AppNameCache(
            Func<string, DateTime?>? readLastWriteTimeUtc = null,
            Func<string, string?>? readFileDescription = null,
            TimeSpan? syncWaitBudget = null,
            TimeSpan? refreshInterval = null,
            int maxConcurrentReads = DefaultMaxConcurrentReads,
            Func<long>? tickCount64 = null)
        {
            this.readLastWriteTimeUtc = readLastWriteTimeUtc ?? DefaultReadLastWriteTimeUtc;
            this.readFileDescription = readFileDescription ?? DefaultReadFileDescription;
            this.syncWaitBudget = syncWaitBudget ?? DefaultSyncWaitBudget;
            this.refreshInterval = refreshInterval ?? DefaultRefreshInterval;
            this.tickCount64 = tickCount64 ?? (() => Environment.TickCount64);
            readerSlots = new SemaphoreSlim(maxConcurrentReads, maxConcurrentReads);
        }

        internal int LiveReaders => Volatile.Read(ref liveReaders);

        public string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return UnnamedApp;
            }

            InFlightRead read;
            lock (gate)
            {
                if (cache.TryGetValue(path, out var entry))
                {
                    if ((refreshInterval <= TimeSpan.Zero || tickCount64() - entry.CheckedTickMs >= refreshInterval.TotalMilliseconds)
                        && !inFlight.ContainsKey(path)
                        && readerSlots.Wait(0))
                    {
                        StartReadLocked(path, () => RunRefresh(path, entry), entry.Name);
                    }

                    return entry.Name;
                }

                if (!inFlight.TryGetValue(path, out read))
                {
                    if (!readerSlots.Wait(0))
                    {
                        return FallbackName(path);
                    }

                    read = StartReadLocked(path, () => RunColdRead(path), FallbackName(path));
                }
            }

            if (read.Task.IsCompletedSuccessfully)
            {
                return read.Task.Result;
            }

            var elapsedMs = Math.Max(0, tickCount64() - read.StartedTickMs);
            var remaining = syncWaitBudget - TimeSpan.FromMilliseconds(elapsedMs);
            if (remaining > TimeSpan.Zero)
            {
                try
                {
                    if (read.Task.Wait(remaining))
                    {
                        return read.Task.Result;
                    }
                }
                catch (AggregateException)
                {
                    return FallbackName(path);
                }
            }

            return FallbackName(path);
        }

        private InFlightRead StartReadLocked(string path, Func<string> work, string launchFailureFallback)
        {
            var started = tickCount64();
            Interlocked.Increment(ref liveReaders);
            Task<string> task;
            try
            {
                task = Task.Run(() =>
                {
                    try
                    {
                        return work();
                    }
                    catch (Exception)
                    {
                        return launchFailureFallback;
                    }
                    finally
                    {
                        lock (gate)
                        {
                            inFlight.Remove(path);
                        }

                        Interlocked.Decrement(ref liveReaders);
                        readerSlots.Release();
                    }
                });
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref liveReaders);
                readerSlots.Release();
                return new InFlightRead(Task.FromResult(launchFailureFallback), started);
            }

            var read = new InFlightRead(task, started);
            inFlight[path] = read;
            return read;
        }

        private string RunColdRead(string path)
        {
            var timestamp = SafeReadTimestamp(path);
            var readSucceeded = TryReadDescription(path, out var resolved);
            lock (gate)
            {
                // On a transient version-resource I/O failure, omit the timestamp so the next refresh retries it.
                StoreLocked(path, new CacheEntry(resolved, readSucceeded ? timestamp : null, tickCount64()));
            }

            return resolved;
        }

        private string RunRefresh(string path, CacheEntry existing)
        {
            var timestamp = SafeReadTimestamp(path);
            string name;
            DateTime? storedTimestamp;
            if (timestamp.HasValue && timestamp == existing.LastWriteTimeUtc)
            {
                name = existing.Name;
                storedTimestamp = timestamp;
            }
            else
            {
                var readSucceeded = TryReadDescription(path, out name);
                storedTimestamp = readSucceeded ? timestamp : null;
            }

            lock (gate)
            {
                StoreLocked(path, new CacheEntry(name, storedTimestamp, tickCount64()));
            }

            return name;
        }

        private void StoreLocked(string path, CacheEntry entry)
        {
            if (cache.Count >= MaxCacheEntries && !cache.ContainsKey(path))
            {
                cache.Clear();
            }

            cache[path] = entry;
        }

        private DateTime? SafeReadTimestamp(string path)
        {
            try
            {
                return readLastWriteTimeUtc(path);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private bool TryReadDescription(string path, out string name)
        {
            try
            {
                if (readFileDescription(path) is { } description && !string.IsNullOrWhiteSpace(description))
                {
                    name = description.Trim();
                    return true;
                }

                name = FallbackName(path);
                return true;
            }
            catch (Exception error) when (error is FileNotFoundException or IOException or UnauthorizedAccessException)
            {
                // An executable whose version resource cannot be read is named by its file.
                name = FallbackName(path);
                return false;
            }
        }

        internal static string FallbackName(string path)
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            return string.IsNullOrWhiteSpace(stem) ? UnnamedApp : stem;
        }

        private static DateTime? DefaultReadLastWriteTimeUtc(string path) =>
            File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;

        private static string? DefaultReadFileDescription(string path) =>
            FileVersionInfo.GetVersionInfo(path).FileDescription;
    }
}
