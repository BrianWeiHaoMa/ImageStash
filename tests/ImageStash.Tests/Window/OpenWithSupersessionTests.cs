using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Window-level Open with… notification Undo supersession (G27, G28, G29): a failed second adoption keeps the first
/// notification's Undo able to restore the previous original and its editable layers, and refusing an earlier
/// notification's Undo after a second adoption commits leaves the latest adoption's Undo intact.
/// </summary>
[TestClass]
public sealed class OpenWithSupersessionTests
{
    private static readonly byte[] Still = MediaFixtures.Bytes("still.png");

    [TestMethod]
    public async Task AFailedSecondAdoptionKeepsTheFirstNotificationUndoAbleToRestoreOriginalAndLayers()
    {
        using var listed = await ListedStash.Open();
        var imported = await listed.Stash.ImportPicture("cat", "cat.png", Still);
        var saved = await listed.Stash.SaveEdit(imported, EditedItems.BlackBoxAndBox);
        Assert.IsTrue(saved.Succeeded, saved.Failure?.ToString());
        await listed.Listing.Refresh();
        var cat = listed.Listing.Items.Single();

        var rewriteB = MediaFixtures.DistinctPng(30, 8, 6);
        var firstNotice = await OpenedWith.ReplacedThroughTheMenu(listed, cat, rewriteB);
        var copy = listed.Dialogs.OpenedWith.Single();

        // Simulate a permanently removing Recycle Bin and a commit refusal on the second adoption C.
        listed.Stash.RecycleBin.RemovingForGood = _ => true;
        listed.Stash.SqlWhileOpen("CREATE TRIGGER refuse_second_adopt BEFORE UPDATE OF layer_revision ON items BEGIN SELECT RAISE(ABORT, 'refused'); END");
        var rewriteC = MediaFixtures.DistinctPng(31, 6, 8);
        await OpenedWith.RewriteWhenFree(copy, rewriteC);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Any(n => n != firstNotice));
        await Handing.Eventually(() => !listed.OpenWith.Running, OpenedWith.RewriteAnswered);
        listed.Stash.SqlWhileOpen("DROP TRIGGER refuse_second_adopt");

        // First notification still stands, A was never recycled, and pressing Undo restores A and its layers.
        Assert.IsTrue(listed.Notifications.Shown.Contains(firstNotice), "the earlier notification stays offered after C fails to commit");
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked, "A was never recycled when C failed");
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(listed.Listing.Items.Single().FilePath));

        await listed.Notifications.Undo(firstNotice);

        var restored = listed.Listing.Items.Single();
        Assert.IsTrue(restored.Edited);
        CollectionAssert.AreEqual(Still, File.ReadAllBytes(listed.Stash.Folder.InOriginals("cat.png")));
        var forEdit = await EditedItems.ForEdit(listed.Stash.Store!, cat.Id);
        Assert.AreEqual(EditedItems.BlackBoxAndBox, forEdit.Layers);
    }

    [TestMethod]
    public async Task RefusingASupersededNotificationsUndoLeavesTheLatestAdoptionsUndoIntact()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", Still);
        await listed.Listing.Refresh();
        var rewriteB = MediaFixtures.DistinctPng(32, 8, 6);
        var rewriteC = MediaFixtures.DistinctPng(33, 6, 8);

        var firstNotice = await OpenedWith.ReplacedThroughTheMenu(listed, cat, rewriteB);
        var copy = listed.Dialogs.OpenedWith.Single();

        // Commit a later adoption C directly in Store while the earlier notification for B is still showing (simulating
        // a click on the earlier notification before Raise dismisses it, or after a post-commit failure left it up).
        listed.OpenWith.Dispose();
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(listed.Stash, cat.Id));
        var adoptedC = await OpenedWith.Adopt(listed.Stash, cat.Id);
        var undoC = OpenedWith.Undo(listed.Stash, cat.Id);
        Assert.IsNotNull(undoC);

        // Clicking Undo on the superseded notification refuses by name and leaves C's Undo record in place (G27).
        await listed.Notifications.Undo(firstNotice);

        Assert.IsTrue(
            listed.Notifications.Shown.Any(n => n.Text == Failure.Refusal(ItemAdoptionUndo.Action, "cat", AdoptionNotifications.ChangedSince).Sentence),
            string.Join(" | ", listed.Notifications.Shown.Select(n => n.Text)));
        Assert.AreEqual(undoC, OpenedWith.Undo(listed.Stash, cat.Id), "refusing the earlier notification's Undo leaves the current record in place (G27)");

        // C's Undo still steps back one version to B.
        var restoredB = await OpenedWith.UndoAdoption(listed.Stash, cat.Id, adoptedC.RenderedRevision);
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(restoredB.FilePath));
        Assert.IsNull(OpenedWith.Undo(listed.Stash, cat.Id));
    }

    [TestMethod]
    public async Task ACommittedSecondAdoptionWhoseSupersededCleanupFailsDismissesTheSupersededNotification()
    {
        // G27, R9, State: Move: once C commits and supersedes B's Undo, even if recycling A fails after commit so C
        // raises no success notification, B's dead notification is dismissed rather than staying offered.
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", Still);
        await listed.Listing.Refresh();
        var rewriteB = MediaFixtures.DistinctPng(34, 8, 6);
        var rewriteC = MediaFixtures.DistinctPng(35, 6, 8);

        var firstNotice = await OpenedWith.ReplacedThroughTheMenu(listed, cat, rewriteB);
        var copy = listed.Dialogs.OpenedWith.Single();
        var supersededA = listed.Stash.Folder.InWork(OpenedWith.Undo(listed.Stash, cat.Id)!.HeldCopy!);

        using (TestStash.Hold(supersededA))
        {
            await OpenedWith.RewriteWhenFree(copy, rewriteC);
            await OpenedWith.Eventually(listed, () => !listed.Notifications.Shown.Contains(firstNotice) && listed.Notifications.Shown.Count == 1);
            await Handing.Eventually(() => !listed.OpenWith.Running, OpenedWith.RewriteAnswered);
        }

        Assert.IsFalse(listed.Notifications.Shown.Contains(firstNotice), "B's superseded notification is dismissed");
        Assert.IsFalse(listed.Notifications.Shown.Any(listed.Notifications.OffersUndo), "no dead Undo notification blocks transfers");
        Assert.IsNotNull(OpenedWith.Undo(listed.Stash, cat.Id), "C's live Undo record back to B stays intact");
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listed.Listing.Items.Single().FilePath));
    }

    [TestMethod]
    public async Task ACommittedSecondAdoptionThatFailsBeforeLandingStillDismissesTheSupersededNotification()
    {
        // G27, State: Move: even when HoldInWork fails after C commits (so the still-listed item keeps B's revision),
        // B's Undo record has already been superseded at commit and its dead notification must be dismissed.
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportPicture("cat", "cat.png", Still);
        await listed.Listing.Refresh();
        var rewriteB = MediaFixtures.DistinctPng(36, 8, 6);
        var rewriteC = MediaFixtures.DistinctPng(37, 6, 8);

        var firstNotice = await OpenedWith.ReplacedThroughTheMenu(listed, cat, rewriteB);
        var copy = listed.Dialogs.OpenedWith.Single();

        using (TestStash.Hold(listed.Stash.Folder.InRoot("cat.png")))
        {
            await OpenedWith.RewriteWhenFree(copy, rewriteC);
            await OpenedWith.Eventually(listed, () => !listed.Notifications.Shown.Contains(firstNotice) && listed.Notifications.Shown.Count == 1);
            await Handing.Eventually(() => !listed.OpenWith.Running, OpenedWith.RewriteAnswered);
        }

        Assert.IsFalse(listed.Notifications.Shown.Contains(firstNotice), "B's superseded notification is dismissed even before C lands");
        Assert.IsFalse(listed.Notifications.Shown.Any(listed.Notifications.OffersUndo), "no dead Undo notification blocks transfers");
        Assert.IsNotNull(OpenedWith.Undo(listed.Stash, cat.Id), "C's new Undo record back to B was committed");
    }
}
