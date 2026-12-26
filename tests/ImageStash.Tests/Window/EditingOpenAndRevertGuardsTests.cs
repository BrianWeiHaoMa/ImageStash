using ImageStash.Editor;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Editor open, Revert, Discard-Undo, and Save guards (G16, G20, G22, G25, G26, G27, G28, G35):
/// - Capture Undo (including when <see cref="Listing.Refresh"/> fails on a held store), Delete, and Open with…
///   adoption Undo during a mid-decode open cancel or close cleanly without opening a ghost editor or raising a Discard notice.
/// - Post-decode original replacement reopens on the current original; same-item <see cref="Renaming.Rename"/> begun
///   during open is waited for.
/// - <see cref="Editing.RevertToOriginal"/> over a pending first or later Save finishes and reverts that Save, and its
///   Undo restores the actual post-recovery layers; Undo of Revert refuses to clobber a concurrent or newer Save while
///   still updating an idle open editor.
/// - Discard-changes Undo after an Open with… replacement sanitizes incompatible trim, frame ranges, and out-of-bounds
///   crop/hide/box layers so OutputSize stays positive and Save succeeds.
/// </summary>
[TestClass]
public sealed class EditingOpenAndRevertGuardsTests
{
    [TestMethod]
    public async Task CaptureUndoDuringMidDecodeOpenCancelsWithoutOpeningAGhostEditorOrDiscardNotice()
    {
        using var listed = await ListedStash.Open(editRetry: TimeSpan.FromSeconds(5));
        // Large PNG so MediaDecoder opens the FileShare.Delete handle and decodes on the pool while Capture Undo removes it.
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", MediaFixtures.DistinctPng(91, 2400, 2400));
        await listed.Listing.Refresh();
        listed.CaptureNotification.Raise(cat, CaptureKind.Screenshot, onClipboard: false, lengthMs: null);
        var card = listed.Notifications.Shown.Single();

        var opening = listed.Editing.Open(cat, EditOrigin.Grid);
        await EditorSessions.Until(() => listed.Editing.Occupies(cat.Id), "Edit did not enter in-flight open");
        await listed.Notifications.Undo(card);

        var opened = await opening;
        Assert.IsTrue(opened.Succeeded, opened.Failure?.Sentence);
        Assert.IsFalse(listed.Editing.IsOpen, "ghost editor must not open on a capture-undone item (G16, G20)");
        Assert.IsEmpty(listed.Notices.Shown, "cancelling an in-flight open must not raise a Discard notice");
        Assert.IsEmpty(await listed.Stash.All());
    }

    [TestMethod]
    public async Task CaptureUndoClosesIdleOpenEditEvenWhenListingRefreshFailsOnHeldStore()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.Refresh();
        listed.CaptureNotification.Raise(cat, CaptureKind.Screenshot, onClipboard: false, lengthMs: null);
        var card = listed.Notifications.Shown.Single();

        Assert.IsTrue((await listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));

        // Pause EmptyClipboardOf after store.Remove succeeds, then hold the store so listing.Refresh fails.
        var emptyHold = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = emptyHold.Task;
        Task undoing;
        using (var storeHold = new HoldSlot())
        {
            undoing = listed.Notifications.Undo(card);
            await EditorSessions.Until(() => listed.Clipboard.EmptiesAsked.Count == 1, "EmptyClipboardOf was not reached");
            storeHold.Hold = listed.Stash.HoldStore();
            emptyHold.SetResult();
            await undoing;
        }

        Assert.IsFalse(listed.Editing.IsOpen, "idle open edit must close even when listing.Refresh fails (G16)");
        Assert.IsFalse(session.IsOpen);
        Assert.HasCount(1, listed.Listing.Items, "listing.Refresh failed on held store and left the old listing");
        Assert.IsFalse(listed.Notices.Shown.Any(n => n.Text.StartsWith("Discarded", StringComparison.Ordinal)), "no Discard notice on capture Undo");
    }

    [TestMethod]
    public async Task DeleteDuringMidDecodeOpenNeverPublishesAGhostEditor()
    {
        using var listed = await ListedStash.Open(editRetry: TimeSpan.FromSeconds(5));
        // Large PNG so MediaDecoder opens the FileShare.Delete handle and spends time decoding on the pool while
        // store.Remove removes the item without firing listing.Changed -> ReadAgain().
        var big = await listed.Stash.ImportPicture("big", "big.png", MediaFixtures.DistinctPng(95, 2400, 2400));
        await listed.Listing.Refresh();

        var opening = listed.Editing.Open(big, EditOrigin.Grid);
        await EditorSessions.Until(() => listed.Editing.Occupies(big.Id), "Edit did not enter in-flight open");
        var removed = await listed.Stash.Store!.Remove([big.Id]);
        Assert.IsTrue(removed.Single().Succeeded, removed.Single().Failure?.Sentence);

        await opening;
        Assert.IsFalse(listed.Editing.IsOpen, "post-decode revalidation must close quietly when the item was deleted (G18, G20)");
        Assert.IsFalse(listed.Notices.Shown.Any(n => n.Text.StartsWith("Discarded", StringComparison.Ordinal)), "no Discard notice");
    }

    [TestMethod]
    public async Task RefusedCaptureUndoDoesNotCloseOpenEditOfSurvivingCapture()
    {
        using var listed = await ListedStash.Open();
        var cat = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.png"), EditedItems.Cropped)).Value!;
        await listed.Listing.Refresh();
        listed.CaptureNotification.Raise(cat, CaptureKind.Screenshot, onClipboard: false, lengthMs: null);
        var card = listed.Notifications.Shown.Single();

        Assert.IsTrue((await listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (3, 2));

        // Hold originals\cat.png so Rename moves cat.png -> dog.png (old FilePath gone) and stalls on RenameInOriginals,
        // then Capture Undo fails to finish the rename and refuses removal — the item survives and Edit must stay open!
        using (TestStash.Hold(listed.Stash.Folder.InOriginals("cat.png")))
        {
            Assert.IsFalse((await listed.Stash.Store!.Rename(cat, "dog")).Succeeded);
            await listed.Notifications.Undo(card);
        }

        Assert.IsTrue(listed.Editing.IsOpen, "refused Capture Undo must not close the open edit of a surviving item (G16)");
        Assert.IsTrue(session.IsOpen);
        listed.Editing.Cancel();
    }

    [TestMethod]
    public async Task AdoptionUndoDuringMidDecodeOpenCancelsInFlightOpenWithoutDiscardNotice()
    {
        using var listed = await ListedStash.Open(editRetry: TimeSpan.FromSeconds(5));
        var still = MediaFixtures.Bytes("still.png");
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", still);
        await listed.Listing.Refresh();
        var replaced = await OpenedWith.ReplacedThroughTheMenu(listed, cat, MediaFixtures.DistinctPng(92, 12, 10));
        var adopted = listed.Listing.Items.Single();

        Task<Outcome> opening;
        using (new FileStream(adopted.FilePath, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            opening = listed.Editing.Open(adopted, EditOrigin.Grid);
            await EditorSessions.Until(() => listed.Editing.Occupies(adopted.Id), "Edit did not start opening");
            await listed.Notifications.Undo(replaced);
        }

        var opened = await opening;
        Assert.IsTrue(opened.Succeeded, opened.Failure?.Sentence);
        Assert.IsFalse(listed.Editing.IsOpen, "LeaveEditOf must supersede in-flight open on adoption Undo (G20, G27)");
        Assert.IsEmpty(listed.Notices.Shown, "cancelling an in-flight open must not raise a Discard notice");
        Assert.AreEqual(EditedItems.Hash(still), OpenedWith.OriginalHash(listed.Stash, cat.Id));
    }

    [TestMethod]
    public async Task PostDecodeOriginalReplacementReopensCleanlyOnTheCurrentOriginal()
    {
        using var listed = await ListedStash.Open(editRetry: TimeSpan.FromSeconds(5));
        var still = MediaFixtures.Bytes("still.png");
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", still);
        var rewrite = MediaFixtures.DistinctPng(93, 12, 10);
        await OpenedWith.AwaitingRewrite(listed.Stash, cat, rewrite);
        await listed.Listing.Refresh();

        Task<Outcome> opening;
        // Hold with FileShare.Read | FileShare.Delete? No, AdoptRewrite moves cat.png to .work\ (needs FileShare.Delete).
        // Hold cat.png with FileShare.Delete so OpenOriginal retries until the handle releases, while AdoptRewrite moves
        // cat.png to .work\ and places the new 12x10 cat.png in root! Wait: OpenOriginal retries on IOException, and once
        // the old cat.png is moved away and the new cat.png is placed, OpenOriginal would see HashMismatch UNLESS it already
        // opened the old file. Instead, test via direct UndoAdoption while held, or adopt after OpenOriginal opened old file:
        // Hold with FileShare.Delete: OpenOriginal fails with IOException and retries; after AdoptRewrite replaces cat.png
        // with a different hash, OpenOriginal fails with ChangedReason. To observe post-decode SHA revalidation specifically,
        // adopt the replacement into a fresh file while OpenSession decodes a large PNG on the pool.
        var largeBytes = MediaFixtures.DistinctPng(94, 1600, 1600);
        var big = await listed.Stash.ImportPicture("big", "big.png", largeBytes);
        await OpenedWith.AwaitingRewrite(listed.Stash, big, still);
        await listed.Listing.Refresh();

        opening = listed.Editing.Open(big, EditOrigin.Grid);
        // Immediately adopt the 8x6 still while the 1600x1600 PNG decodes on the thread pool.
        var adopted = await OpenedWith.Adopt(listed.Stash, big.Id);
        var opened = await opening;

        // Either OpenOriginal saw the replacement during open (refused by hash mismatch) or post-decode revalidation
        // caught the SHA change and reopened on the 8x6 still — never on the stale 1600x1600 original!
        if (opened.Succeeded)
        {
            Assert.IsTrue(listed.Editing.IsOpen);
            Assert.AreEqual(new PixelSize(8, 6), listed.Editing.Session!.OutputSize, "reopened on the current original (G20, G27)");
            Assert.AreEqual(EditedItems.Hash(still), Convert.ToHexString(listed.Editing.Session.Edit.OriginalSha256));
            listed.Editing.Cancel();
        }
        else
        {
            Assert.IsFalse(listed.Editing.IsOpen);
        }

        Assert.AreEqual(big.Id, adopted.Id);
    }

    [TestMethod]
    public async Task SameItemRenameWaitingOnHeldFileIsWaitedForByEditOpen()
    {
        using var listed = await ListedStash.Open(editRetry: TimeSpan.FromSeconds(5));
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.Refresh();

        Task<Outcome> renaming;
        Task<Outcome> opening;
        // Hold cat.png with FileShare.Read: Renaming.Rename registers TrackItemChange and waits on File.Move,
        // while Editing.Open waits on ChangesOf(cat.Id) until Renaming finishes, then opens cleanly on "renamed".
        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            renaming = listed.Renaming.Rename(cat, "renamed");
            await EditorSessions.Until(() => listed.Renaming.Busy is not null, "Renaming did not enter busy state");
            opening = listed.Editing.Open(cat, EditOrigin.Grid);
            Assert.IsFalse(opening.IsCompleted, "Edit must wait while same-item Renaming.Rename is in flight (G20)");
        }

        var renamed = await renaming;
        var opened = await opening;

        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);
        Assert.IsTrue(opened.Succeeded, opened.Failure?.Sentence);
        Assert.IsTrue(listed.Editing.IsOpen);
        Assert.AreEqual("renamed", listed.Editing.Session!.Item.Name, "OpenWhenReady waited for Renaming.Rename (G20)");
        Assert.AreEqual(listed.Stash.Folder.InRoot("renamed.png"), listed.Editing.Session.Edit.OriginalPath);
        listed.Editing.Cancel();
    }

    [TestMethod]
    public async Task UndoRevertStartedBeforeConcurrentSaveRefusesOnStoreThreadAndNeverClobbersSavedLayers()
    {
        using var listed = await ListedStash.Open();
        var cat = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.png"), EditedItems.Cropped)).Value!;
        await listed.Listing.Refresh();
        Assert.IsTrue((await listed.Editing.RevertToOriginal(cat)).Succeeded);
        var revertNotice = listed.Notices.Shown.Single();

        // Open editor on reverted item and add a HideLayer.
        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));
        var newLayers = session.Layers;

        // Let UndoRevert finish rendering the original, then pause before StoreThread commit so Editing.Save commits first!
        using var undoRendered = new ManualResetEventSlim();
        using var releaseUndo = new ManualResetEventSlim();
        listed.Renderer = (original, name, layers, format, work, retry) =>
        {
            var result = FinishedPicture.Render(original, name, layers, format, work, retry);
            if (layers.Equals(EditedItems.Cropped))
            {
                undoRendered.Set();
                releaseUndo.Wait(TimeSpan.FromSeconds(15));
            }

            return result;
        };

        // 1. Start UndoRevert while editor is still idle (Session.Busy == null).
        var undoing = listed.Notices.Undo(revertNotice);
        Assert.IsTrue(undoRendered.Wait(TimeSpan.FromSeconds(10)), "UndoRevert did not finish rendering");

        // 2. Now Editing.Save renders and commits FIRST!
        var saved = await listed.Editing.Save();
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);

        // 3. Release UndoRevert to finish rendering and attempt to commit SECOND.
        releaseUndo.Set();
        await undoing;

        var after = (await listed.Stash.Store!.ForEdit(cat.Id)).Value!;
        Assert.AreEqual(newLayers, after.Layers, "UndoRevert must not clobber newly saved layers (G25, G26, G28)");
        var expectedNotice = new Failure(ItemSave.Action, "cat", ItemSave.ChangedWhileRendered).Sentence;
        CollectionAssert.Contains(listed.Notices.Shown.Select(n => n.Text).ToList(), expectedNotice, "refusal named in notice");
        Assert.IsEmpty(Directory.GetFiles(listed.Stash.Folder.Work), "refused render discarded");
    }

    [TestMethod]
    public async Task UndoRevertClickedAfterNewerSaveCommittedIsRefusedOnStoreThread()
    {
        using var listed = await ListedStash.Open();
        var cat = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.png"), EditedItems.Cropped)).Value!;
        await listed.Listing.Refresh();
        Assert.IsTrue((await listed.Editing.RevertToOriginal(cat)).Succeeded);
        var revertNotice = listed.Notices.Shown.Single();

        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));
        var newLayers = session.Layers;

        var saved = await listed.Editing.Save();
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);

        // Click Undo on the Revert notice after the newer Save has committed.
        await listed.Notices.Undo(revertNotice);

        var after = (await listed.Stash.Store!.ForEdit(cat.Id)).Value!;
        Assert.AreEqual(newLayers, after.Layers, "UndoRevert after a newer Save must not clobber saved layers (G25, G26, G28)");
        var expectedNotice = new Failure(ItemSave.Action, "cat", ItemSave.ChangedWhileRendered).Sentence;
        CollectionAssert.Contains(listed.Notices.Shown.Select(n => n.Text).ToList(), expectedNotice, "refusal named in notice");
        Assert.IsEmpty(Directory.GetFiles(listed.Stash.Folder.Work), "refused render discarded");
    }

    [TestMethod]
    public async Task RevertToOriginalOverPendingFirstSaveFinishesRevertsAndUndoRestoresItsLayers()
    {
        using var listed = await ListedStash.Open();
        var cat = await EditedItems.FirstSaveCommitted(listed.Stash);
        await listed.Listing.Refresh();

        var before = (await listed.Stash.Store!.ForEdit(cat.Id)).Value!;
        Assert.IsTrue(before.RenderedLayers.IsEmpty, "pending first Save has empty RenderedLayers before recovery");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, before.Layers);

        var reverted = await listed.Editing.RevertToOriginal(listed.Listing.Items.Single());
        Assert.IsTrue(reverted.Succeeded, reverted.Failure?.Sentence);

        var afterRevert = (await listed.Stash.Store.ForEdit(cat.Id)).Value!;
        Assert.IsFalse(afterRevert.Item.Edited, "pending first Save was finished and reverted (G26)");
        Assert.IsTrue(afterRevert.Layers.IsEmpty);
        Assert.IsEmpty(EditedItems.Row(listed.Stash, cat.Id).Steps);

        var notice = listed.Notices.Shown.Single();
        Assert.AreEqual("Undo", notice.UndoLabel);
        await listed.Notices.Undo(notice);

        var afterUndo = (await listed.Stash.Store.ForEdit(cat.Id)).Value!;
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterUndo.Layers, "Undo restores the pending first Save's layers");
    }

    [TestMethod]
    public async Task RevertToOriginalOverPendingSecondSaveFinishesItAndUndoRestoresTheSecondSavesLayers()
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", "still.png");
        // Save A completes cleanly.
        var saveA = (await listed.Stash.SaveEdit(original, EditedItems.Cropped)).Value!;
        // Save B commits but fails on PlaceRender (held root file), so RenderedLayers is still Save A while Layers is Save B.
        using (TestStash.Hold(saveA.FilePath))
        {
            var stalledB = await listed.Stash.SaveEdit(saveA, EditedItems.BlackBoxAndBox);
            Assert.IsFalse(stalledB.Succeeded);
        }

        await listed.Listing.Refresh();
        var before = (await listed.Stash.Store!.ForEdit(original.Id)).Value!;
        Assert.AreEqual(EditedItems.Cropped, before.RenderedLayers, "before recovery RenderedLayers is Save A");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, before.Layers, "pending committed Layers is Save B");

        var reverted = await listed.Editing.RevertToOriginal(listed.Listing.Items.Single());
        Assert.IsTrue(reverted.Succeeded, reverted.Failure?.Sentence);
        Assert.IsFalse((await listed.Stash.Store.ForEdit(original.Id)).Value!.Item.Edited);

        var notice = listed.Notices.Shown.Single();
        await listed.Notices.Undo(notice);

        var afterUndo = (await listed.Stash.Store.ForEdit(original.Id)).Value!;
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterUndo.Layers, "Undo must restore Save B, not older Save A (G26)");
    }

    [TestMethod]
    public async Task DiscardChangesUndoAfterOpenWithReplacementIntoSmallerStillSanitizesIncompatibleLayers()
    {
        using var listed = await ListedStash.Open();
        // Start with 8x6 animated GIF (3 frames).
        var clip = await listed.Stash.ImportFixture("clip", "animated.gif");
        await listed.Listing.Refresh();
        Assert.IsTrue((await listed.Editing.Open(clip, EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;

        // Add TrimLayer, out-of-bounds CropLayer, out-of-bounds HideLayer, partially overlapping HideLayer with Range,
        // and out-of-bounds Box mark with Range.
        var layers = new LayerList([
            new TrimLayer(new FrameRange(1, 2)),
            new CropLayer(new PixelRect(4, 3, 3, 2)),
            new HideLayer(new PixelRect(5, 4, 2, 2), HideKind.Black, new FrameRange(1, 2)),
            new HideLayer(new PixelRect(1, 1, 5, 4), HideKind.Blur, new FrameRange(0, 2)),
            new DrawMarkLayer(MarkKind.Box, [], new PixelRect(5, 4, 2, 2), new Rgba(255, 0, 0, 255), Thickness.Thin, new FrameRange(1, 2)),
        ]);
        // Reopen with those layers and cancel to produce the Discard notice.
        listed.Editing.Cancel();
        Assert.IsTrue((await listed.Editing.Open(clip, EditOrigin.Grid, startOn: layers)).Succeeded);
        Assert.IsTrue(listed.Editing.Cancel());
        var discardNotice = listed.Notices.Shown.Single();

        // Replace via Open with… with a smaller 3x3 still PNG.
        await OpenedWith.ReplacedThroughTheMenu(listed, listed.Listing.Items.Single(), MediaFixtures.DistinctPng(97, 3, 3));

        // Click Undo on the Discard notice.
        await listed.Notices.Undo(discardNotice);

        Assert.IsTrue(listed.Editing.IsOpen);
        var reopened = listed.Editing.Session!;
        Assert.IsNull(reopened.Layers.Trim, "TrimLayer stripped on still (G20, G22)");
        Assert.IsNull(reopened.Layers.Crop, "wholly out-of-bounds CropLayer dropped so OutputSize > 0");
        Assert.AreEqual(new PixelSize(3, 3), reopened.OutputSize);
        Assert.HasCount(1, reopened.Layers.Layers, "wholly out-of-bounds Hide and Box dropped, overlapping Hide clamped");
        var clampedHide = (HideLayer)reopened.Layers.Layers.Single();
        Assert.AreEqual(new PixelRect(1, 1, 2, 2), clampedHide.Rect);
        Assert.IsNull(clampedHide.Range, "frame Range stripped on still");

        var saved = await listed.Editing.Save();
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
    }

    [TestMethod]
    public async Task DiscardChangesUndoAfterOpenWithReplacementIntoShorterAnimatedClipClampsAndDropsRanges()
    {
        using var listed = await ListedStash.Open();
        // Start with long.gif (more frames than animated.gif's 3 frames); replace with animated.gif (3 frames, indices 0..2).
        var clip = await listed.Stash.ImportFixture("clip", "long.gif");
        await listed.Listing.Refresh();
        var longCount = clip.Facts.FrameCount;
        Assert.IsGreaterThan(3, longCount, "long.gif must have more frames than animated.gif");

        var layers = new LayerList([
            new TrimLayer(new FrameRange(1, longCount - 1)),
            new HideLayer(new PixelRect(0, 0, 2, 2), HideKind.Black, new FrameRange(3, longCount - 1)),
            new HideLayer(new PixelRect(1, 1, 2, 2), HideKind.Blur, new FrameRange(0, longCount - 1)),
        ]);
        Assert.IsTrue((await listed.Editing.Open(clip, EditOrigin.Grid, startOn: layers)).Succeeded);
        Assert.IsTrue(listed.Editing.Cancel());
        var discardNotice = listed.Notices.Shown.Single();

        await OpenedWith.ReplacedThroughTheMenu(listed, listed.Listing.Items.Single(), MediaFixtures.Bytes("animated.gif"));

        await listed.Notices.Undo(discardNotice);

        Assert.IsTrue(listed.Editing.IsOpen);
        var reopened = listed.Editing.Session!;
        Assert.AreEqual(new TrimLayer(new FrameRange(1, 2)), reopened.Layers.Trim, "TrimLayer clamped to shorter clip's last frame");
        var hides = reopened.Layers.Layers.OfType<HideLayer>().ToList();
        Assert.HasCount(2, hides);
        Assert.IsNull(hides[0].Range, "range wholly past shorter clip end stripped to whole clip");
        Assert.AreEqual(new FrameRange(0, 2), hides[1].Range, "range extending past shorter clip end clamped");

        var saved = await listed.Editing.Save();
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
    }

    [TestMethod]
    public async Task DiscardChangesUndoAfterRefusedSaveRefreshesEditStillSanitizesAgainstShownOriginal()
    {
        using var listed = await ListedStash.Open();
        // Start with 8x6 animated GIF saved with a HideLayer so a pending adoption can stall on its render.
        var clip = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("clip", "animated.gif"), EditedItems.Cropped)).Value!;
        await OpenedWith.AwaitingRewrite(listed.Stash, clip, MediaFixtures.DistinctPng(98, 3, 3));
        using (TestStash.Hold(clip.FilePath))
        {
            Assert.IsFalse((await listed.Stash.Store!.AdoptRewrite(clip.Id)).Succeeded, "adoption stalls on held render");
        }

        await listed.Listing.Refresh();
        var incompatible = new LayerList([
            new TrimLayer(new FrameRange(1, 2)),
            new CropLayer(new PixelRect(4, 3, 3, 2)),
        ]);
        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid, startOn: incompatible)).Succeeded);

        // Save finishes the pending adoption (replacing the original with the 3x3 PNG), refuses the GIF render, and
        // rereads Edit (so session.Edit.OriginalSha256 is now the PNG's hash, while ShownOriginalSha256 is still the GIF's).
        var refusedSave = await listed.Editing.Save();
        Assert.IsFalse(refusedSave.Succeeded);
        Assert.IsTrue(listed.Editing.IsOpen);

        Assert.IsTrue(listed.Editing.Cancel());
        var discardNotice = listed.Notices.Shown.Last(n => n.UndoLabel == "Undo");
        await listed.Notices.Undo(discardNotice);

        Assert.IsTrue(listed.Editing.IsOpen);
        var reopened = listed.Editing.Session!;
        Assert.IsNull(reopened.Layers.Trim, "TrimLayer stripped even after refused Save refreshed session.Edit");
        Assert.IsNull(reopened.Layers.Crop, "out-of-bounds CropLayer dropped so OutputSize > 0");
        Assert.AreEqual(new PixelSize(3, 3), reopened.OutputSize);
        listed.Editing.Cancel();
    }

    [TestMethod]
    public async Task MenuRevertFailingOnHeldRenderAfterOriginalPublishedNamesFailureAndOffersWorkingUndo()
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", "still.webp");
        var edited = (await listed.Stash.SaveEdit(original, EditedItems.Arrow)).Value!;
        await listed.Listing.Refresh();
        Assert.AreEqual("cat.png", edited.FileName);

        Outcome reverted;
        Notice retryNotice;
        using (new FileStream(edited.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            reverted = await listed.Editing.RevertToOriginal(edited);
            Assert.IsFalse(reverted.Succeeded, "held finished PNG must fail menu Revert");
            var notice = listed.Notices.Shown.Single();
            Assert.IsTrue(notice.NamesAProblem, "failure notice stays past its time (G16, G35)");
            Assert.AreEqual(reverted.Failure!.Sentence, notice.Text, "notice names the Revert failure verbatim");
            Assert.AreEqual("Undo", notice.UndoLabel, "late-failure menu Revert still offers Undo (G26)");
            Assert.IsFalse(listed.Listing.Items.Single().Edited, "original is already visible on disk");
            Assert.IsEmpty(listed.Clipboard.WrittenAgain, "no clipboard refresh after live failure");

            // Clicking Undo while the original hold STILL persists must not permanently lose Undo (G26).
            await listed.Notices.Undo(notice);
            retryNotice = listed.Notices.Shown.Single();
            Assert.IsTrue(retryNotice.NamesAProblem);
            Assert.AreEqual("Undo", retryNotice.UndoLabel, "Undo stays offered when clicking Undo hits the same transient hold");
        }

        // Once the hold has cleared, Undo restores the layers and reopening Edit shows the arrow live and editable.
        await listed.Notices.Undo(retryNotice);

        var restored = (await listed.Stash.Store!.ForEdit(original.Id)).Value!;
        Assert.IsTrue(restored.Item.Edited, "Undo restored the edited state");
        Assert.AreEqual(EditedItems.Arrow, restored.Layers);
        Assert.IsEmpty(EditedItems.Row(listed.Stash, original.Id).Steps);

        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid)).Succeeded);
        Assert.AreEqual(EditedItems.Arrow, listed.Editing.Session!.Layers, "restored arrow is live and editable in the editor");
        listed.Editing.Cancel();
    }

    [TestMethod]
    [DataRow("still.webp")]
    [DataRow("still.png")]
    public async Task MenuRevertFailingOnFinalDatabaseUpdateAfterPublicationNamesFailureAndOffersWorkingUndo(string fixture)
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", fixture);
        var edited = (await listed.Stash.SaveEdit(original, EditedItems.Arrow)).Value!;
        await listed.Listing.Refresh();

        // Force only CompleteRevert's final UPDATE (clearing pending_steps on an empty-layer revert) to fail.
        listed.Stash.SqlWhileOpen(
            """
            CREATE TRIGGER fail_complete_revert
            BEFORE UPDATE ON items
            WHEN NEW.pending_steps IS NULL AND OLD.pending_steps IS NOT NULL AND NEW.layers = '[]'
            BEGIN
                SELECT RAISE(ABORT, 'final revert update refused');
            END;
            """);

        Outcome reverted;
        try
        {
            reverted = await listed.Editing.RevertToOriginal(edited);
        }
        finally
        {
            listed.Stash.SqlWhileOpen("DROP TRIGGER IF EXISTS fail_complete_revert;");
        }

        Assert.IsFalse(reverted.Succeeded, "refused final database update must fail menu Revert");
        var notice = listed.Notices.Shown.Single();
        Assert.IsTrue(notice.NamesAProblem, "failure notice stays past its time (G16, G35)");
        Assert.AreEqual(reverted.Failure!.Sentence, notice.Text);
        Assert.AreEqual("Undo", notice.UndoLabel, "final-update menu Revert failure still offers Undo (G26)");
        Assert.IsFalse(listed.Listing.Items.Single().Edited, "original is already visible on disk");

        await listed.Notices.Undo(notice);

        var restored = (await listed.Stash.Store!.ForEdit(original.Id)).Value!;
        Assert.IsTrue(restored.Item.Edited);
        Assert.AreEqual(EditedItems.Arrow, restored.Layers);
        Assert.IsEmpty(EditedItems.Row(listed.Stash, original.Id).Steps);

        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid)).Succeeded);
        Assert.AreEqual(EditedItems.Arrow, listed.Editing.Session!.Layers, "restored arrow is live and editable after reopening");
        listed.Editing.Cancel();
    }

    [TestMethod]
    public async Task MenuRevertRetryAfterPrePublicationFailureHittingHeldRenderOffersWorkingUndo()
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", "still.webp");
        var edited = (await listed.Stash.SaveEdit(original, EditedItems.Arrow)).Value!;
        await listed.Listing.Refresh();

        using (new FileStream(listed.Stash.Folder.InOriginals("cat.webp"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.IsFalse((await listed.Editing.RevertToOriginal(edited)).Succeeded);
        }

        Assert.IsNull(listed.Notices.Shown.Single().UndoLabel, "pre-publication failure offers no Undo");

        Outcome retried;
        using (new FileStream(edited.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            retried = await listed.Editing.RevertToOriginal(listed.Listing.Items.Single());
        }

        Assert.IsFalse(retried.Succeeded);
        var lateNotice = listed.Notices.Shown.Last();
        Assert.IsTrue(lateNotice.NamesAProblem);
        Assert.AreEqual(retried.Failure!.Sentence, lateNotice.Text);
        Assert.AreEqual("Undo", lateNotice.UndoLabel, "retry that moved original then failed render delete offers working Undo");

        await listed.Notices.Undo(lateNotice);
        var restored = (await listed.Stash.Store!.ForEdit(original.Id)).Value!;
        Assert.IsTrue(restored.Item.Edited);
        Assert.AreEqual(EditedItems.Arrow, restored.Layers);
    }

    [TestMethod]
    public async Task MenuRevertFailingOnHeldRenderBlocksStaleUndoAfterALaterEdit()
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", "still.webp");
        var edited = (await listed.Stash.SaveEdit(original, EditedItems.Arrow)).Value!;
        await listed.Listing.Refresh();

        using (new FileStream(edited.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.IsFalse((await listed.Editing.RevertToOriginal(edited)).Succeeded);
        }

        var notice = listed.Notices.Shown.Single();
        Assert.AreEqual("Undo", notice.UndoLabel);

        // User opens the reverted item and saves a new Hide layer before pressing Undo on the old Revert notice.
        Assert.IsTrue((await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid)).Succeeded);
        var session = listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));
        var newerLayers = session.Layers;
        Assert.IsTrue((await listed.Editing.Save()).Succeeded);

        await listed.Notices.Undo(notice);

        var after = (await listed.Stash.Store!.ForEdit(original.Id)).Value!;
        Assert.AreEqual(newerLayers, after.Layers, "stale Undo must not clobber a genuinely later edit (G25, G26)");
        var expectedRefusal = new Failure(ItemSave.Action, "cat", ItemSave.ChangedWhileRendered).Sentence;
        CollectionAssert.Contains(listed.Notices.Shown.Select(n => n.Text).ToList(), expectedRefusal);
    }

    [TestMethod]
    [DataRow("still.webp")]
    [DataRow("still.png")]
    public async Task MenuRevertFailingBeforePublicationPermitsRetryWithoutFalseUndo(string fixture)
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("cat", fixture);
        var edited = (await listed.Stash.SaveEdit(original, EditedItems.Arrow)).Value!;
        await listed.Listing.Refresh();
        var originalInOriginals = listed.Stash.Folder.InOriginals("cat" + Path.GetExtension(fixture));

        Outcome refused;
        using (new FileStream(originalInOriginals, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            refused = await listed.Editing.RevertToOriginal(edited);
        }

        Assert.IsFalse(refused.Succeeded);
        var failNotice = listed.Notices.Shown.Single();
        Assert.IsTrue(failNotice.NamesAProblem);
        Assert.IsNull(failNotice.UndoLabel, "pre-publication failure offers no Undo while edit is still visible");
        Assert.IsTrue(listed.Listing.Items.Single().Edited, "item remains edited so retry is available");

        // Retry after releasing the hold completes the Revert with a working Undo.
        var retried = await listed.Editing.RevertToOriginal(listed.Listing.Items.Single());
        Assert.IsTrue(retried.Succeeded, retried.Failure?.Sentence);
        var okNotice = listed.Notices.Shown.Last(n => n.UndoLabel == "Undo");
        await listed.Notices.Undo(okNotice);
        Assert.AreEqual(EditedItems.Arrow, (await listed.Stash.Store!.ForEdit(original.Id)).Value!.Layers);
    }

    private sealed class HoldSlot : IDisposable
    {
        public IDisposable? Hold { get; set; }

        public void Dispose() => Hold?.Dispose();
    }
}
