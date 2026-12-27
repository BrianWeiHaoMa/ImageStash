using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.ExportedStash;

namespace ImageStash.Tests.Store;

public sealed partial class StashExportTests
{
    [TestMethod]
    [DataRow(true, DisplayName = "superseded original in originals")]
    [DataRow(false, DisplayName = "superseded original in work")]
    public async Task AnExportSettlesPendingSupersededOriginalCleanupAndRefusesByNameWhileHeld(bool edited)
    {
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited);
        var supersededAPath = edited ? stash.Folder.InOriginals("cat.png") : stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        var archive = stash.Outside("export.zip");
        Outcome refusedWhileHeld;
        using (TestStash.Hold(supersededAPath))
        {
            var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded);
            refusedWhileHeld = await stash.Store.Export(Keeper(stash), archive);
        }

        Assert.AreEqual((StashExport.Action, "cat"), (refusedWhileHeld.Failure?.Action, refusedWhileHeld.Failure?.Subject), refusedWhileHeld.Failure?.ToString());
        StringAssert.Contains(refusedWhileHeld.Failure!.Reason, HeldFileRetry.HeldReason);
        Assert.IsFalse(File.Exists(archive), "refused export writes no archive");

        // Once the hold clears, Export settles the pending superseded-original recycle before writing (preserving C's live Undo).
        var exported = await Export(stash, Keeper(stash));

        Assert.IsFalse(File.Exists(supersededAPath), "superseded original recycled before export");
        Assert.IsEmpty(EditedItems.Row(stash, adoptedB.Id).Steps);
        Assert.IsNotNull(OpenedWith.Undo(stash, adoptedB.Id), "settling superseded A does not erase C's live Undo");
        var entries = Entries(exported);
        Assert.AreEqual(EditedItems.Hash(rewriteC), entries["cat.png"]);
        Assert.IsFalse(entries.ContainsKey("originals/cat.png"), "superseded original is not exported");
    }

    [TestMethod]
    public async Task AnExportSettlesPendingImportBatchUndoRemovalAndRefusesByNameWhileHeld()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var kept = await stash.ImportFixture("kept", "still.png");
        var heldMember = await stash.ImportFixture("batch", "photo.jpg");

        var archive = stash.Outside("export.zip");
        Outcome refusedWhileHeld;
        using (TestStash.Hold(heldMember.FilePath))
        {
            var undone = await store.UndoImport([heldMember.Id], []);
            Assert.IsFalse(undone.Single().Succeeded);
            refusedWhileHeld = await store.Export(Keeper(stash), archive);
        }

        Assert.AreEqual((StashExport.Action, "batch"), (refusedWhileHeld.Failure?.Action, refusedWhileHeld.Failure?.Subject), refusedWhileHeld.Failure?.ToString());
        StringAssert.Contains(refusedWhileHeld.Failure!.Reason, HeldFileRetry.HeldReason);
        Assert.IsFalse(File.Exists(archive), "refused export writes no archive while batch member is held");

        // Once released, Export finishes the pending batch-Undo removal before writing so no half-removed file enters the ZIP.
        var exported = await Export(stash, Keeper(stash));

        Assert.IsFalse(File.Exists(heldMember.FilePath), "pending batch member recycled before export");
        var entries = Entries(exported);
        Assert.IsTrue(entries.ContainsKey(kept.FileName));
        Assert.IsFalse(entries.ContainsKey(heldMember.FileName), "half-removed batch member is not exported");
        Assert.IsEmpty(stash.SqlQueryWhileOpen("SELECT id FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", heldMember.Id)));
    }

    [TestMethod]
    public async Task AnExportCancelsPromptlyWhileRetryingAHeldImportBatchUndoRow()
    {
        // G3: Quit before copying starts cancels held-file retries inside Export's batch-Undo settlement promptly.
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(4) };
        var store = await stash.OpenCleanly();
        var heldMember = await stash.ImportFixture("batch", "photo.jpg");

        var archive = stash.Outside("cancelled-export.zip");
        using var cts = new CancellationTokenSource();
        Outcome exported;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        using (TestStash.Hold(heldMember.FilePath))
        {
            // Commit the batch-Undo row with a short retry window first, then test Export's cancellation under the 4s window.
            stash.SqlWhileOpen(
                "UPDATE items SET deleted = 1, pending_steps = $steps WHERE id = $id",
                ("$steps", PendingStep.Encode([new PendingStep(PendingStep.BatchUndoRemoval, heldMember.FileName, heldMember.FileName)])),
                ("$id", heldMember.Id));
            cts.CancelAfter(TimeSpan.FromMilliseconds(150));
            elapsed.Restart();
            exported = await store.Export(Keeper(stash), archive, cancel: cts.Token);
            elapsed.Stop();
        }

        Assert.AreEqual(Failure.Refusal(StashExport.Action, "batch", HeldFileRetry.CancelledReason), exported.Failure);
        Assert.IsLessThan(TimeSpan.FromSeconds(2), elapsed.Elapsed, $"Export should cancel promptly rather than waiting out the 4s retry window (took {elapsed.Elapsed})");
        Assert.IsFalse(File.Exists(archive));
    }
}
