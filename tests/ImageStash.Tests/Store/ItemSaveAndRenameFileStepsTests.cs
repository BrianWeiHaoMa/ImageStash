using ImageStash.Layers;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// Mid-flight <c>FileSteps</c> freshness in <see cref="StashStore.HoldWhileDragged"/> after a partial failure in
/// <c>ItemRename.Rename</c> and <c>ItemSave.RunThenComplete</c> (G9), and post-recovery <c>expectedRenderedRevision</c>
/// verification on <see cref="StashStore.Save"/> (G25, G26, G28).
/// </summary>
[TestClass]
public sealed class ItemSaveAndRenameFileStepsTests
{
    [TestMethod]
    public async Task HoldWhileDraggedRefusesMidFlightSnapshotAfterPartialFailureInItemRename()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromMilliseconds(400) };
        var store = await stash.OpenCleanly();
        var cat = (await stash.SaveEdit(await stash.ImportFixture("cat", "still.png"), EditedItems.Cropped)).Value!;

        // Hold the original in originals\ so step 1 (RenameInRoot: cat.png -> dog.png) succeeds (FileSteps advances),
        // while step 2 (RenameInOriginals) retries via WaitAnsweringReads and then fails.
        // Wait: to take a listing read BEFORE step 1 succeeds, hold BOTH files initially, take the mid-flight read
        // during step 1's WaitAnsweringReads, then release step 1's hold while keeping step 2 held!
        var rootPath = stash.Folder.InRoot("cat.png");
        var originalPath = stash.Folder.InOriginals("cat.png");
        StashItem? midFlight = null;
        using (var holdOriginal = TestStash.Hold(originalPath))
        {
            Task<Outcome<StashItem>> renaming;
            using (var holdRoot = TestStash.Hold(rootPath))
            {
                renaming = store.Rename(cat, "dog");
                // Read while Rename is retrying step 1 (WaitAnsweringReads): CommitsWhenRead == store.Commits,
                // FileStepsWhenRead == stepsBefore (step 1 has not moved cat.png yet).
                midFlight = await WaitForItem(store, cat.Id, snapshot => snapshot.Name == "dog", "mid-flight snapshot after Rename commit was never read");
            }

            // Step 1 now succeeds (cat.png -> dog.png, FileSteps++), step 2 fails on holdOriginal!
            var failed = await renaming;
            Assert.IsFalse(failed.Succeeded, "step 2 should fail while originals\\cat.png is held");
        }

        Assert.IsNotNull(midFlight);
        Assert.AreEqual(rootPath, midFlight.FilePath, "mid-flight snapshot still points at pre-move cat.png");
        Assert.IsFalse(File.Exists(midFlight.FilePath), "step 1 moved cat.png to dog.png");

        var drag = store.HoldWhileDragged([midFlight], "Drag out");
        Assert.IsFalse(drag.Succeeded, "HoldWhileDragged must refuse mid-flight snapshot whose FileStepsWhenRead < store.FileSteps (G9)");
        Assert.AreEqual("Can't drag out: dog changed in the stash since it was shown.", drag.Failure?.Sentence);
    }

    [TestMethod]
    public async Task HoldWhileDraggedRefusesMidFlightSnapshotAfterPartialFailureInItemSave()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromMilliseconds(400) };
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var render = await stash.Render(cat, EditedItems.Cropped);

        // First Save has 2 steps: MoveToOriginals (root\cat.png -> originals\cat.png), then PlaceRender (.work\ -> root\cat.png).
        // Hold root\cat.png briefly so a mid-flight read occurs BEFORE MoveToOriginals succeeds (FileStepsWhenRead == stepsBefore),
        // and keep the render work file held so PlaceRender fails AFTER MoveToOriginals advances FileSteps!
        var rootPath = cat.FilePath;
        StashItem? midFlight = null;
        using (var holdRender = TestStash.Hold(render.WorkPath))
        {
            Task<Outcome<StashItem>> saving;
            using (var holdRoot = TestStash.Hold(rootPath))
            {
                saving = store.Save(cat, EditedItems.Cropped, render);
                midFlight = await WaitForItem(store, cat.Id, snapshot => snapshot.CommitsWhenRead > cat.CommitsWhenRead, "mid-flight snapshot after Save commit was never read");
            }

            var failed = await saving;
            Assert.IsFalse(failed.Succeeded, "PlaceRender should fail while work render is held");
        }

        Assert.IsNotNull(midFlight);
        Assert.AreEqual(rootPath, midFlight.FilePath, "mid-flight snapshot still points at root\\cat.png before MoveToOriginals");
        Assert.IsFalse(File.Exists(midFlight.FilePath), "MoveToOriginals moved root\\cat.png into originals\\");

        var drag = store.HoldWhileDragged([midFlight], "Drag out");
        Assert.IsFalse(drag.Succeeded, "HoldWhileDragged must refuse mid-flight snapshot whose FileStepsWhenRead < store.FileSteps (G9)");
        Assert.AreEqual("Can't drag out: cat changed in the stash since it was shown.", drag.Failure?.Sentence);
    }

    [TestMethod]
    public async Task SaveWithExpectedRenderedRevisionRefusesAfterPendingSaveRecoveryAdvancesRevision()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var first = (await stash.SaveEdit(original, EditedItems.Cropped)).Value!;
        var reverted = (await store.Revert(first)).Value!;
        var expectedRev = reverted.Item.RenderedRevision;

        // Commit a newer Save that stalls on PlaceRender (so RenderedRevision is still expectedRev before recovery).
        using (TestStash.Hold(reverted.Item.FilePath))
        {
            var stalled = await stash.SaveEdit(reverted.Item, EditedItems.BlackBoxAndBox);
            Assert.IsFalse(stalled.Succeeded);
        }

        var beforeRecovery = (await store.ForEdit(original.Id)).Value!;
        Assert.AreEqual(expectedRev, beforeRecovery.Item.RenderedRevision, "RenderedRevision has not caught up before recovery");

        // Now an UndoRevert arrives with expectedRenderedRevision == expectedRev: ItemSave must finish the pending Save
        // first (advancing RenderedRevision) and then refuse UndoRevert!
        var undoRender = await stash.Render(reverted.Item, EditedItems.Cropped);
        var refused = await store.Save(reverted.Item, EditedItems.Cropped, undoRender, expectedRenderedRevision: expectedRev);

        Assert.IsFalse(refused.Succeeded, "expectedRenderedRevision check after FinishBeforeChange must refuse");
        Assert.AreEqual(ItemSave.ChangedWhileRendered, refused.Failure?.Reason);
        var after = (await store.ForEdit(original.Id)).Value!;
        Assert.AreEqual(EditedItems.BlackBoxAndBox, after.Layers, "pending Save's layers are preserved");
    }

    private static async Task<StashItem> WaitForItem(StashStore store, long id, Func<StashItem, bool> predicate, string message)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var read = await store.Item(id);
            if (read.Succeeded && read.Value is { } item && predicate(item))
            {
                return item;
            }

            await Task.Delay(10);
        }

        Assert.Fail(message);
        return null!;
    }
}
