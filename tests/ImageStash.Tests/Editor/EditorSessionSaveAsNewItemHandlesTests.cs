using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// G26, G29, G35: Save as new item on an animated clip closes Item A's playback and timeline file handles immediately
/// while continuing playback and timeline reading on Item B's own original.
/// </summary>
[TestClass]
public sealed class EditorSessionSaveAsNewItemHandlesTests
{
    [TestMethod]
    public async Task SaveAsNewItemOnAnimatedClipReleasesItemAFileHandleAndContinuesPlayingItemB()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportFixture("cat", "animated.gif");
        var clock = new SteppedClock();
        using var session = await Open(stash, itemA, time: clock);
        await Until(() => session.TimelineComplete, "timeline never finished");

        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 2, 2), HideKind.Black, null)]), 0);
        var saved = await session.SaveAsNewItem();

        Assert.AreEqual(EditEnding.Continued, saved.Ending, saved.Failure?.ToString());
        Assert.IsNotNull(saved.Item);
        Assert.AreNotEqual(itemA.Id, saved.Item.Id);
        Assert.AreEqual(saved.Item.Id, session.Item.Id);

        // Immediately after SaveAsNewItem returns, Item A must have zero open handles from FramePlayer/ClipTimeline:
        // both FileShare.None open and replacing File.Move(..., itemA.FilePath, overwrite: true) must succeed.
        using (var exclusive = new FileStream(itemA.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsGreaterThan(0, exclusive.Length);
        }

        var replacement = Path.Combine(stash.Folder.Root, ".work", "replace-a.gif");
        Directory.CreateDirectory(Path.GetDirectoryName(replacement)!);
        File.Copy(itemA.FilePath, replacement, overwrite: true);
        File.Move(replacement, itemA.FilePath, overwrite: true);

        // Item B continues playing and reading its own original even after Item A was replaced.
        Assert.IsTrue(session.Playing, "Item B keeps playing after Save as new item");
        var startFrame = session.FrameIndex;
        await Until(() => clock.NextDue is not null, "Item B's player never armed its next frame");
        clock.Advance(TimeSpan.FromMilliseconds(350));
        await Until(() => session.FrameIndex != startFrame, "Item B never advanced to its next frame");
        Assert.IsNull(session.FramesFailure);
    }

    [TestMethod]
    public async Task SaveAsNewItemWhileTimelineIsReadingReleasesItemAAndFinishesTimelineOnItemB()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportPicture("long", "long.gif", SyntheticClips.Long(1000, 16, 12));
        using var session = await Open(stash, itemA);

        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]), 0);
        var saved = await session.SaveAsNewItem();

        Assert.AreEqual(EditEnding.Continued, saved.Ending, saved.Failure?.ToString());
        Assert.IsNotNull(saved.Item);
        Assert.AreNotEqual(itemA.Id, saved.Item.Id);

        // Item A's handle is closed immediately even when ClipTimeline was still reading when SaveAsNewItem ran.
        using (var exclusive = new FileStream(itemA.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsGreaterThan(0, exclusive.Length);
        }

        await Until(() => session.TimelineComplete, "retargeted timeline on Item B never finished");
        Assert.HasCount(1000, session.FrameTimes);
        Assert.HasCount(ClipTimeline.MaxThumbnails, session.Thumbnails);
        Assert.IsNull(session.FramesFailure);
    }

    [TestMethod]
    public async Task ConcurrentRereadOnAnimatedClipOverlappingSaveAsNewItemKeepsTimelineAndEditOnNewItem()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(5) };
        var store = await stash.OpenCleanly();
        var clipBytes = SyntheticClips.Alternating(512, 16, 12);
        var itemA = await stash.ImportPicture("cat", "cat.gif", clipBytes);
        var sourceRow = EditedItems.Row(stash, itemA.Id);
        using var session = await Open(stash, itemA);
        session.Pause();
        await Until(() => session.TimelineComplete && !session.Estimating, "baseline timeline never finished");
        await session.Idle().WaitAsync(TimeSpan.FromSeconds(10));

        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]), 0);

        // Start a Reread for Item A and pause its continuation until Save as new item has retargeted the complete timeline to Item B.
        var (staleReread, deferred) = await StartHeldReread(stash, session);

        var continued = await session.SaveAsNewItem();
        Assert.AreEqual(EditEnding.Continued, continued.Ending, continued.Failure?.Sentence);
        var itemB = continued.Item!;
        Assert.AreNotEqual(itemA.Id, itemB.Id);

        deferred.Flush();
        await staleReread;

        Assert.AreEqual(itemB.Id, session.Item.Id, "stale Reread must not revert Edit to Item A (G26)");

        // Replace Item A's file on disk with different bytes: if stale Reread repointed timeline back to Item A,
        // requesting visible frames fails with ChangedReason instead of reading Item B's copy.
        var otherGif = SyntheticClips.Alternating(4, 16, 12);
        File.WriteAllBytes(itemA.FilePath, otherGif);

        session.RequestVisibleThumbnails(Enumerable.Range(0, 512).ToArray());
        await Until(
            () => session.VisibleThumbnailsComplete
                && session.ThumbnailFor(1) is { } odd
                && Convert.ToHexString(odd.Pixels[..4]) == "FFFFFFFF",
            "retargeted timeline must read distinct visible frames from Item B, not reverted Item A (G22, G26)");
        await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNull(session.FramesFailure, "timeline kept Item B's original path without hitting Item A");

        // Saving again must update Item B and leave Item A's stored row untouched.
        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 6, 6), HideKind.Black, null)]), 0);
        var finalLayers = session.Layers;
        var saved = await session.Save();
        Assert.AreEqual(EditEnding.Saved, saved.Ending, saved.Failure?.Sentence);
        Assert.AreEqual(itemB.Id, saved.Item!.Id);
        Assert.AreEqual(finalLayers, (await EditedItems.ForEdit(store, itemB.Id)).Layers);
        Assert.AreEqual(sourceRow, EditedItems.Row(stash, itemA.Id));
    }

    [TestMethod]
    public async Task VisiblePassRenameRecoveryDuringSaveAsNewItemDoesNotContaminateNewItem()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var originalBytes = SyntheticClips.Alternating(512, 16, 12);
        var itemA = await stash.ImportPicture("cat", "cat.gif", originalBytes);
        var ui = new DeferredSyncContext();
        var edit = await EditedItems.ForEdit(stash.Store!, itemA.Id);
        var opening = DeferredSyncContext.RunStartingOn(ui, () =>
            EditorSession.Open(stash.Store!, edit, ImageStash.Media.FinishedPicture.Render, new ColorChoices(), TestStash.ShortRetry));
        var opened = await ui.CompleteAsync(opening);
        Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
        using var session = opened.Value!;
        try
        {
            session.Pause();
            await Until(() => session.TimelineComplete && !session.Estimating, "baseline timeline never finished");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(10));
            ui.Flush();

            // Trigger a visible-pass ChangedReason failure on Item A whose rename-recovery Reread sees no rename and
            // queues FramesFailed onto the UI context; restore Item A's bytes before Save as new item switches to Item B.
            File.WriteAllBytes(itemA.FilePath, SyntheticClips.Alternating(4, 16, 12));
            ui.ResetPosted();
            session.RequestVisibleThumbnails(Enumerable.Range(0, 512).ToArray());
            await ui.Posted.WaitAsync(TimeSpan.FromSeconds(5));

            File.WriteAllBytes(itemA.FilePath, originalBytes);
            session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]), 0);

            var continued = await session.SaveAsNewItem();
            Assert.AreEqual(EditEnding.Continued, continued.Ending, continued.Failure?.Sentence);
            var itemB = continued.Item!;
            Assert.AreNotEqual(itemA.Id, itemB.Id);

            // Pumping the stale UI callback queued by Item A's visible-pass recovery must not fail Item B.
            ui.Flush();

            await Until(
                () => session.VisibleThumbnailsComplete
                    && session.ThumbnailFor(1) is { } odd
                    && Convert.ToHexString(odd.Pixels[..4]) == "FFFFFFFF",
                "new item B must load distinct visible frames cleanly");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            ui.Flush();

            Assert.AreEqual(itemB.Id, session.Item.Id);
            Assert.IsNull(session.FramesFailure, "Item A's visible-pass rename recovery must not fail or revert Item B (G26, G35)");
        }
        finally
        {
            session.Dispose();
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task SaveAsNewItemRestartsFailedBaselineTimelineEvenBeforeUiFailureCallbackRuns()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(5) };
        var store = await stash.OpenCleanly();
        var itemA = await stash.ImportFixture("cat", "animated.gif");
        var ui = new DeferredSyncContext();
        var edit = await EditedItems.ForEdit(store, itemA.Id);

        // Rename Item A so its real original moves to moved.gif while edit still points at cat.gif, then place a
        // temporary copy at cat.gif so FirstFrame succeeds and remove it before ClipTimeline opens the baseline pass.
        var renamed = await store.Rename(itemA, "moved");
        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);
        var stalePath = edit.OriginalPath;
        File.Copy(renamed.Value!.FilePath, stalePath);
        EditorSession? session = null;
        try
        {
            var opening = DeferredSyncContext.RunStartingOn(ui, () =>
                EditorSession.Open(store, edit, ImageStash.Media.FinishedPicture.Render, new ColorChoices(), TimeSpan.Zero));
            // Wait for FirstFrame to open and post continuation; remove the temporary copy at stalePath BEFORE
            // EditorSession's constructor starts ClipTimeline on stalePath, so baseline fails immediately with 0 frames.
            await ui.Posted.WaitAsync(TimeSpan.FromSeconds(5));
            File.Delete(stalePath);
            var opened = await ui.CompleteAsync(opening);
            Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
            session = opened.Value!;
            session.Pause();

            // Wait until baseline completes with failure and queues its FramesFailed callback onto ui (still unflushed!).
            await Until(() => session.TimelineComplete, "failed baseline never settled");
            await ui.Posted.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsNull(session.FramesFailure, "baseline failure callback has not run on the UI context yet");
            Assert.IsEmpty(session.FrameTimes, "failed baseline left zero frame times");

            // SaveAsNewItem rereads moved.gif, creates copy B, and must restart the failed baseline timeline on B.
            session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 2, 2), HideKind.Black, null)]), 0);
            var continued = await session.SaveAsNewItem();
            Assert.AreEqual(EditEnding.Continued, continued.Ending, continued.Failure?.Sentence);

            // Pumping the old baseline failure callback must not contaminate B, and B's restarted timeline must populate.
            ui.Flush();
            await Until(() => session.TimelineComplete && session.FrameTimes.Count > 0, "restarted timeline on copy B never populated (G22, G26)");
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            ui.Flush();

            Assert.IsNull(session.FramesFailure, "old failed baseline callback must not fail copy B (G26, G35)");
            Assert.IsNotEmpty(session.FrameTimes, "copy B must have its full filmstrip frame times (G22)");
        }
        finally
        {
            if (session is not null)
            {
                session.Dispose();
                await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));
            }

            if (File.Exists(stalePath))
            {
                File.Delete(stalePath);
            }
        }
    }
}
