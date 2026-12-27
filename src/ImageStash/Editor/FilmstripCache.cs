using ImageStash.Media;

namespace ImageStash.Editor;

/// <summary>One visible cell span of the editor filmstrip in control units, snapped to whole device pixels (G22).</summary>
internal readonly record struct FilmstripSpan(int FrameIndex, double Left, double Right);

/// <summary>
/// Maps a clip's frames onto the filmstrip's snapped device-pixel spans and selects a bounded set of distinct visible
/// frame indices so alternating long clips surface every individually visible frame without unbounded memory growth (G22, R7).
/// </summary>
internal static class FilmstripCells
{
    public static double Snapped(double units, double scaling) => Math.Round(units * scaling) / scaling;

    public static double CellLeft(int frameIndex, int frameCount, double width) =>
        frameCount < 1 ? 0 : width * frameIndex / frameCount;

    public static double CellRight(int frameIndex, int frameCount, double width) =>
        frameCount < 1 ? 0 : width * (frameIndex + 1) / frameCount;

    /// <summary>
    /// The visible cell spans covering [0, <paramref name="width"/>] on whole device pixels at <paramref name="scaling"/>.
    /// Cells narrower than one device pixel merge until they span at least one pixel, represented by the first frame in the span.
    /// </summary>
    public static IReadOnlyList<FilmstripSpan> VisibleSpans(int frameCount, double width, double scaling)
    {
        if (frameCount < 1 || width <= 0 || !double.IsFinite(width) || scaling <= 0 || !double.IsFinite(scaling))
        {
            return [];
        }

        var spans = new List<FilmstripSpan>(Math.Min(frameCount, (int)Math.Ceiling(width * scaling) + 1));
        for (var index = 0; index < frameCount;)
        {
            var left = Snapped(CellLeft(index, frameCount, width), scaling);
            var last = index;
            while (last + 1 < frameCount && Snapped(CellRight(last, frameCount, width), scaling) <= left)
            {
                last++;
            }

            var right = Snapped(CellRight(last, frameCount, width), scaling);
            if (right > left)
            {
                spans.Add(new FilmstripSpan(index, left, right));
            }

            index = last + 1;
        }

        return spans;
    }

    /// <summary>
    /// Selects at most <paramref name="maxCount"/> sorted, distinct frame indices from <paramref name="spans"/>: every
    /// span's exact frame when within the bound, otherwise evenly distributed representatives including first and last.
    /// </summary>
    public static int[] SelectRequestedFrames(IReadOnlyList<FilmstripSpan> spans, int maxCount)
    {
        if (spans.Count == 0 || maxCount < 1)
        {
            return [];
        }

        if (spans.Count <= maxCount)
        {
            var all = new int[spans.Count];
            for (var i = 0; i < spans.Count; i++)
            {
                all[i] = spans[i].FrameIndex;
            }

            return all;
        }

        if (maxCount == 1)
        {
            return [spans[0].FrameIndex];
        }

        var selected = new List<int>(maxCount);
        var lastAdded = -1;
        for (var i = 0; i < maxCount; i++)
        {
            var frame = spans[SamplePick(i, spans.Count - 1, maxCount)].FrameIndex;
            if (frame != lastAdded)
            {
                selected.Add(frame);
                lastAdded = frame;
            }
        }

        return [.. selected];
    }

    /// <summary>The requested frame index representing span <paramref name="spanIndex"/> of <paramref name="spanCount"/> spans.</summary>
    public static int FrameForSpan(int spanIndex, int spanCount, int[] requested)
    {
        if (requested.Length == 0)
        {
            return 0;
        }

        if (spanCount <= 1 || requested.Length == 1)
        {
            return requested[0];
        }

        if (requested.Length == spanCount)
        {
            return requested[Math.Clamp(spanIndex, 0, requested.Length - 1)];
        }

        return requested[Math.Clamp(SamplePick(spanIndex, requested.Length - 1, spanCount), 0, requested.Length - 1)];
    }

    /// <summary>Sorts, deduplicates, drops negative entries, and caps requested frame indices to <paramref name="maxCount"/>.</summary>
    public static int[] NormalizeRequested(IReadOnlyList<int> frames, int maxCount)
    {
        if (frames.Count == 0 || maxCount < 1)
        {
            return [];
        }

        var sorted = new List<int>(frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            if (frames[i] >= 0)
            {
                sorted.Add(frames[i]);
            }
        }

        if (sorted.Count == 0)
        {
            return [];
        }

        sorted.Sort();
        var dedup = new List<int>(sorted.Count);
        var last = -1;
        for (var i = 0; i < sorted.Count; i++)
        {
            if (sorted[i] != last)
            {
                last = sorted[i];
                dedup.Add(last);
            }
        }

        if (dedup.Count <= maxCount)
        {
            return [.. dedup];
        }

        if (maxCount == 1)
        {
            return [dedup[0]];
        }

        var capped = new int[maxCount];
        for (var i = 0; i < maxCount; i++)
        {
            capped[i] = dedup[SamplePick(i, dedup.Count - 1, maxCount)];
        }

        return capped;
    }

    private static int SamplePick(int index, int lastTarget, int sampleCount) =>
        (int)Math.Round(index * (double)lastTarget / (sampleCount - 1), MidpointRounding.AwayFromZero);

    /// <summary>Returns the value in ascending <paramref name="sorted"/> nearest to <paramref name="target"/>.</summary>
    public static int NearestFrame(IReadOnlyList<int> sorted, int target)
    {
        int low = 0, high = sorted.Count - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            var value = sorted[mid];
            if (value == target)
            {
                return value;
            }

            if (value < target)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (low <= 0)
        {
            return sorted[0];
        }

        if (low >= sorted.Count)
        {
            return sorted[^1];
        }

        var before = sorted[low - 1];
        var after = sorted[low];
        return target - before <= after - target ? before : after;
    }
}

/// <summary>
/// Bounded bitmap cache for <see cref="Filmstrip"/>, keyed by <see cref="MediaFrame"/> reference so shared fallback frames
/// allocate once, evicting and disposing unused bitmaps across window resizes, session replacements, and detach (R7).
/// </summary>
internal sealed class FilmstripCache<TBitmap>(
    int maxEntries,
    Func<MediaFrame, Outcome<TBitmap>> build,
    Action<TBitmap> dispose)
    where TBitmap : class
{
    private readonly Dictionary<MediaFrame, TBitmap> entries = new(ReferenceEqualityComparer.Instance);
    private readonly List<TBitmap> active = [];

    public int Capacity => maxEntries;

    public int Count => entries.Count;

    public int PeakCount { get; private set; }

    public IReadOnlyList<TBitmap> ActiveBitmaps => active;

    public TBitmap? Get(MediaFrame frame) => entries.TryGetValue(frame, out var bitmap) ? bitmap : null;

    /// <summary>
    /// Synchronizes the cache to the distinct frames in <paramref name="neededFrames"/> (capped to <see cref="Capacity"/>),
    /// disposing every cached bitmap no longer needed before allocating newly required frames.
    /// </summary>
    public Outcome Sync(IReadOnlyList<MediaFrame> neededFrames, bool allocate = true)
    {
        var kept = new HashSet<MediaFrame>(ReferenceEqualityComparer.Instance);
        var ordered = new List<MediaFrame>(Math.Min(neededFrames.Count, maxEntries));
        for (var i = 0; i < neededFrames.Count && ordered.Count < maxEntries; i++)
        {
            var frame = neededFrames[i];
            if (kept.Add(frame))
            {
                ordered.Add(frame);
            }
        }

        // Evict and dispose obsolete bitmaps first so peak live bitmaps never exceed the bound across resizes.
        List<MediaFrame>? stale = null;
        foreach (var existing in entries.Keys)
        {
            if (!kept.Contains(existing))
            {
                (stale ??= []).Add(existing);
            }
        }

        if (stale is not null)
        {
            foreach (var frame in stale)
            {
                if (entries.Remove(frame, out var bitmap))
                {
                    dispose(bitmap);
                }
            }
        }

        active.Clear();
        Outcome result = Outcome.Done;
        foreach (var frame in ordered)
        {
            if (entries.TryGetValue(frame, out var bitmap))
            {
                active.Add(bitmap);
                continue;
            }

            if (!allocate || !result.Succeeded)
            {
                continue;
            }

            var built = build(frame);
            if (!built.Succeeded)
            {
                result = built.Failure;
                continue;
            }

            entries[frame] = built.Value!;
            active.Add(built.Value!);
            if (entries.Count > PeakCount)
            {
                PeakCount = entries.Count;
            }
        }

        return result;
    }

    /// <summary>Disposes and removes every cached bitmap.</summary>
    public void Clear()
    {
        foreach (var bitmap in entries.Values)
        {
            dispose(bitmap);
        }

        entries.Clear();
        active.Clear();
    }
}
