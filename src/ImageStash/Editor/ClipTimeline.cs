using ImageStash.Media;

namespace ImageStash.Editor;

/// <summary>One frame on the clip's timeline: its own duration as the decoder gives it, and its start, the sum of the durations before it (G22).</summary>
public readonly record struct FrameTime(int DurationMs, long StartMs);

/// <summary>
/// An animated original's timeline as the filmstrip shows it (G22, R7, R8, G35): every frame read once, in order, on a
/// pool thread, through a decoder of its own opened for the pass and closed after it. Every frame's duration and start
/// are kept, while baseline thumbnails are capped to <see cref="MaxThumbnails"/> evenly sampled slots at most
/// <see cref="Bound"/> on their longer edge, and a bounded on-demand cache of at most <see cref="MaxVisibleThumbnails"/>
/// distinct visible-cell frames sharpens visible cells so alternating long clips surface distinct frames while retained
/// pixel buffers stay strictly bounded. At most one decoder is open at a time.
/// </summary>
internal sealed class ClipTimeline : IDisposable
{
    /// <summary>The most a thumbnail's longer edge takes (L2): sharp in the filmstrip's cells at the display scalings in use.</summary>
    public const int ThumbnailBound = 96;

    /// <summary>Fixed visual slot budget for baseline evenly sampled thumbnails (R7), regardless of clip length.</summary>
    public const int MaxThumbnails = 256;

    /// <summary>Fixed visual budget for distinct visible-cell thumbnails on top of the baseline (G22, R7).</summary>
    public const int MaxVisibleThumbnails = 1024;

    /// <summary>Hard peak bound on total retained thumbnails held by a timeline (baseline + visible, R7).</summary>
    public const int MaxRetainedThumbnails = MaxThumbnails + MaxVisibleThumbnails;

    private const int Batch = 16;

    private readonly object gate = new();
    private readonly List<MediaFrame> thumbnails = [];
    private readonly List<int> baselineFrames = [];
    private readonly Dictionary<int, MediaFrame> baselineByFrame = [];
    private readonly Dictionary<int, MediaFrame> visible = [];
    private readonly List<FrameTime> times = [];
    private readonly CancellationTokenSource ended = new();
    private readonly TimeSpan heldFileRetry;
    private readonly Action changed;
    private readonly Action<int, Failure> failed;
    private readonly Action<Failure>? visibleFailed;
    private string currentPath;
    private byte[] currentSha256;
    private string currentName;
    private int[] visibleSortedKeys = [];
    private int[] requestedVisible = [];
    private HashSet<int> requestedSet = [];
    private CancellationTokenSource? visibleCts;
    private long visibleGeneration;
    private bool visiblePending;
    private bool visibleNeedsRetry;
    private bool retargeting;
    private int readableFrames;
    private int peakRetainedCount;
    private Task running = Task.CompletedTask;
    private Task visibleTask = Task.CompletedTask;
    private bool complete;
    private bool baselineFailed;

    private ClipTimeline(
        string path,
        byte[] originalSha256,
        string name,
        TimeSpan heldFileRetry,
        Action changed,
        Action<int, Failure> failed,
        Action<Failure>? visibleFailed)
    {
        currentPath = path;
        currentSha256 = originalSha256;
        currentName = name;
        this.heldFileRetry = heldFileRetry;
        this.changed = changed;
        this.failed = failed;
        this.visibleFailed = visibleFailed;
    }

    public IReadOnlyList<MediaFrame> Thumbnails { get { lock (gate) return thumbnails.ToArray(); } }

    public IReadOnlyList<FrameTime> Times { get { lock (gate) return times.ToArray(); } }

    public bool Complete { get { lock (gate) return complete; } }

    public bool Failed { get { lock (gate) return baselineFailed; } }

    public bool VisibleComplete { get { lock (gate) return complete && !visiblePending; } }

    public int RetainedCount { get { lock (gate) return thumbnails.Count + visible.Count; } }

    public int PeakRetainedCount { get { lock (gate) return peakRetainedCount; } }

    public int[] RequestedVisible { get { lock (gate) return [.. requestedVisible]; } }

    public static ClipTimeline Read(
        string path,
        byte[] originalSha256,
        string name,
        TimeSpan heldFileRetry,
        Action changed,
        Action<int, Failure> failed,
        Action<Failure>? visibleFailed = null)
    {
        var timeline = new ClipTimeline(path, originalSha256, name, heldFileRetry, changed, failed, visibleFailed);
        timeline.running = Task.Run(timeline.Run);
        return timeline;
    }

    public static int SlotFor(int frameIndex, int totalFrames)
    {
        if (totalFrames <= 0 || frameIndex <= 0)
        {
            return 0;
        }

        return totalFrames <= MaxThumbnails
            ? Math.Min(frameIndex, totalFrames - 1)
            : (int)Math.Min(MaxThumbnails - 1, (long)frameIndex * MaxThumbnails / totalFrames);
    }

    public static int Bound(int longer) => longer > ThumbnailBound ? ThumbnailBound : Math.Max(1, (longer + 1) / 2);

    public MediaFrame? ThumbnailFor(int frameIndex)
    {
        if (frameIndex < 0)
        {
            return null;
        }

        lock (gate)
        {
            if (thumbnails.Count == 0 || (!complete && frameIndex >= times.Count))
            {
                return null;
            }

            if (baselineByFrame.TryGetValue(frameIndex, out var baseline))
            {
                return baseline;
            }

            if (visible.TryGetValue(frameIndex, out var exact))
            {
                return exact;
            }

            var bestFrame = FilmstripCells.NearestFrame(baselineFrames, frameIndex);
            var bestDistance = Math.Abs(bestFrame - frameIndex);
            var best = baselineByFrame[bestFrame];
            if (visibleSortedKeys.Length > 0)
            {
                var visFrame = FilmstripCells.NearestFrame(visibleSortedKeys, frameIndex);
                if (Math.Abs(visFrame - frameIndex) < bestDistance && visible.TryGetValue(visFrame, out var visThumb))
                {
                    return visThumb;
                }
            }

            return best;
        }
    }

    public void RequestVisible(IReadOnlyList<int> frames)
    {
        var normalized = FilmstripCells.NormalizeRequested(frames, MaxVisibleThumbnails);
        lock (gate)
        {
            // Deduplicate identical requests even after a failure so Filmstrip's Changed handler never loops (G35);
            // only a changed request, a moved path (UpdatePath), or Retarget starts a new visible pass.
            if (ended.IsCancellationRequested || requestedVisible.AsSpan().SequenceEqual(normalized))
            {
                return;
            }

            requestedVisible = normalized;
            requestedSet = [.. normalized];
            EvictStaleVisibleLocked();

            var missing = HasMissingVisibleLocked();
            if (!complete || retargeting)
            {
                visiblePending = missing;
                return;
            }

            if (!missing)
            {
                visibleGeneration++;
                visibleCts?.Cancel();
                visiblePending = false;
                visibleNeedsRetry = false;
                return;
            }

            visibleNeedsRetry = false;
            StartVisiblePassLocked();
        }
    }

    public void UpdatePath(string path)
    {
        lock (gate)
        {
            var moved = !string.Equals(currentPath, path, StringComparison.Ordinal);
            currentPath = path;
            if (moved && !ended.IsCancellationRequested && !retargeting && complete && visibleNeedsRetry && HasMissingVisibleLocked())
            {
                visibleNeedsRetry = false;
                StartVisiblePassLocked();
            }
        }
    }

    public async Task BeginRetarget()
    {
        lock (gate)
        {
            // Block concurrent RequestVisible calls from opening the old path while draining.
            retargeting = true;
            visibleGeneration++;
            visibleCts?.Cancel();
        }

        while (true)
        {
            Task waitVisible;
            lock (gate)
            {
                waitVisible = visibleTask;
            }

            await waitVisible;

            lock (gate)
            {
                if (ReferenceEquals(visibleTask, waitVisible))
                {
                    return;
                }
            }
        }
    }

    public void FinishRetarget(string path, byte[] originalSha256, string name)
    {
        lock (gate)
        {
            currentPath = path;
            currentSha256 = originalSha256;
            currentName = name;
            retargeting = false;
            visibleNeedsRetry = false;
            if (!ended.IsCancellationRequested && complete && HasMissingVisibleLocked())
            {
                StartVisiblePassLocked();
            }
            else if (complete)
            {
                visiblePending = false;
            }
        }
    }

    public async Task Idle()
    {
        await running;
        while (true)
        {
            Task current;
            lock (gate)
            {
                current = visibleTask;
            }

            await current;
            lock (gate)
            {
                if (ReferenceEquals(visibleTask, current))
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        ended.Cancel();
        lock (gate)
        {
            visibleGeneration++;
            visibleCts?.Cancel();
        }
    }

    private void Run()
    {
        var read = 0;
        Failure? failure = null;
        string path;
        byte[] sha256;
        string name;
        lock (gate)
        {
            (path, sha256, name) = (currentPath, currentSha256, currentName);
        }

        var opened = MediaDecoder.OpenOriginal(path, name, heldFileRetry, sha256);
        if (!opened.Succeeded)
        {
            failure = opened.Failure;
        }
        else
        {
            using var decoder = opened.Value!;
            (read, failure) = ReadBaselinePass(decoder);
        }

        lock (gate)
        {
            readableFrames = read;
            RebuildVisibleKeysLocked();
            baselineFailed = failure is not null;
            complete = true;
            if (!ended.IsCancellationRequested && HasMissingVisibleLocked())
            {
                StartVisiblePassLocked();
            }
            else
            {
                visiblePending = false;
            }
        }

        if (ended.IsCancellationRequested)
        {
            return;
        }

        if (failure is not null)
        {
            failed(read, failure);
        }

        changed();
    }

    private (int Read, Failure? Failure) ReadBaselinePass(MediaDecoder decoder)
    {
        var bound = Bound(Math.Max(decoder.Width, decoder.Height));
        var total = Math.Max(1, decoder.FrameCount);
        var read = 0;
        long start = 0;
        while (!ended.IsCancellationRequested)
        {
            var next = decoder.NextFrame(bound);
            if (!next.Succeeded)
            {
                return (read, next.Failure);
            }

            if (next.Value is not { } thumbnail)
            {
                break;
            }

            var slot = SlotFor(read, total);
            lock (gate)
            {
                var visibleAdded = false;
                if (slot >= thumbnails.Count && thumbnails.Count < MaxThumbnails)
                {
                    thumbnails.Add(thumbnail);
                    baselineFrames.Add(read);
                    baselineByFrame[read] = thumbnail;
                }
                else if (requestedSet.Contains(read) && (visible.ContainsKey(read) || visible.Count < MaxVisibleThumbnails))
                {
                    visible[read] = thumbnail;
                    visibleAdded = true;
                }

                times.Add(new FrameTime(thumbnail.DurationMs, start));
                RecordPeakLocked();
                if (visibleAdded && (read + 1) % Batch == 0)
                {
                    RebuildVisibleKeysLocked();
                }
            }

            start += thumbnail.DurationMs;
            if (++read % Batch == 0)
            {
                changed();
            }
        }

        return (read, null);
    }

    private void StartVisiblePassLocked()
    {
        var generation = ++visibleGeneration;
        visibleCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ended.Token);
        visibleCts = cts;
        visiblePending = true;
        var previous = visibleTask;
        visibleTask = Task.Run(() => RunVisibleAsync(previous, generation, cts));
    }

    private async Task RunVisibleAsync(Task previous, long generation, CancellationTokenSource cts)
    {
        Failure? readFailure = null;
        try
        {
            // Serialize decoders so at most one timeline decoder is open at a time (R7).
            await previous;
            string path;
            byte[] sha256;
            string name;
            List<int> targets;
            lock (gate)
            {
                if (ended.IsCancellationRequested || cts.IsCancellationRequested || generation != visibleGeneration)
                {
                    return;
                }

                (path, sha256, name) = (currentPath, currentSha256, currentName);
                targets = CollectMissingVisibleLocked();
                if (targets.Count == 0)
                {
                    visiblePending = false;
                    return;
                }
            }

            var opened = MediaDecoder.OpenOriginal(path, name, heldFileRetry, sha256);
            if (!opened.Succeeded)
            {
                readFailure = opened.Failure;
                return;
            }

            using var decoder = opened.Value!;
            readFailure = DecodeVisibleTargets(decoder, targets, generation, cts.Token);
        }
        finally
        {
            var notifyEnd = false;
            Failure? reportFailure = null;
            lock (gate)
            {
                if (ReferenceEquals(visibleCts, cts))
                {
                    visibleCts = null;
                }

                RebuildVisibleKeysLocked();
                if (generation == visibleGeneration)
                {
                    visiblePending = false;
                    if (readFailure is not null && !ended.IsCancellationRequested && !cts.IsCancellationRequested)
                    {
                        visibleNeedsRetry = true;
                        reportFailure = readFailure;
                    }

                    notifyEnd = !ended.IsCancellationRequested;
                }
            }

            cts.Dispose();
            if (reportFailure is not null)
            {
                visibleFailed?.Invoke(reportFailure);
            }

            if (notifyEnd)
            {
                changed();
            }
        }
    }

    private Failure? DecodeVisibleTargets(MediaDecoder decoder, List<int> targets, long generation, CancellationToken token)
    {
        var bound = Bound(Math.Max(decoder.Width, decoder.Height));
        var cursor = 0;
        var decodedCount = 0;
        foreach (var target in targets)
        {
            if (token.IsCancellationRequested)
            {
                return null;
            }

            var skipped = SkipTo(decoder, ref cursor, target, token);
            if (!skipped.Succeeded)
            {
                return token.IsCancellationRequested ? null : skipped.Failure;
            }

            var next = decoder.NextFrame(bound);
            if (!next.Succeeded)
            {
                return token.IsCancellationRequested ? null : next.Failure;
            }

            if (next.Value is not { } thumbnail)
            {
                return null;
            }

            cursor++;
            var notify = false;
            lock (gate)
            {
                if (token.IsCancellationRequested || generation != visibleGeneration)
                {
                    return null;
                }

                if (!baselineByFrame.ContainsKey(target) && requestedSet.Contains(target)
                    && (visible.ContainsKey(target) || visible.Count < MaxVisibleThumbnails))
                {
                    visible[target] = thumbnail;
                    RecordPeakLocked();
                }

                notify = ++decodedCount % Batch == 0;
                if (notify)
                {
                    RebuildVisibleKeysLocked();
                }
            }

            if (notify)
            {
                changed();
            }
        }

        return null;
    }

    private static Outcome SkipTo(MediaDecoder decoder, ref int cursor, int target, CancellationToken token)
    {
        while (cursor < target)
        {
            if (token.IsCancellationRequested)
            {
                return Outcome.Done;
            }

            var skipped = decoder.Skip();
            if (!skipped.Succeeded)
            {
                return skipped;
            }

            cursor++;
        }

        return Outcome.Done;
    }

    private void EvictStaleVisibleLocked()
    {
        if (visible.Count == 0)
        {
            return;
        }

        List<int>? stale = null;
        foreach (var key in visible.Keys)
        {
            if (!requestedSet.Contains(key))
            {
                (stale ??= []).Add(key);
            }
        }

        if (stale is null)
        {
            return;
        }

        foreach (var key in stale)
        {
            visible.Remove(key);
        }

        RebuildVisibleKeysLocked();
    }

    private bool HasMissingVisibleLocked()
    {
        var limit = complete ? readableFrames : int.MaxValue;
        foreach (var frame in requestedVisible)
        {
            if (frame >= limit)
            {
                break;
            }

            if (!baselineByFrame.ContainsKey(frame) && !visible.ContainsKey(frame))
            {
                return true;
            }
        }

        return false;
    }

    private List<int> CollectMissingVisibleLocked()
    {
        var missing = new List<int>();
        foreach (var frame in requestedVisible)
        {
            if (frame >= readableFrames)
            {
                break;
            }

            if (!baselineByFrame.ContainsKey(frame) && !visible.ContainsKey(frame))
            {
                missing.Add(frame);
            }
        }

        return missing;
    }

    private void RebuildVisibleKeysLocked()
    {
        if (visible.Count == 0)
        {
            visibleSortedKeys = [];
            return;
        }

        var keys = new int[visible.Count];
        visible.Keys.CopyTo(keys, 0);
        Array.Sort(keys);
        visibleSortedKeys = keys;
    }

    private void RecordPeakLocked()
    {
        var count = thumbnails.Count + visible.Count;
        if (count > peakRetainedCount)
        {
            peakRetainedCount = count;
        }
    }
}
