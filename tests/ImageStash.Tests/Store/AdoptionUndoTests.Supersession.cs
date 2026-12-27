using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

public sealed partial class AdoptionUndoTests
{
    [TestMethod]
    [DataRow(true, DisplayName = "edited original A")]
    [DataRow(false, DisplayName = "unedited original A")]
    public async Task ARefusedSecondAdoptionLeavesTheFirstAdoptionsUndoAbleToRestoreThePreviousOriginalAndLayers(bool edited)
    {
        // G27, G28, G29: a second adoption supersedes the first's Undo only when the second commits; when the second
        // fails to commit under a permanently removing Recycle Bin, the first's Undo still restores A and its layers.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (beforeA, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited);
        var originalAPath = edited ? stash.Folder.InOriginals("cat.png") : stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);
        var rowBeforeC = OpenedWith.WholeRow(stash, adoptedB.Id);

        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));
        var rowAwaitingC = OpenedWith.WholeRow(stash, adoptedB.Id);

        stash.RecycleBin.RemovingForGood = _ => true;
        // Refuse the second adoption's commit transaction (E3) so the commit fails cleanly.
        stash.SqlWhileOpen("CREATE TRIGGER refuse_second_adopt BEFORE UPDATE OF layer_revision ON items BEGIN SELECT RAISE(ABORT, 'refused'); END");
        var second = await stash.Store!.AdoptRewrite(adoptedB.Id);
        stash.SqlWhileOpen("DROP TRIGGER refuse_second_adopt");

        Assert.IsFalse(second.Succeeded, "the second adoption failed at commit");
        Assert.IsNull(second.Value, "failed before commit");
        Assert.IsEmpty(stash.RecycleBin.Asked, "A must never be recycled when C fails to commit (G27, G29)");
        Assert.IsTrue(File.Exists(originalAPath), "A's previous original stays intact on disk");
        Assert.AreEqual(rowAwaitingC, OpenedWith.WholeRow(stash, adoptedB.Id), "B and B's Undo record stay untouched");
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(adoptedB.FilePath), "B stays current");

        // B's still-offered Undo restores A and its editable layers.
        var undone = await OpenedWith.UndoAdoption(stash, adoptedB.Id, adoptedB.RenderedRevision);

        Assert.AreEqual(edited, undone.Edited);
        Assert.AreEqual(beforeA.Facts, undone.Facts);
        if (edited)
        {
            CollectionAssert.AreEqual(Still, File.ReadAllBytes(stash.Folder.InOriginals("cat.png")));
            var edit = await EditedItems.ForEdit(stash.Store, adoptedB.Id);
            Assert.AreEqual(EditedItems.BlackBoxAndBox, edit.Layers, "A's editable layers restored intact");
            Assert.AreEqual(EditedItems.BlackBoxAndBox, edit.RenderedLayers);
        }
        else
        {
            CollectionAssert.AreEqual(Still, File.ReadAllBytes(undone.FilePath));
        }

        Assert.AreNotEqual(rowBeforeC, OpenedWith.WholeRow(stash, adoptedB.Id));
        Assert.IsNull(OpenedWith.Undo(stash, adoptedB.Id));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "edited original A")]
    [DataRow(false, DisplayName = "unedited original A")]
    public async Task ACommittedSecondAdoptionRecyclesSupersededOriginalAndRefusingEarlierUndoKeepsLatestUndoIntact(bool edited)
    {
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited);
        var supersededAPath = edited ? stash.Folder.InOriginals("cat.png") : stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);

        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        var adoptedC = await OpenedWith.Adopt(stash, adoptedB.Id);

        CollectionAssert.AreEqual(new[] { supersededAPath }, stash.RecycleBin.Asked, "A recycled once C commits");
        Assert.IsFalse(File.Exists(supersededAPath));
        var undoC = OpenedWith.Undo(stash, adoptedC.Id);
        Assert.IsNotNull(undoC);
        Assert.AreEqual(adoptedC.RenderedRevision, undoC.Revision);

        // Attempting B's earlier Undo or expiring B's earlier revision leaves C's live Undo record intact (G27).
        var staleUndo = await stash.Store!.UndoAdoption(adoptedC.Id, adoptedB.RenderedRevision);
        Assert.IsTrue(staleUndo.Succeeded && staleUndo.Value is null);
        Assert.IsTrue((await stash.Store.ExpireAdoption(adoptedC.Id, adoptedB.RenderedRevision)).Succeeded);
        Assert.AreEqual(undoC, OpenedWith.Undo(stash, adoptedC.Id), "refusing/expiring B's Undo leaves C's Undo intact");

        // C's Undo still steps back one version to B and recycles C.
        var restoredB = await OpenedWith.UndoAdoption(stash, adoptedC.Id, adoptedC.RenderedRevision);
        Assert.AreEqual(adoptedB.Facts, restoredB.Facts);
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(restoredB.FilePath));
        CollectionAssert.AreEquivalent(new[] { EditedItems.Hash(Still), EditedItems.Hash(rewriteC) }, OpenedWith.Recycled(stash));
        Assert.IsNull(OpenedWith.Undo(stash, adoptedC.Id));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "edited original A in originals")]
    [DataRow(false, DisplayName = "unedited original A held in work")]
    public async Task AnInterruptedSupersededOriginalRecycleResumesAcrossRestartWithoutErasingTheNewAdoptionsUndo(bool edited)
    {
        // G27, G28, G29, G35: when A's recycle is refused after C commits, C remains listed with C's Undo to B intact;
        // restarting while A stays held names the failure, keeps C listed, keeps C's Undo to B intact, and opens
        // unrelated items; once A is free, C's Undo (or the next clean restart) finishes A's recycle cleanly.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited);
        var supersededAPath = edited ? stash.Folder.InOriginals("cat.png") : stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);
        var others = OpenedWith.Untouched(stash, 1, "dog");

        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        Outcome<StashItem> adoptingC;
        StoreOpening heldReopen;
        using (TestStash.Hold(supersededAPath))
        {
            adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded, "post-commit recycle of held A fails");
            Assert.IsNotNull(adoptingC.Value, "C committed before A's recycle failed");
            Assert.AreEqual(HeldFileRetry.HeldReason, adoptingC.Failure.Reason);
            Assert.IsTrue(File.Exists(supersededAPath));
            CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(stash.Folder.InRoot("cat.png")), "C landed in root");

            var undoAfterFail = OpenedWith.Undo(stash, adoptedB.Id);
            Assert.IsNotNull(undoAfterFail, "C's Undo record back to B is preserved");
            Assert.AreEqual(adoptingC.Value.RenderedRevision, undoAfterFail.Revision);

            // Restart while A is still held: C stays listed, C's Undo to B stays intact, dog opens cleanly.
            using var copyHold = TestStash.Hold(copy);
            heldReopen = await stash.Reopen();
        }

        Assert.IsNotNull(heldReopen.Store);
        Assert.IsTrue(heldReopen.Failures.Any(f => f.Subject == "cat" && f.Reason == HeldFileRetry.HeldReason), string.Join("; ", heldReopen.Failures));
        var listedAfterHeldReopen = await EditedItems.Listed(heldReopen.Store, adoptedB.Id);
        Assert.AreEqual(adoptingC.Value!.Facts, listedAfterHeldReopen.Facts, "C stays listed on held reopen");
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listedAfterHeldReopen.FilePath));
        Assert.AreEqual(others, OpenedWith.Untouched(stash, 1, "dog"), "unrelated items open intact");
        var undoAfterHeldReopen = OpenedWith.Undo(stash, adoptedB.Id);
        Assert.IsNotNull(undoAfterHeldReopen, "C's Undo to B was not erased by the held restart");
        Assert.AreEqual(adoptingC.Value.RenderedRevision, undoAfterHeldReopen.Revision);
        Assert.IsTrue(File.Exists(stash.Folder.InWork(undoAfterHeldReopen.HeldCopy!)), "B's held copy survived WorkFolder.Clean");

        // Now that A is released, calling C's Undo finishes A's recycle first and restores B cleanly.
        var restoredB = await OpenedWith.UndoAdoption(stash, adoptedB.Id, adoptingC.Value.RenderedRevision);

        Assert.IsFalse(File.Exists(supersededAPath), "superseded A recycled");
        Assert.AreEqual(adoptedB.Facts, restoredB.Facts);
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(restoredB.FilePath), "C's Undo restored B");
        CollectionAssert.AreEquivalent(new[] { EditedItems.Hash(Still), EditedItems.Hash(rewriteC) }, OpenedWith.Recycled(stash));
        Assert.IsNull(OpenedWith.Undo(stash, adoptedB.Id));
        Assert.IsEmpty(stash.WorkFiles());
        Assert.AreEqual(others, OpenedWith.Untouched(stash, 1, "dog"));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "edited original A")]
    [DataRow(false, DisplayName = "unedited original A")]
    public async Task ACleanRestartAfterInterruptedSupersededCleanupRecyclesBothSupersededAndCurrentPreviousOriginals(bool edited)
    {
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited);
        var supersededAPath = edited ? stash.Folder.InOriginals("cat.png") : stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);
        var others = OpenedWith.Untouched(stash, 1, "dog");

        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        using (TestStash.Hold(supersededAPath))
        {
            var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded);
        }

        // Clean restart once A is free: Resolve recycles A without erasing C's Undo, then ExpireAtStart recycles B.
        var cleanReopen = await stash.Reopen();

        Assert.IsEmpty(cleanReopen.Failures, string.Join("; ", cleanReopen.Failures));
        var listed = await EditedItems.Listed(cleanReopen.Store!, adoptedB.Id);
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listed.FilePath));
        Assert.IsNull(OpenedWith.Undo(stash, adoptedB.Id));
        Assert.IsEmpty(EditedItems.Row(stash, adoptedB.Id).Steps);
        Assert.IsEmpty(stash.WorkFiles());
        Assert.IsEmpty(EditedItems.OriginalFiles(stash));
        CollectionAssert.AreEquivalent(new[] { EditedItems.Hash(Still), EditedItems.Hash(rewriteB) }, OpenedWith.Recycled(stash), "both A and B reached the Recycle Bin (G29)");
        Assert.AreEqual(others, OpenedWith.Untouched(stash, 1, "dog"));
    }

    [TestMethod]
    public async Task ACommittedSupersedingAdoptionHeldBeforeLandingStaysPendingAtRestartRatherThanDiscardingTheRewrite()
    {
        // G28: once C commits and supersedes B's undo record, the previous state is no longer kept; if C's placement is
        // still held at startup (even after the external copy is overwritten with undecodable bytes), C stays pending
        // rather than rolling back and discarding C, and finishes cleanly on the next start.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited: false);
        var others = OpenedWith.Untouched(stash, 1, "dog");
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        List<FileStream> holds = [];
        stash.Reader = OpenedWith.Holding(holds);
        var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
        Assert.IsFalse(adoptingC.Succeeded);
        Assert.IsNotNull(adoptingC.Value);
        Assert.AreEqual("cat.png", adoptingC.Value.FileName, "asCommitted carries C's root name, never A's held copy name");
        Assert.AreEqual(OpenWithCopies.ClassifyAction, adoptingC.Failure.Action);

        // Overwrite the outside copy with undecodable bytes before restarting while staged C stays held.
        OpenedWith.Rewrite(copy, OpenedWith.Garbage(9));
        stash.Reader = MediaDecoder.ReadPicture;

        var heldReopen = await stash.Reopen();
        holds.ForEach(h => h.Dispose());

        Assert.IsNotNull(heldReopen.Store);
        Assert.IsTrue(heldReopen.Failures.Any(f => f.Subject == "cat" && f.Reason == HeldFileRetry.HeldReason), string.Join("; ", heldReopen.Failures));
        Assert.IsNotEmpty(EditedItems.Row(stash, adoptedB.Id).Steps, "committed superseding C stays pending rather than rolling back");
        Assert.AreEqual(others, OpenedWith.Untouched(stash, 1, "dog"), "unrelated items open intact");

        // Next clean start finishes committed C from .work\ even though the outside copy is unreadable, recycling A and B.
        var cleanReopen = await stash.Reopen();

        Assert.IsEmpty(cleanReopen.Failures, string.Join("; ", cleanReopen.Failures));
        var listed = await EditedItems.Listed(cleanReopen.Store!, adoptedB.Id);
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listed.FilePath), "committed C survived and finished");
        CollectionAssert.AreEquivalent(new[] { EditedItems.Hash(Still), EditedItems.Hash(rewriteB) }, OpenedWith.Recycled(stash));
        Assert.IsEmpty(stash.WorkFiles());
        Assert.AreEqual(others, OpenedWith.Untouched(stash, 1, "dog"));
    }

    [TestMethod]
    public async Task WhileSupersededOriginalRecycleIsPendingImportingPreviousOriginalBytesDoesNotTouchHeldAdoptedFile()
    {
        // G12, G35: once C has landed while A's recycle is still pending, duplicate matching uses C's hash rather than
        // B's stale column hash, so importing readable B succeeds even if C is held against reads.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited: false);
        var supersededA = stash.Folder.InWork(OpenedWith.Undo(stash, adoptedB.Id)!.HeldCopy!);
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        using (TestStash.Hold(supersededA))
        {
            var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded);
            Assert.AreEqual(OpenWithCopies.ClassifyAction, adoptingC.Failure.Action, "failure names the adoption action, not raw Recycle Bin");
        }

        // Hold landed C exclusively (no read share) while importing a fresh copy of B.
        Outcome<ImportResult> importedB;
        using (new FileStream(stash.Folder.InRoot("cat.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var staged = await stash.Stage("copy-of-b.png", rewriteB);
            var read = MediaDecoder.ReadFacts(staged, "copy-of-b.png", TestStash.ShortRetry);
            importedB = await stash.Store!.CommitImport(new ImportCandidate(staged, "copy-of-b", read.Value!.Facts, read.Value.Sha256));
        }

        Assert.IsTrue(importedB.Succeeded, importedB.Failure?.ToString());
        Assert.IsFalse(importedB.Value!.AlreadyInStash, "B is no longer cat's original once C landed");
    }

    [TestMethod]
    public async Task WhilePreLandingAdoptionIsStoppedOnHeldOutgoingFileImportingCopyOfStagedRewriteDoesNotFailOnLockedOriginal()
    {
        // G12, G35: before PlaceAdopted lands, the original on disk is still B; importing a separate readable copy of C
        // must not open locked B for byte comparison just because C's hash sits in pending_steps.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited: false);
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        Outcome<ImportResult> importedC;
        using (new FileStream(stash.Folder.InRoot("cat.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded, "HoldInWork fails while B is held exclusively");
            var staged = await stash.Stage("copy-of-c.png", rewriteC);
            var read = MediaDecoder.ReadFacts(staged, "copy-of-c.png", TestStash.ShortRetry);
            importedC = await stash.Store.CommitImport(new ImportCandidate(staged, "copy-of-c", read.Value!.Facts, read.Value.Sha256));
        }

        Assert.IsTrue(importedC.Succeeded, importedC.Failure?.ToString());
        Assert.IsFalse(importedC.Value!.AlreadyInStash);
    }

    [TestMethod]
    public async Task AnUnreadablePriorAdoptionUndoRecordRefusesSubsequentAdoptionBeforeCommit()
    {
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited: false);
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));
        stash.SqlWhileOpen("UPDATE items SET adoption_undo = '{corrupt' WHERE id = $id", ("$id", adoptedB.Id));

        var refused = await stash.Store!.AdoptRewrite(adoptedB.Id);

        Assert.AreEqual(new Failure(OpenWithCopies.ClassifyAction, "cat", AdoptionUndo.Unreadable), refused.Failure);
        Assert.IsNull(refused.Value);
        Assert.IsEmpty(stash.RecycleBin.Asked);
        CollectionAssert.AreEqual(rewriteB, File.ReadAllBytes(adoptedB.FilePath));
    }
}
