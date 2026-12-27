using ImageStash.Media;
using ImageStash.Store;

namespace ImageStash.Editor;

/// <summary>
/// The session's frames (G22, G25, G6, R7, G35): on an animated original, its own player (<see cref="FramePlayer"/>),
/// playing from the opening, and the clip's timeline the filmstrip reads (<see cref="ClipTimeline"/>), both ended with
/// the session; on a still, the one frame, and every play key does nothing. A frame neither can read is named once a
/// session (<see cref="FramesFailure"/>), and the frames the editor shows end before it.
/// </summary>
public sealed partial class EditorSession
{
    private readonly object framesGate = new();
    private readonly HashSet<Task> visibleRecoveries = [];
    private readonly MediaFrame first;
    private FramePlayer? player;
    private ClipTimeline? timeline;
    private TimeProvider? frameTime;
    private Action<Action>? frameOnUiThread;
    private CancellationTokenSource? visibleRecoveryCts;
    private long visibleRecoveryStarted;
    private bool framesEnded;
    private int playerGeneration;
    private int timelineGeneration;
    private Failure? framesFailure;

    /// <summary>Raised when the frame showing or the play's state changes, so the canvas and the filmstrip follow the play without the rest of the editor.</summary>
    public event Action? FrameChanged;

    /// <summary>The frame of the original the session shows and draws, at full size, with its index on the original's timeline.</summary>
    public ShownFrame Showing => player?.Shown ?? new ShownFrame(first, 0);

    /// <summary>The frame showing, at full size, in the boundary's pixels: with the one on its way, the only full-size frames the session holds (R7).</summary>
    public MediaFrame Frame => Showing.Frame;

    /// <summary>The index of <see cref="Frame"/> on the original's timeline, the first frame 0.</summary>
    public int FrameIndex => Showing.Index;

    /// <summary>Whether the original is animated, so it plays and has a filmstrip.</summary>
    public bool Animated => player is not null;

    /// <summary>The frames the editor can show: the original's, or, once a frame could not be read, those before it.</summary>
    public int FrameCount => player?.Count ?? 1;

    /// <summary>Each frame's duration and start on the clip's timeline, for the frames read so far, in order.</summary>
    public IReadOnlyList<FrameTime> FrameTimes => timeline?.Times ?? [];

    /// <summary>Whether <see cref="FrameTimes"/> holds every frame the editor can show: the read has ended, or there is none to make.</summary>
    public bool TimelineComplete => timeline?.Complete ?? true;

    /// <summary>The filmstrip's retained baseline thumbnails read so far, in frame order, capped to <see cref="ClipTimeline.MaxThumbnails"/> slots (R7).</summary>
    public IReadOnlyList<MediaFrame> Thumbnails => timeline?.Thumbnails ?? [];

    /// <summary>The index in <see cref="Thumbnails"/> representing frame <paramref name="frameIndex"/> on the filmstrip (G22, R7).</summary>
    public int ThumbnailSlot(int frameIndex) => ClipTimeline.SlotFor(frameIndex, ClipFrames);

    /// <summary>The best available thumbnail for <paramref name="frameIndex"/> (exact visible or baseline frame, else nearest loaded fallback; G22, R7).</summary>
    public MediaFrame? ThumbnailFor(int frameIndex) => timeline?.ThumbnailFor(frameIndex);

    /// <summary>Whether both the baseline timeline pass and any requested visible-cell thumbnail pass have settled.</summary>
    public bool VisibleThumbnailsComplete => timeline?.VisibleComplete ?? true;

    /// <summary>Declares the distinct frame indices the filmstrip currently shows so long alternating clips surface distinct visible cells within R7 bounds.</summary>
    public void RequestVisibleThumbnails(IReadOnlyList<int> frames) => timeline?.RequestVisible(frames);

    /// <summary>Total thumbnail frame buffers currently held by the clip timeline (baseline + visible, R7).</summary>
    internal int RetainedThumbnailsHeld => timeline?.RetainedCount ?? 0;

    /// <summary>Peak thumbnail frame buffer count held by the clip timeline over this session (R7).</summary>
    internal int PeakRetainedThumbnailsHeld => timeline?.PeakRetainedCount ?? 0;

    /// <summary>The filmstrip's busy state in words naming the item while its frames are being read, else null (G35).</summary>
    public string? FramesBusy => timeline is { Complete: false } && !closed ? $"Reading the frames of “{Subject}”…" : null;

    /// <summary>A frame of the original the editor could not read, named once by the view; null while every one read.</summary>
    public Failure? FramesFailure
    {
        get
        {
            lock (framesGate)
            {
                return framesFailure;
            }
        }
    }

    public bool Playing => player?.Playing ?? false;

    /// <summary>The original's frames, whether or not the editor could read them all: what a range covering the whole clip covers.</summary>
    internal int ClipFrames { get; private set; } = 1;

    /// <summary>The full-size frames the session holds now (R7).</summary>
    internal int FullSizeFramesHeld => player?.FullSizeFramesHeld ?? 1;

    /// <summary>Plays on from the frame showing (G25).</summary>
    public void Play() => player?.Play();

    /// <summary>Pauses on the frame showing (G25).</summary>
    public void Pause() => player?.Pause();

    /// <summary>Space (G25): plays or pauses.</summary>
    public void TogglePlaying()
    {
        if (Playing)
        {
            Pause();
        }
        else
        {
            Play();
        }
    }

    /// <summary>Left and Right (G25): pauses on the frame one before or after, stopping at the clip's ends.</summary>
    public void Step(int frames) => player?.Step(frames);

    /// <summary>A click on the filmstrip: pauses on frame <paramref name="index"/>, or on the nearest the editor can show.</summary>
    public void Seek(int index) => player?.Seek(index);

    /// <summary>On an animated original, starts its player over the open decoder and the timeline's read; else closes the decoder.</summary>
    private void StartFrames(MediaDecoder decoder, TimeProvider time, SynchronizationContext? ui)
    {
        ClipFrames = decoder.FrameCount;
        if (decoder.FrameCount < 2)
        {
            decoder.Dispose();
            return;
        }

        frameTime = time;
        frameOnUiThread = ui is null ? action => action() : action => ui.Post(_ => action(), null);
        player = CreatePlayer(decoder, first, Subject, initialIndex: 0, initialPosition: 1);
        // An edit opened with a saved trim plays its kept frames from the start.
        PlayKept();
        timeline = StartTimeline(Edit, Subject, player);
        player.Play();
    }

    /// <summary>
    /// After Save as new item on an animated clip (G26, G29, G35): closes the old item's player (and any incomplete
    /// timeline), waits for their file handles to close, and reopens them on <paramref name="next"/>'s original.
    /// </summary>
    private async Task<Outcome> RetargetFrames(ItemForEdit next)
    {
        if (player is not { } oldPlayer)
        {
            CommitRetargetedEdit(next);
            return Outcome.Done;
        }

        var wasPlaying = oldPlayer.Playing;
        var currentShown = oldPlayer.Shown;
        var currentTimeline = timeline;
        var hadFailure = FramesFailure is not null || currentTimeline is { Failed: true };
        var currentCount = hadFailure ? ClipFrames : oldPlayer.Count;
        var oldTimeline = currentTimeline is { Complete: false } || hadFailure ? currentTimeline : null;
        var previousRequested = currentTimeline?.RequestedVisible;

        await DrainOldFrames(oldPlayer, oldTimeline, hadFailure);
        if (closed)
        {
            return Outcome.Done;
        }

        var nextSubject = ItemQueries.Named(next.Item.Name, next.Item.FileName);
        if (oldTimeline is null && currentTimeline is not null)
        {
            // Drain any in-flight visible pass on the old item's original before opening the new copy (R7).
            await currentTimeline.BeginRetarget();
        }

        if (closed)
        {
            return Outcome.Done;
        }

        var opened = await Task.Run(() => MediaDecoder.OpenOriginal(next.OriginalPath, nextSubject, heldFileRetry, next.OriginalSha256));
        if (!opened.Succeeded)
        {
            return opened.Failure;
        }

        if (closed)
        {
            opened.Value!.Dispose();
            return Outcome.Done;
        }

        var nextPlayer = CreatePlayer(opened.Value!, currentShown.Frame, nextSubject, initialIndex: currentShown.Index, initialPosition: 0);
        if (currentCount < opened.Value!.FrameCount)
        {
            nextPlayer.Limit(currentCount);
        }

        var kept = Layers.Trim?.Range;
        nextPlayer.Keep(kept?.First ?? 0, kept?.Last ?? int.MaxValue);

        if (!CommitRetargetedEdit(next, () => AttachRetargetedFrames(next, nextSubject, nextPlayer, oldTimeline, currentTimeline, previousRequested)))
        {
            nextPlayer.Dispose();
            return Outcome.Done;
        }

        if (wasPlaying)
        {
            nextPlayer.Play();
        }

        return Outcome.Done;
    }

    private async Task DrainOldFrames(FramePlayer oldPlayer, ClipTimeline? oldTimeline, bool hadFailure)
    {
        CancelVisibleRecovery();
        Interlocked.Increment(ref playerGeneration);
        oldPlayer.Dispose();
        if (oldTimeline is not null)
        {
            Interlocked.Increment(ref timelineGeneration);
            oldTimeline.Dispose();
        }

        if (hadFailure)
        {
            lock (framesGate)
            {
                framesFailure = null;
            }
        }

        await oldPlayer.Idle();
        if (oldTimeline is not null)
        {
            await oldTimeline.Idle();
        }
    }

    private void AttachRetargetedFrames(
        ItemForEdit next, string nextSubject, FramePlayer nextPlayer, ClipTimeline? oldTimeline, ClipTimeline? currentTimeline, int[]? previousRequested)
    {
        player = nextPlayer;
        if (oldTimeline is not null)
        {
            var nextTimeline = StartTimeline(next, nextSubject, nextPlayer);
            if (previousRequested is { Length: > 0 })
            {
                nextTimeline.RequestVisible(previousRequested);
            }

            timeline = nextTimeline;
        }
        else
        {
            currentTimeline?.FinishRetarget(next.OriginalPath, next.OriginalSha256, nextSubject);
        }
    }

    private FramePlayer CreatePlayer(MediaDecoder decoder, MediaFrame frame, string name, int initialIndex, int initialPosition)
    {
        var generation = Volatile.Read(ref playerGeneration);
        return new FramePlayer(
            decoder,
            frame,
            name,
            frameTime!,
            frameOnUiThread!,
            () =>
            {
                if (generation == Volatile.Read(ref playerGeneration))
                {
                    FrameChanged?.Invoke();
                }
            },
            failure =>
            {
                if (generation == Volatile.Read(ref playerGeneration))
                {
                    FramesFailed(failure);
                }
            },
            initialIndex,
            initialPosition);
    }

    private ClipTimeline StartTimeline(ItemForEdit target, string name, FramePlayer targetPlayer)
    {
        var generation = Volatile.Read(ref timelineGeneration);
        var onUiThread = frameOnUiThread!;
        return ClipTimeline.Read(
            target.OriginalPath,
            target.OriginalSha256,
            name,
            heldFileRetry,
            () =>
            {
                if (generation == Volatile.Read(ref timelineGeneration))
                {
                    RaiseChanged();
                }
            },
            (read, failure) =>
            {
                if (generation != Volatile.Read(ref timelineGeneration))
                {
                    return;
                }

                targetPlayer.Limit(read);
                onUiThread(() =>
                {
                    if (generation != Volatile.Read(ref timelineGeneration))
                    {
                        return;
                    }

                    FramesFailed(failure);
                    FrameChanged?.Invoke();
                });
            },
            failure =>
            {
                if (!TryCaptureEditTarget(generation, out var expectedGeneration, out var previousPath))
                {
                    return;
                }

                // If a rename moved the original while the visible pass opened it, Reread updates the path and retries;
                // otherwise name the failure once (G35) without truncating frames already read.
                if (failure.Reason == MediaDecoder.ChangedReason)
                {
                    StartVisibleRecovery(generation, expectedGeneration, previousPath, failure, onUiThread);
                    return;
                }

                onUiThread(() =>
                {
                    if (IsCurrentEditTarget(generation, expectedGeneration))
                    {
                        FramesFailed(failure);
                    }
                });
            });
    }

    /// <summary>Completes once the player, timeline, and any tracked visible-pass rename recoveries have settled.</summary>
    private async Task FramesIdle()
    {
        while (true)
        {
            var currentPlayer = player;
            var currentTimeline = timeline;
            Task[] pending;
            long recoveryBefore;
            lock (framesGate)
            {
                pending = [.. visibleRecoveries];
                recoveryBefore = visibleRecoveryStarted;
            }

            await Task.WhenAll(
                currentPlayer?.Idle() ?? Task.CompletedTask,
                currentTimeline?.Idle() ?? Task.CompletedTask,
                pending.Length == 0 ? Task.CompletedTask : Task.WhenAll(pending));

            lock (framesGate)
            {
                if (pending.Length == 0
                    && visibleRecoveries.Count == 0
                    && visibleRecoveryStarted == recoveryBefore
                    && ReferenceEquals(player, currentPlayer)
                    && ReferenceEquals(timeline, currentTimeline))
                {
                    return;
                }
            }
        }
    }

    private void StartVisibleRecovery(int generation, long expectedGeneration, string previousPath, Failure failure, Action<Action> onUiThread)
    {
        Task recovery;
        lock (framesGate)
        {
            if (framesEnded || generation != Volatile.Read(ref timelineGeneration) || closed)
            {
                return;
            }

            visibleRecoveryCts ??= new CancellationTokenSource();
            var cancel = visibleRecoveryCts.Token;
            visibleRecoveryStarted++;
            recovery = Task.Run(() => RecoverVisiblePathAsync(generation, expectedGeneration, previousPath, failure, onUiThread, cancel));
            visibleRecoveries.Add(recovery);
        }

        _ = recovery.ContinueWith(
            completed =>
            {
                lock (framesGate)
                {
                    visibleRecoveries.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RecoverVisiblePathAsync(
        int generation, long expectedGeneration, string previousPath, Failure failure, Action<Action> onUiThread, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || !IsCurrentEditTarget(generation, expectedGeneration))
        {
            return;
        }

        var reread = await Reread();
        if (cancel.IsCancellationRequested || !IsCurrentEditTarget(generation, expectedGeneration))
        {
            return;
        }

        if (reread.Value is { } now && !string.Equals(now.OriginalPath, previousPath, StringComparison.Ordinal))
        {
            return;
        }

        onUiThread(() =>
        {
            if (!cancel.IsCancellationRequested && IsCurrentEditTarget(generation, expectedGeneration))
            {
                FramesFailed(failure);
            }
        });
    }

    private void CancelVisibleRecovery(bool ending = false)
    {
        CancellationTokenSource? previous;
        lock (framesGate)
        {
            if (ending)
            {
                framesEnded = true;
            }

            previous = visibleRecoveryCts;
            visibleRecoveryCts = null;
        }

        previous?.Cancel();
        previous?.Dispose();
    }

    /// <summary>Tells the player the frames the live trim keeps, every frame without one, so the play goes round them alone (G22).</summary>
    private void PlayKept()
    {
        var kept = Layers.Trim?.Range;
        player?.Keep(kept?.First ?? 0, kept?.Last ?? int.MaxValue);
    }

    /// <summary>Keeps the first frame failure of the session, for the view to name once (G35).</summary>
    private void FramesFailed(Failure failure)
    {
        lock (framesGate)
        {
            framesFailure ??= failure with { Action = "Read the picture's frames" };
        }

        RaiseChanged();
    }

    /// <summary>Ends the player and the timeline's read; the frame showing stays for a draw still to come.</summary>
    private void EndFrames()
    {
        CancelVisibleRecovery(ending: true);
        Interlocked.Increment(ref playerGeneration);
        Interlocked.Increment(ref timelineGeneration);
        player?.Dispose();
        timeline?.Dispose();
    }
}
