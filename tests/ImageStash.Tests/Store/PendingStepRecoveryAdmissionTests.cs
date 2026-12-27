using System.Security.Cryptography;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditedItems;

namespace ImageStash.Tests.Store;

/// <summary>
/// Single <see cref="PendingStepRecovery"/> admission path for undeleted rows temporarily unlisted by a mid-step
/// <c>E3</c> adoption or Undo failure (G27, G35, State: A live failure), <see cref="LiveFileSteps"/> deleted-row
/// handling (G18, R9), and pure read-only recoverability classification for staged archives (G28, G36).
/// </summary>
[TestClass]
public sealed class PendingStepRecoveryAdmissionTests
{
    private static readonly MediaFacts StillPng = new(ImageFormat.Png, 8, 6, false, 1, 0);
    private static readonly string ValidSha = new('A', 64);
    private static readonly string SampleSha = Convert.ToHexString(SHA256.HashData([1, 2, 3]));

    [TestMethod]
    [DataRow("BeginOpenWith")]
    [DataRow("ClassifyOpenWith")]
    [DataRow("AdoptRewrite")]
    [DataRow("ForEdit")]
    [DataRow("Rename")]
    [DataRow("Save")]
    [DataRow("SaveAsNewItem")]
    [DataRow("Delete")]
    public async Task StoppedPlaceAdoptedRecoversOnEveryMutationAndOpenWithEntryWhileListingsStayReadOnly(string entry)
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var rewrite1 = MediaFixtures.DistinctPng(5, 12, 10);
        var copy = await OpenedWith.AwaitingRewrite(stash, cat, rewrite1);

        // Hold the taken .work\ file so HoldInWork succeeds and PlaceAdopted fails (row temporarily unlisted).
        using (var hold = await ItemSaveIdentityTests.HoldPlacedWorkFileDuringAdoption(stash, cat.Id))
        {
            Assert.IsNotNull(hold);
        }

        // Ordinary read-only listings must NOT recover the unlisted row or touch files on disk.
        Assert.IsEmpty(await stash.All());
        Assert.IsNull((await store.Item(cat.Id)).Value);
        Assert.IsEmpty(stash.RootFiles(), "read-only listings must not mutate files");

        var rewrite2 = MediaFixtures.DistinctPng(6, 14, 11);
        switch (entry)
        {
            case "BeginOpenWith":
                var begun = await store.BeginOpenWith(cat);
                Assert.IsTrue(begun.Succeeded, begun.Failure?.ToString());
                Assert.IsNotNull((await store.Item(cat.Id)).Value, "row recovered and listed");
                break;
            case "ClassifyOpenWith":
                OpenedWith.Rewrite(copy, rewrite2);
                var classified = await store.ClassifyOpenWith(cat.Id);
                Assert.IsTrue(classified.Succeeded, classified.Failure?.ToString());
                Assert.AreEqual(OpenWithCopy.AwaitingAdoption, classified.Value);
                Assert.IsNotNull((await store.Item(cat.Id)).Value);
                break;
            case "AdoptRewrite":
                OpenedWith.Rewrite(copy, rewrite2);
                Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, cat.Id));
                var adopted = await store.AdoptRewrite(cat.Id);
                Assert.IsTrue(adopted.Succeeded, adopted.Failure?.ToString());
                CollectionAssert.AreEqual(rewrite2, File.ReadAllBytes(adopted.Value!.FilePath));
                break;
            case "ForEdit":
                var edit = await store.ForEdit(cat.Id);
                Assert.IsTrue(edit.Succeeded, edit.Failure?.ToString());
                Assert.IsNotNull(edit.Value);
                CollectionAssert.AreEqual(rewrite1, File.ReadAllBytes(edit.Value.Item.FilePath));
                break;
            case "Rename":
                var renamed = await store.Rename(cat, "tiger");
                Assert.IsTrue(renamed.Succeeded, renamed.Failure?.ToString());
                Assert.AreEqual("tiger", renamed.Value!.Name);
                Assert.IsTrue(File.Exists(renamed.Value.FilePath));
                break;
            case "Save":
                var reverted = await store.Save(cat, LayerList.Empty, null);
                Assert.IsTrue(reverted.Succeeded, reverted.Failure?.ToString());
                Assert.IsNotNull((await store.Item(cat.Id)).Value);
                break;
            case "SaveAsNewItem":
                var copied = await store.SaveAsNewItem(cat, LayerList.Empty, null);
                Assert.IsTrue(copied.Succeeded, copied.Failure?.ToString());
                Assert.HasCount(2, await stash.All());
                break;
            case "Delete":
                var deleted = (await store.Delete([cat.Id])).Single();
                Assert.IsTrue(deleted.Succeeded, deleted.Failure?.ToString());
                Assert.IsEmpty(await stash.All());
                break;
        }

        // NamesInHand mutation tracking: stale pre-recovery snapshot must be refused for drag-out (G9).
        var dragged = store.HoldWhileDragged([cat], "Drag out");
        Assert.IsFalse(dragged.Succeeded, "recovery must record NamesInHand mutation so stale drag snapshots are refused");

        // No duplicate adoption notification is queued for the earlier stopped adoption (G27).
        Assert.IsEmpty((await store.OpenWithSessions()).Value!.Adoptions);
    }

    [TestMethod]
    public async Task StoppedRestoreHeldRecoversOnClassifyOpenWithAndRename()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var rewrite1 = MediaFixtures.DistinctPng(5, 12, 10);
        var copy = await OpenedWith.AwaitingRewrite(stash, cat, rewrite1);
        var adopted = await OpenedWith.Adopt(stash, cat.Id);
        var heldOriginal = stash.Folder.InWork(OpenedWith.Undo(stash, cat.Id)!.HeldCopy!);

        // Hold the held previous original in .work\ so SetAsideAdopted succeeds and RestoreHeld fails (row unlisted).
        using (TestStash.Hold(heldOriginal))
        {
            var undone = await store.UndoAdoption(cat.Id, adopted.RenderedRevision);
            Assert.IsFalse(undone.Succeeded);
        }

        Assert.IsNull((await store.Item(cat.Id)).Value, "listings stay read-only while RestoreHeld is stopped");

        var rewrite2 = MediaFixtures.DistinctPng(7, 9, 9);
        OpenedWith.Rewrite(copy, rewrite2);
        var classified = await store.ClassifyOpenWith(cat.Id);

        Assert.IsTrue(classified.Succeeded, classified.Failure?.ToString());
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, classified.Value);
        var listed = (await store.Item(cat.Id)).Value!;
        CollectionAssert.AreEqual(MediaFixtures.Bytes("still.png"), File.ReadAllBytes(listed.FilePath), "previous original restored");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task LiveFileStepsReturnsNotInStashWhenRowIsRemovedBetweenRetries()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(2) };
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        await OpenedWith.AwaitingRewrite(stash, cat, MediaFixtures.DistinctPng(5, 12, 10));

        // Hold cat.png so attempt 1 of AdoptRewrite fails HoldInWork and yields between spaced retries.
        var hold = TestStash.Hold(cat.FilePath);
        Task<Outcome<StashItem>> adopting;
        try
        {
            adopting = store.AdoptRewrite(cat.Id);
            await Handing.Eventually(() => EditedItems.Row(stash, cat.Id).Steps.Count > 0);
            // Release the hold and remove the row via BatchRemoval.Remove while AdoptRewrite is between retries.
            hold.Dispose();
            var removed = (await store.Remove([cat.Id])).Single();
            Assert.IsTrue(removed.Succeeded, removed.Failure?.ToString());
        }
        finally
        {
            hold.Dispose();
        }

        var outcome = await adopting;

        Assert.IsFalse(outcome.Succeeded, "LiveFileSteps must never return success on a deleted/removed row");
        Assert.AreEqual(ItemFactChange.NotInStash, outcome.Failure?.Reason);
        Assert.IsNull(outcome.Value, "deleted row returns Fail(NotInStash), not FailAfterCommit");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task ActiveRunningAdoptionSerializesConcurrentRenameWhileRowIsTemporarilyUnlistedWithoutDeadlockingSelf()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(2) };
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        await OpenedWith.AwaitingRewrite(stash, cat, MediaFixtures.DistinctPng(5, 12, 10));

        // Hold the taken .work\ file so HoldInWork succeeds (row becomes temporarily unlisted) and PlaceAdopted retries.
        FileStream? hold = null;
        var heldSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = stash.Reader;
        stash.Reader = (path, name, retry) =>
        {
            var read = previous(path, name, retry);
            if (hold is null && stash.Folder.IsWorkFile(path))
            {
                hold = TestStash.Hold(path);
                heldSignal.TrySetResult();
            }

            return read;
        };

        Task<Outcome<StashItem>> adopting;
        Task<Outcome<StashItem>> renaming;
        try
        {
            adopting = store.AdoptRewrite(cat.Id);
            await heldSignal.Task;
            await Handing.Eventually(() => store.Item(cat.Id).GetAwaiter().GetResult().Value is null);
            renaming = store.Rename(cat, "tiger");
            await Task.Delay(200);
            Assert.IsFalse(renaming.IsCompleted, "Rename must wait for active RunningAdoptions while row is temporarily unlisted");
        }
        finally
        {
            stash.Reader = previous;
            hold?.Dispose();
        }

        var adopted = await adopting;
        var renamed = await renaming;

        Assert.IsTrue(adopted.Succeeded, adopted.Failure?.ToString());
        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.ToString());
        Assert.AreEqual("tiger", renamed.Value!.Name);
    }

    [TestMethod]
    public void PureReadOnlyRecoverabilityClassificationValidatesStepSetsFieldsUndoJsonAndFilesWithoutMutatingDisk()
    {
        using var scratch = new ScratchFolder();
        var folder = new StashFolder(scratch.Path);
        Directory.CreateDirectory(folder.Root);
        Directory.CreateDirectory(folder.Originals);
        File.WriteAllBytes(folder.InRoot("a.png"), [1, 2, 3]);
        File.WriteAllBytes(folder.InOriginals("orig.png"), [4, 5, 6]);

        // Legal step sets
        Assert.AreEqual(PendingStepKind.None, PendingStepRecovery.ClassifySteps([]));
        Assert.AreEqual(PendingStepKind.Import, PendingStepRecovery.ClassifySteps([PendingStep.Place("w.png", "a.png")]));
        Assert.AreEqual(PendingStepKind.SaveAsNewItem, PendingStepRecovery.ClassifySteps([new(PendingStep.PlaceInOriginals, "w1.png", "orig.png"), PendingStep.Place("w2.png", "a.png")]));
        Assert.AreEqual(PendingStepKind.Rename, PendingStepRecovery.ClassifySteps([new(PendingStep.RenameInRoot, "old.png", "a.png")]));
        Assert.AreEqual(PendingStepKind.Save, PendingStepRecovery.ClassifySteps([new(PendingStep.MoveToOriginals, "a.png", "orig.png"), new(PendingStep.PlaceRender, "w.png", "a.png", Facts: StillPng)]));
        Assert.AreEqual(PendingStepKind.Revert, PendingStepRecovery.ClassifySteps([new(PendingStep.MoveToRoot, "orig.png", "a.png"), new(PendingStep.DeleteInRoot, "a.png", "a.png")]));
        Assert.AreEqual(PendingStepKind.Adoption, PendingStepRecovery.ClassifySteps([new(PendingStep.HoldInWork, "a.png", "h.png"), new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: ValidSha)]));
        Assert.AreEqual(PendingStepKind.AdoptionUndo, PendingStepRecovery.ClassifySteps([
            new(PendingStep.SetAsideAdopted, "a.png", "aside.png"),
            new(PendingStep.RestoreHeld, "h.png", "a.png", Facts: StillPng, Sha256: ValidSha),
            new(PendingStep.RecycleSetAside, "aside.png", "aside.png"),
        ]));

        // Illegal orderings, missing Facts/Sha256, unknown steps
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new(PendingStep.PlaceRender, "w.png", "a.png", Facts: null)]));
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: ValidSha), new(PendingStep.HoldInWork, "a.png", "h.png")]));
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new(PendingStep.HoldInWork, "a.png", "h.png"), new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: "not-hex")]));
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new("unknown step", "a.png", "b.png")]));

        // Recoverability without .work\
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, [], null));
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "missing.png", "missing.png", false, false, [], null));
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, [], "{not-json"));
        var validUndo = new AdoptionUndo(1, "[]", "orig.png", true, null, StillPng, ValidSha, "a.png").Encode();
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, [], validUndo));
        var badLayersUndo = new AdoptionUndo(1, "{not-layers", "orig.png", true, null, StillPng, ValidSha, "a.png").Encode();
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, [], badLayersUndo));

        // Adoption pending without .work\: recoverable only when PlaceAdopted's target exists in root and matches place.Sha256
        // (since PlaceAdopted.IsDone reads true without .work\, G36).
        var unrecoverableAdoption = new PendingStep[] { new(PendingStep.HoldInWork, "a.png", "h.png"), new(PendingStep.PlaceAdopted, "w.png", "missing-new.png", Facts: StillPng, Sha256: SampleSha) };
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, unrecoverableAdoption, null));
        var mismatchedHashAdoption = new PendingStep[] { new(PendingStep.HoldInWork, "a.png", "h.png"), new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: ValidSha) };
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, mismatchedHashAdoption, null), "old picture bytes with mismatched SHA-256 must be rejected");
        var recoverableAdoption = new PendingStep[] { new(PendingStep.HoldInWork, "old.png", "h.png"), new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: SampleSha) };
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "old.png", "old.png", false, false, recoverableAdoption, null));

        // Pure read-only: .work\ was never created
        Assert.IsFalse(Directory.Exists(folder.Work));

        // 3-step adoption with RecycleSuperseded* and BatchUndoRemoval classification and recoverability
        var threeStepOrig = new PendingStep[]
        {
            new(PendingStep.RemoveRender, "a.png", "w.png"),
            new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: SampleSha),
            new(PendingStep.RecycleSupersededInOriginals, "old.png", "old.png"),
        };
        var threeStepWork = new PendingStep[]
        {
            new(PendingStep.HoldInWork, "a.png", "h.png"),
            new(PendingStep.PlaceAdopted, "w.png", "a.png", Facts: StillPng, Sha256: SampleSha),
            new(PendingStep.RecycleSupersededInWork, "old.png", "old.png"),
        };
        var batchStep = new PendingStep[] { new(PendingStep.BatchUndoRemoval, "a.png", "a.png") };

        Assert.AreEqual(PendingStepKind.Adoption, PendingStepRecovery.ClassifySteps(threeStepOrig));
        Assert.AreEqual(PendingStepKind.Adoption, PendingStepRecovery.ClassifySteps(threeStepWork));
        Assert.AreEqual(PendingStepKind.BatchUndoRemoval, PendingStepRecovery.ClassifySteps(batchStep));
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new(PendingStep.RecycleSupersededInOriginals, "a.png", "b.png")]));
        Assert.AreEqual(PendingStepKind.Invalid, PendingStepRecovery.ClassifySteps([new(PendingStep.BatchUndoRemoval, "a.png", "b.png")]));
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, threeStepOrig, null));
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, threeStepWork, null));
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, false, batchStep, null), "batch undo step illegal on undeleted row");
        Assert.IsTrue(PendingStepRecovery.IsRecoverableWithoutWork(folder, "a.png", "a.png", false, true, batchStep, null));
        Assert.IsFalse(PendingStepRecovery.IsRecoverableWithoutWork(folder, "other.png", "other.png", false, true, batchStep, null));
        Assert.IsTrue(PendingStepRecovery.HasConflictingDestructiveSteps(folder, [
            ("b.png", "orig.png", true, false, [], null),
            ("a.png", "a.png", false, false, [threeStepOrig[0], threeStepOrig[1], new(PendingStep.RecycleSupersededInOriginals, "orig.png", "orig.png")], null),
        ]));
        var collidingUndo = new AdoptionUndo(1, "[]", "orig.png", true, null, StillPng, ValidSha, "a.png");
        Assert.IsTrue(PendingStepRecovery.HasConflictingDestructiveSteps(folder, [
            ("b.png", "orig.png", true, false, [], null),
            ("a.png", "a.png", false, true, batchStep, collidingUndo),
        ]), "deleted batch row whose adoption_undo targets another live row's original must be refused");
        Assert.IsFalse(PendingStepRecovery.HasConflictingDestructiveSteps(folder, [
            ("b.png", "orig.png", true, false, [], null),
            ("a.png", "a.png", false, false, threeStepOrig, null),
        ]));
    }
}
