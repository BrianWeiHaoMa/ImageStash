using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// The animated original's timeline the filmstrip shows (G22, R7, R8, G35): every frame read once into a small thumbnail
/// with its own duration and start, the item named while it is read; a frame that cannot be read named once, the editor
/// staying open on the frames before it, which the play, a seek and the strip keep to.
/// </summary>
[TestClass]
public sealed class ClipTimelineTests
{
    [TestMethod]
    public async Task EveryFrameIsReadOnceWithItsOwnDurationAndStart()
    {
        using var clip = await AnimationInTheEditor.Open("animated.gif");
        var session = clip.Session;

        await Until(() => session.TimelineComplete, "the frames are never all read");

        CollectionAssert.AreEqual(new[] { new FrameTime(100, 0), new FrameTime(200, 100), new FrameTime(300, 300) }, session.FrameTimes.ToArray());
        CollectionAssert.AreEqual(
            new[] { "0000FFFF", "00FF00FF", "FF0000FF" },
            session.Thumbnails.Select(thumbnail => Convert.ToHexString(thumbnail.Pixels[..4])).ToArray(),
            "each frame's own thumbnail, in order");
        Assert.IsNull(session.FramesBusy);
        Assert.IsNull(session.FramesFailure);
    }

    [TestMethod]
    public async Task EveryFrameOfALongClipHasAThumbnailNoLargerThanTheBoundAndOnlyTwoFullSizeFramesAreHeld()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Long(60, 200, 150));
        var session = clip.Session;

        await Until(() => session.TimelineComplete, "the frames are never all read");

        Assert.HasCount(60, session.Thumbnails);
        Assert.IsTrue(session.Thumbnails.All(thumbnail => (thumbnail.Width, thumbnail.Height) == (ClipTimeline.ThumbnailBound, 72)), "each scaled to the bound on its longer edge, never kept whole");
        CollectionAssert.AreEqual(Enumerable.Range(0, 60).Select(i => new FrameTime(20, 20L * i)).ToArray(), session.FrameTimes.ToArray());
        Assert.IsLessThanOrEqualTo(2, session.FullSizeFramesHeld, "the frame showing and the one on its way (R7)");
        Assert.AreEqual(60, session.FrameCount);
    }

    [TestMethod]
    public async Task AClipNoLargerThanTheBoundKeepsNoFrameAtFullSizeAsItsThumbnail()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Long(60, 64, 48));
        var session = clip.Session;

        await Until(() => session.TimelineComplete, "the frames are never all read");

        Assert.HasCount(60, session.Thumbnails);
        Assert.IsTrue(session.Thumbnails.All(thumbnail => (thumbnail.Width, thumbnail.Height) == (32, 24)), "each smaller than its frame: the strip holds no frame whole (R7)");
    }

    [TestMethod]
    public async Task WhileTheFramesAreReadTheFilmstripNamesTheItemAndOnceReadItDoesNot()
    {
        // Long enough to take a while to read: a thousand frames.
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Long(1000, 200, 150));
        var session = clip.Session;

        Assert.IsFalse(session.TimelineComplete);
        Assert.AreEqual("Reading the frames of “clip”…", session.FramesBusy);

        await Until(() => session.TimelineComplete, "the frames are never all read");
        Assert.IsNull(session.FramesBusy);
        Assert.HasCount(1000, session.FrameTimes);
        Assert.HasCount(ClipTimeline.MaxThumbnails, session.Thumbnails);
    }

    [TestMethod]
    public async Task A5000FrameClipAndA1x1ClipKeepAllFrameTimesWhileCappingRetainedThumbnailsAndMappingEveryCell()
    {
        foreach (var (width, height) in new[] { (16, 12), (1, 1) })
        {
            using var clip = await AnimationInTheEditor.Open(SyntheticClips.Long(5000, width, height));
            var session = clip.Session;

            await Until(() => session.TimelineComplete, $"the 5,000-frame {width}x{height} clip never finished");

            Assert.AreEqual(5000, session.FrameCount);
            Assert.HasCount(5000, session.FrameTimes);
            Assert.IsLessThanOrEqualTo(ClipTimeline.MaxThumbnails, session.Thumbnails.Count, $"retained thumbnails stay within R7 budget on {width}x{height}");
            Assert.HasCount(ClipTimeline.MaxThumbnails, session.Thumbnails);
            Assert.AreEqual(0, session.ThumbnailSlot(0));
            Assert.AreEqual(ClipTimeline.MaxThumbnails - 1, session.ThumbnailSlot(4999));
            for (var frame = 0; frame < 5000; frame++)
            {
                var slot = session.ThumbnailSlot(frame);
                Assert.IsTrue(slot >= 0 && slot < session.Thumbnails.Count, $"frame {frame} maps to valid thumbnail slot {slot}");
            }

            Assert.IsLessThanOrEqualTo(2, session.FullSizeFramesHeld);
            Assert.IsNull(session.FramesFailure);
        }
    }

    [TestMethod]
    public async Task AFrameThatCannotBeReadIsNamedOnceAndTheEditorStaysOpenOnTheFramesBeforeIt()
    {
        var gif = SyntheticClips.WithFrameUnreadable(SyntheticClips.Gif(6, 16, 12), 3);
        using var scratch = new ScratchFolder();
        File.WriteAllBytes(scratch.File("clip.gif"), gif);
        using (var decoder = MediaDecoder.Open(scratch.File("clip.gif"), "clip", TestStash.ShortRetry).Value!)
        {
            for (var frame = 0; frame < 3; frame++)
            {
                Assert.IsTrue(decoder.NextFrame(16).Succeeded, $"frame {frame} reads");
            }

            Assert.IsTrue(MediaDecoder.IsUnreadable(decoder.NextFrame(16).Failure!), "frame 3 does not");
        }

        using var stash = new TestStash();
        await stash.OpenCleanly();
        // As an earlier build or a later change to the file might have left it: Media's import would refuse it.
        var staged = await stash.Stage("clip.gif", gif);
        var committed = await stash.Store!.CommitImport(TestStash.Candidate(staged, "clip", gif, new MediaFacts(ImageFormat.Gif, 16, 12, true, 6, 600)));
        Assert.IsTrue(committed.Succeeded, committed.Failure?.ToString());
        var clock = new SteppedClock();
        using var session = await Open(stash, committed.Value!.Item, time: clock);

        await Until(() => session.FramesFailure is not null, "the frame that cannot be read is never named");

        Assert.AreEqual(new Failure("Read the picture's frames", "clip", MediaDecoder.UnreadableReason), session.FramesFailure);
        Assert.IsTrue(session.IsOpen, "the edit stays open");
        Assert.AreEqual(3, session.FrameCount, "the frames before it");
        Assert.HasCount(3, session.Thumbnails);
        Assert.HasCount(3, session.FrameTimes);
        Assert.IsTrue(session.TimelineComplete);
        Assert.IsNull(session.FramesBusy);

        session.Seek(5);
        await Until(() => session.FrameIndex == 2, "a seek beyond them lands on the last one read");
        session.Play();
        // Once the player waits for the next frame's time, which it arms on another thread.
        await Until(() => clock.NextDue is not null, "the player never waits for the next frame's time");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await Until(() => session.FrameIndex == 0, "the play goes round over the frames read");
    }

    [TestMethod]
    public async Task A512FrameAlternatingClipSurfacesDistinctVisibleFramesWhileBoundingRetainedBuffersAcrossResizes()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(512, 16, 12));
        var session = clip.Session;

        // Wide strip has room for all 512 distinct snapped cells.
        var wideSpans = FilmstripCells.VisibleSpans(512, width: 900, scaling: 1);
        Assert.HasCount(512, wideSpans);
        var wideRequested = FilmstripCells.SelectRequestedFrames(wideSpans, ClipTimeline.MaxVisibleThumbnails);
        session.RequestVisibleThumbnails(wideRequested);

        await Until(() => session.TimelineComplete && session.VisibleThumbnailsComplete, "visible thumbnails never finished");

        for (var frame = 0; frame < 512; frame++)
        {
            var thumb = session.ThumbnailFor(frame);
            Assert.IsNotNull(thumb, $"frame {frame} has a thumbnail");
            var expected = frame % 2 == 0 ? "000000FF" : "FFFFFFFF";
            Assert.AreEqual(expected, Convert.ToHexString(thumb.Pixels[..4]), $"frame {frame} shows its distinct alternating color");
        }

        Assert.AreEqual(512, session.RetainedThumbnailsHeld, "256 baseline + 256 odd visible frames");
        Assert.IsLessThanOrEqualTo(ClipTimeline.MaxRetainedThumbnails, session.PeakRetainedThumbnailsHeld);

        // Narrowing the strip immediately evicts unneeded visible frames.
        var narrowSpans = FilmstripCells.VisibleSpans(512, width: 120, scaling: 1);
        var narrowRequested = FilmstripCells.SelectRequestedFrames(narrowSpans, ClipTimeline.MaxVisibleThumbnails);
        session.RequestVisibleThumbnails(narrowRequested);
        await Until(() => session.VisibleThumbnailsComplete, "narrow visible pass never settled");
        Assert.IsLessThan(512, session.RetainedThumbnailsHeld, "evicted visible frames drop retained count on narrow resize");
        Assert.IsLessThanOrEqualTo(ClipTimeline.MaxRetainedThumbnails, session.PeakRetainedThumbnailsHeld);

        // Even on a 1,500-frame clip at ultra-wide 4K width, retained thumbnails remain capped at MaxRetainedThumbnails.
        using var veryLong = await AnimationInTheEditor.Open(SyntheticClips.Alternating(1500, 16, 12));
        var ultraSpans = FilmstripCells.VisibleSpans(1500, width: 3000, scaling: 1);
        Assert.HasCount(1500, ultraSpans);
        var capped = FilmstripCells.SelectRequestedFrames(ultraSpans, ClipTimeline.MaxVisibleThumbnails);
        Assert.HasCount(ClipTimeline.MaxVisibleThumbnails, capped);
        veryLong.Session.RequestVisibleThumbnails(capped);
        await Until(() => veryLong.Session.TimelineComplete && veryLong.Session.VisibleThumbnailsComplete, "1,500-frame visible pass never settled");
        Assert.IsLessThanOrEqualTo(ClipTimeline.MaxRetainedThumbnails, veryLong.Session.RetainedThumbnailsHeld);
        Assert.IsLessThanOrEqualTo(ClipTimeline.MaxRetainedThumbnails, veryLong.Session.PeakRetainedThumbnailsHeld);
        var distinctColors = capped.Select(frame => Convert.ToHexString(veryLong.Session.ThumbnailFor(frame)!.Pixels[..4])).Distinct().ToArray();
        Assert.HasCount(2, distinctColors, "even past the 1,024-cell cap, alternating clips surface both colors");
    }

    [TestMethod]
    public void FilmstripCacheDisposesEvictedReplacedAndDetachedBitmapsWithinPeakBound()
    {
        var created = 0;
        var disposed = 0;
        var failAfter = int.MaxValue;
        var frames = Enumerable.Range(0, 1500)
            .Select(i => new MediaFrame(4, 4, 20, new byte[4 * 4 * 4]))
            .ToArray();

        var livePeak = 0;
        var cache = new FilmstripCache<object>(
            maxEntries: 64,
            build: _ =>
            {
                if (created >= failAfter)
                {
                    return new Failure("Draw thumbnail", "clip", "out of memory");
                }

                created++;
                var live = created - disposed;
                if (live > livePeak)
                {
                    livePeak = live;
                }

                Assert.IsLessThanOrEqualTo(64, live, "evicted bitmaps must be disposed before allocating new ones");
                return Outcome<object>.Of(new object());
            },
            dispose: _ => disposed++);

        // Requesting > capacity caps live bitmaps to capacity and maps every span to a cached representative.
        var spans = FilmstripCells.VisibleSpans(1500, width: 1500, scaling: 1);
        var requested = FilmstripCells.SelectRequestedFrames(spans, 64);
        Assert.HasCount(64, requested);
        Assert.IsTrue(cache.Sync(requested.Select(i => frames[i]).ToArray()).Succeeded);
        Assert.AreEqual(64, cache.Count);
        Assert.AreEqual(64, cache.PeakCount);
        Assert.AreEqual(64, created - disposed);
        for (var i = 0; i < spans.Count; i++)
        {
            var rep = FilmstripCells.FrameForSpan(i, spans.Count, requested);
            Assert.IsNotNull(cache.Get(frames[rep]), $"span {i} maps to a cached bitmap");
        }

        // Resizing to a disjoint set evicts and disposes obsolete bitmaps BEFORE allocating new ones, never exceeding peak.
        var shifted = Enumerable.Range(10, 40).Select(i => frames[i]).ToArray();
        Assert.IsTrue(cache.Sync(shifted).Succeeded);
        Assert.AreEqual(40, cache.Count);
        Assert.AreEqual(64, cache.PeakCount);
        Assert.AreEqual(40, created - disposed, "obsolete bitmaps were disposed");

        // Allocation failure stops allocating without leaking previously evicted bitmaps.
        failAfter = created + 2;
        var failedSync = cache.Sync(Enumerable.Range(200, 10).Select(i => frames[i]).ToArray());
        Assert.IsFalse(failedSync.Succeeded);
        Assert.AreEqual(2, cache.Count);
        Assert.AreEqual(2, created - disposed);

        // Clear (session replacement / detach) disposes every remaining bitmap.
        cache.Clear();
        Assert.AreEqual(0, cache.Count);
        Assert.AreEqual(created, disposed, "every created bitmap was disposed");
        Assert.IsLessThanOrEqualTo(64, livePeak, "transient live count never exceeded capacity");
    }

    [TestMethod]
    public async Task SaveAsNewItemRetargetsTimelineVisibleReadsAndLeavesNoHandleOpenOnSource()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(1500, 16, 12));
        var session = clip.Session;
        var sourceOriginal = session.Edit.OriginalPath;
        await Until(() => session.TimelineComplete, "baseline pass never completed");

        // Start an in-flight visible pass on the source right before SaveAsNewItem so Retarget must cancel and drain it.
        var initialRequested = Enumerable.Range(0, 1024).ToArray();
        session.RequestVisibleThumbnails(initialRequested);
        var saved = await session.SaveAsNewItem();
        Assert.AreEqual(EditEnding.Continued, saved.Ending, saved.Failure?.Sentence);
        Assert.AreNotEqual(sourceOriginal, session.Edit.OriginalPath);

        // Keep an exclusive lock open on the source original throughout the new item's visible pass: proves both zero
        // handles remain on the source immediately after SaveAsNewItem AND subsequent visible reads open the new copy.
        using (new FileStream(sourceOriginal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var nextRequested = Enumerable.Range(476, 1024).ToArray();
            session.RequestVisibleThumbnails(nextRequested);
            await Until(() => session.VisibleThumbnailsComplete, "retargeted visible pass never completed");
            Assert.AreEqual("FFFFFFFF", Convert.ToHexString(session.ThumbnailFor(477)!.Pixels[..4]));
            Assert.AreEqual("000000FF", Convert.ToHexString(session.ThumbnailFor(1498)!.Pixels[..4]));
            Assert.AreEqual("FFFFFFFF", Convert.ToHexString(session.ThumbnailFor(1499)!.Pixels[..4]));
            Assert.IsNull(session.FramesFailure);
        }
    }

    [TestMethod]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task AHeldFileDuringVisiblePassNamesTheFailureWithoutTruncatingFramesAlreadyRead()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(512, 16, 12));
        var session = clip.Session;
        session.Pause();
        await Until(() => session.TimelineComplete, "baseline pass never completed");
        Assert.AreEqual(512, session.FrameCount);

        using (var held = new FileStream(session.Edit.OriginalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            held.Lock(0, long.MaxValue);
            try
            {
                session.RequestVisibleThumbnails(Enumerable.Range(0, 512).ToArray());
                await Until(() => session.VisibleThumbnailsComplete && session.FramesFailure is not null, "visible pass read failure was never named");
            }
            finally
            {
                held.Unlock(0, long.MaxValue);
            }
        }

        Assert.AreEqual(512, session.FrameCount, "a visible-pass read failure does not truncate frames already read");
        Assert.IsNotNull(session.FramesFailure);
        Assert.AreEqual(ImageStash.Files.HeldFileRetry.HeldReason, session.FramesFailure.Reason);
    }

    [TestMethod]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task AHeldFileVisiblePassFailureSettlesOnceWhenChangedReRequestsTheSameVisibleFrames()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(512, 16, 12));
        var session = clip.Session;
        try
        {
            session.Pause();
            await Until(() => session.TimelineComplete && !session.Estimating, "baseline pass never completed");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(10));

            var requested = Enumerable.Range(0, 512).ToArray();
            var changedCount = 0;
            Failure? firstFailure = null;
            var failureChanged = false;
            void OnChanged()
            {
                Interlocked.Increment(ref changedCount);
                session.RequestVisibleThumbnails(requested);
                if (session.FramesFailure is { } current)
                {
                    var recorded = Interlocked.CompareExchange(ref firstFailure, current, null) ?? current;
                    if (!ReferenceEquals(recorded, current))
                    {
                        Volatile.Write(ref failureChanged, true);
                    }
                }
            }

            using (var held = new FileStream(session.Edit.OriginalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                held.Lock(0, long.MaxValue);
                session.Changed += OnChanged;
                try
                {
                    session.RequestVisibleThumbnails(requested);
                    await Until(() => session.VisibleThumbnailsComplete && session.FramesFailure is not null, "visible pass held failure never settled");
                    await session.Idle().WaitAsync(TimeSpan.FromSeconds(2));

                    var changedAfterSettle = Volatile.Read(ref changedCount);
                    Assert.IsTrue(session.VisibleThumbnailsComplete, "visible pass stays settled while request and path are unchanged");
                    Assert.IsLessThanOrEqualTo(2, changedAfterSettle, $"no unbounded retry burst (got {changedAfterSettle} Changed events)");
                    Assert.IsNotNull(firstFailure, "failure was observed via Changed");
                    Assert.IsFalse(Volatile.Read(ref failureChanged), "FramesFailure kept its single first failure");
                    Assert.AreSame(firstFailure, session.FramesFailure);
                    Assert.AreEqual(ImageStash.Files.HeldFileRetry.HeldReason, session.FramesFailure!.Reason);
                    Assert.AreEqual(512, session.FrameCount);

                    // Subsequent Filmstrip.Follow() calls (e.g. FrameChanged or Render) with the same frames do not restart the pass.
                    session.RequestVisibleThumbnails(requested);
                    Assert.IsTrue(session.VisibleThumbnailsComplete, "unchanged re-request does not restart a failed visible pass");
                    await session.Idle().WaitAsync(TimeSpan.FromSeconds(2));
                    Assert.AreEqual(changedAfterSettle, Volatile.Read(ref changedCount), "no further Changed bursts after settling");
                }
                finally
                {
                    session.Changed -= OnChanged;
                    held.Unlock(0, long.MaxValue);
                }
            }

            // Once the file is free and the strip's requested set changes (e.g. resize), a fresh visible pass succeeds.
            var resized = Enumerable.Range(0, 500).ToArray();
            session.RequestVisibleThumbnails(resized);
            await Until(() => session.VisibleThumbnailsComplete, "resized visible pass never completed after lock release");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual("FFFFFFFF", Convert.ToHexString(session.ThumbnailFor(1)!.Pixels[..4]));
        }
        finally
        {
            session.Dispose();
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task ImmediateVisiblePassFailuresSettleOnceWithoutRestartingWhenChangedReRequests()
    {
        var cases = new (string Name, Action<string, ScratchFolder> BreakFile, string ExpectedReason)[]
        {
            (
                "missing original",
                (originalPath, scratch) => File.Move(originalPath, scratch.File("moved-away.gif")),
                ImageStash.Files.HeldFileRetry.MissingReason),
            (
                "unreadable original",
                (originalPath, scratch) =>
                {
                    File.Move(originalPath, scratch.File("moved-original.gif"));
                    File.WriteAllBytes(originalPath, [0x47, 0x49, 0x46, 0x38, 0x39, 0x61]);
                },
                MediaDecoder.UnreadableReason),
            (
                "replaced original at same path",
                (originalPath, scratch) =>
                {
                    File.Move(originalPath, scratch.File("moved-replaced.gif"));
                    File.WriteAllBytes(originalPath, SyntheticClips.Alternating(4, 16, 12));
                },
                MediaDecoder.ChangedReason),
        };

        foreach (var (name, breakFile, expectedReason) in cases)
        {
            using var scratch = new ScratchFolder();
            using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(512, 16, 12));
            var session = clip.Session;
            try
            {
                session.Pause();
                await Until(() => session.TimelineComplete && !session.Estimating, $"{name}: baseline pass never completed");
                await session.Idle().WaitAsync(TimeSpan.FromSeconds(10));

                breakFile(session.Edit.OriginalPath, scratch);

                var requested = Enumerable.Range(0, 512).ToArray();
                var changedCount = 0;
                void OnChanged()
                {
                    Interlocked.Increment(ref changedCount);
                    session.RequestVisibleThumbnails(requested);
                }

                session.Changed += OnChanged;
                try
                {
                    session.RequestVisibleThumbnails(requested);
                    await Until(() => session.VisibleThumbnailsComplete && session.FramesFailure is not null, $"{name}: visible pass failure never settled");
                    await session.Idle().WaitAsync(TimeSpan.FromSeconds(2));

                    var changedAfterSettle = Volatile.Read(ref changedCount);
                    Assert.IsTrue(session.VisibleThumbnailsComplete, $"{name}: visible pass stays settled");
                    Assert.AreEqual(expectedReason, session.FramesFailure!.Reason, $"{name}: expected failure reason");
                    Assert.AreEqual(512, session.FrameCount, $"{name}: frames already read are not truncated");
                    Assert.IsLessThanOrEqualTo(2, changedAfterSettle, $"{name}: no unbounded retry burst (got {changedAfterSettle} Changed events)");

                    session.RequestVisibleThumbnails(requested);
                    Assert.IsTrue(session.VisibleThumbnailsComplete, $"{name}: unchanged re-request does not restart");
                    await session.Idle().WaitAsync(TimeSpan.FromSeconds(2));
                    Assert.AreEqual(changedAfterSettle, Volatile.Read(ref changedCount), $"{name}: no extra Changed events after settling");
                }
                finally
                {
                    session.Changed -= OnChanged;
                }
            }
            finally
            {
                session.Dispose();
                await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    [TestMethod]
    public async Task VisiblePassRetriesOnceWhenOriginalPathMovesUnderChangedReason()
    {
        using var clip = await AnimationInTheEditor.Open(SyntheticClips.Alternating(512, 16, 12));
        var session = clip.Session;
        string? oldPath = null;
        try
        {
            session.Pause();
            await Until(() => session.TimelineComplete && !session.Estimating, "baseline pass never completed");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(10));

            oldPath = session.Edit.OriginalPath;
            var renamed = await clip.Stash.Store!.Rename(clip.Clip, "moved");
            Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);
            // Place another valid picture at the old path so OpenOriginal sees ChangedReason and Reread follows UpdatePath.
            File.WriteAllBytes(oldPath, SyntheticClips.Alternating(4, 16, 12));

            var requested = Enumerable.Range(0, 512).ToArray();
            void OnChanged() => session.RequestVisibleThumbnails(requested);
            session.Changed += OnChanged;
            try
            {
                session.RequestVisibleThumbnails(requested);
                await Until(
                    () => session.VisibleThumbnailsComplete
                        && session.ThumbnailFor(1) is { } odd
                        && Convert.ToHexString(odd.Pixels[..4]) == "FFFFFFFF",
                    "visible pass never recovered via UpdatePath after original moved");
                await session.Idle().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.IsNull(session.FramesFailure, "moving the original path recovers without naming a failure");
            }
            finally
            {
                session.Changed -= OnChanged;
            }
        }
        finally
        {
            session.Dispose();
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            if (oldPath is not null && File.Exists(oldPath))
            {
                File.Delete(oldPath);
            }
        }
    }
}
