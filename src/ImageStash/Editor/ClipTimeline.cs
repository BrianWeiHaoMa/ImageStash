using ImageStash.Media;

namespace ImageStash.Editor;

/// <summary>One frame on the clip's timeline: its own duration as the decoder gives it, and its start, the sum of the durations before it (G22).</summary>
public readonly record struct FrameTime(int DurationMs, long StartMs);

/// <summary>
/// An animated original's timeline as the filmstrip shows it (G22, R7, R8, G35): every frame read once, in order, on a
/// pool thread, through a decoder of its own opened for the pass and closed after it. Every frame's duration and start
/// are kept, while retained thumbnails are capped to <see cref="MaxThumbnails"/> evenly sampled slots at most
/// <see cref="Bound"/> on their longer edge, so retained pixel buffers stay bounded even on very long or 1×1 clips.
/// While the pass runs it is not <see cref="Complete"/>; a frame it cannot read, or the file held past the retry,
/// ends the pass on the frames read before it and is told with their number.
/// </summary>
internal sealed class ClipTimeline : IDisposable
{
    /// <summary>The most a thumbnail's longer edge takes (L2): sharp in the filmstrip's cells at the display scalings in use.</summary>
    public const int ThumbnailBound = 96;

    /// <summary>Fixed visual slot budget for retained filmstrip thumbnails (R7), regardless of clip length.</summary>
    public const int MaxThumbnails = 256;

    // How many frames arrive between two tellings, so a long clip fills the strip as it is read without a redraw per frame.
    private const int Batch = 16;

    private readonly object gate = new();
    private readonly List<MediaFrame> thumbnails = [];
    private readonly List<FrameTime> times = [];
    private readonly CancellationTokenSource ended = new();
    private Task running = Task.CompletedTask;
    private bool complete;

    private ClipTimeline()
    {
    }

    /// <summary>The thumbnails read so far, in frame order.</summary>
    public IReadOnlyList<MediaFrame> Thumbnails
    {
        get
        {
            lock (gate)
            {
                return thumbnails.ToArray();
            }
        }
    }

    /// <summary>The frames' times read so far, in frame order.</summary>
    public IReadOnlyList<FrameTime> Times
    {
        get
        {
            lock (gate)
            {
                return times.ToArray();
            }
        }
    }

    /// <summary>Whether the pass has read the last frame or stopped at one it could not read.</summary>
    public bool Complete
    {
        get
        {
            lock (gate)
            {
                return complete;
            }
        }
    }

    /// <summary>
    /// Starts the pass over the original at <paramref name="path"/>, opened only as the bytes whose SHA-256 is
    /// <paramref name="originalSha256"/> (<see cref="MediaDecoder.OpenOriginal"/>); <paramref name="changed"/> is told as
    /// frames arrive and at the end, and <paramref name="failed"/> of a frame it could not read with the number of frames
    /// read before it. Both are told on the pass's thread.
    /// </summary>
    public static ClipTimeline Read(string path, byte[] originalSha256, string name, TimeSpan heldFileRetry, Action changed, Action<int, Failure> failed)
    {
        var timeline = new ClipTimeline();
        timeline.running = Task.Run(() => timeline.Run(path, originalSha256, name, heldFileRetry, changed, failed));
        return timeline;
    }

    /// <summary>
    /// Maps <paramref name="frameIndex"/> of a <paramref name="totalFrames"/>-frame clip to its representative slot
    /// index in <see cref="Thumbnails"/> (<c>0 .. min(totalFrames, MaxThumbnails) - 1</c>).
    /// </summary>
    public static int SlotFor(int frameIndex, int totalFrames)
    {
        if (totalFrames <= 0 || frameIndex <= 0)
        {
            return 0;
        }

        if (totalFrames <= MaxThumbnails)
        {
            return Math.Min(frameIndex, totalFrames - 1);
        }

        return (int)Math.Min(MaxThumbnails - 1, (long)frameIndex * MaxThumbnails / totalFrames);
    }

    /// <summary>
    /// The longer edge of the thumbnails of frames whose longer edge is <paramref name="longer"/>: the bound, or half the
    /// frame's when the frame is no larger, so the strip keeps no frame whole however many it has (R7).
    /// </summary>
    public static int Bound(int longer) => longer > ThumbnailBound ? ThumbnailBound : Math.Max(1, (longer + 1) / 2);

    /// <summary>Completes once the background pass has closed its decoder.</summary>
    public Task Idle() => running;

    /// <summary>Stops the pass; what it has read stays.</summary>
    public void Dispose() => ended.Cancel();

    private void Run(string path, byte[] originalSha256, string name, TimeSpan heldFileRetry, Action changed, Action<int, Failure> failed)
    {
        var read = 0;
        Failure? failure = null;
        var opened = MediaDecoder.OpenOriginal(path, name, heldFileRetry, originalSha256);
        if (!opened.Succeeded)
        {
            failure = opened.Failure;
        }
        else
        {
            using var decoder = opened.Value!;
            var bound = Bound(Math.Max(decoder.Width, decoder.Height));
            var total = Math.Max(1, decoder.FrameCount);
            long start = 0;
            while (!ended.IsCancellationRequested)
            {
                var next = decoder.NextFrame(bound);
                if (!next.Succeeded)
                {
                    failure = next.Failure;
                    break;
                }

                if (next.Value is not { } thumbnail)
                {
                    break;
                }

                var slot = SlotFor(read, total);
                lock (gate)
                {
                    if (slot >= thumbnails.Count && thumbnails.Count < MaxThumbnails)
                    {
                        thumbnails.Add(thumbnail);
                    }

                    times.Add(new FrameTime(thumbnail.DurationMs, start));
                }

                start += thumbnail.DurationMs;
                if (++read % Batch == 0)
                {
                    changed();
                }
            }
        }

        lock (gate)
        {
            complete = true;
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
}
