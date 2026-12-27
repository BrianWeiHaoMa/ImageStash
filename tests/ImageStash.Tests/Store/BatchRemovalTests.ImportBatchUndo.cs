using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

public sealed partial class BatchRemovalTests
{
    [TestMethod]
    [DataRow(true, DisplayName = "with duplicate-item tag reversal")]
    [DataRow(false, DisplayName = "without duplicate-item tags")]
    public async Task AnInterruptedImportBatchUndoWithAHeldFileKeepsAllMembersHiddenAndDuplicateTagsRemovedAcrossRestart(bool withDuplicateTag)
    {
        // G12, G28, G35: once UndoImport commits row marks and any duplicate-tag removals together, a held batch member
        // stays hidden and marked for retry across a held restart rather than being restored alone, while unrelated
        // items open normally; the next clean reopen finishes recycling and removes the remaining row.
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var existingBytes = TestStash.Bytes(120);
        var existing = await stash.Import("existing", existingBytes);
        var unrelated = await stash.Import("unrelated", TestStash.Bytes(121));
        stash.Tag(existing.Id, "kept");

        var given = new List<(long Item, IReadOnlyList<string> Tags)>();
        if (withDuplicateTag)
        {
            var duplicate = await store.CommitImport(TestStash.Candidate(await stash.Stage("existing.png", existingBytes), "existing", existingBytes) with { Tags = ["kept", "batch-tag"] });
            Assert.IsTrue(duplicate.Succeeded && duplicate.Value!.AlreadyInStash);
            given.Add((existing.Id, duplicate.Value.GainedTags));
        }

        var heldBytes = TestStash.Bytes(122);
        var freeBytes = TestStash.Bytes(123);
        var heldMember = (await store.CommitImport(TestStash.Candidate(await stash.Stage("held.png", heldBytes), "held", heldBytes) with { Tags = withDuplicateTag ? ["batch-tag"] : [] })).Value!.Item;
        var freeMember = (await store.CommitImport(TestStash.Candidate(await stash.Stage("free.png", freeBytes), "free", freeBytes) with { Tags = withDuplicateTag ? ["batch-tag"] : [] })).Value!.Item;

        // Interrupt UndoImport after marking by holding heldMember's file past retries, then keep holding across restart.
        StoreOpening heldReopen;
        using (TestStash.Hold(heldMember.FilePath))
        {
            var undone = await store.UndoImport([heldMember.Id, freeMember.Id], given);
            Assert.IsFalse(undone[0].Succeeded);
            Assert.AreEqual(HeldFileRetry.HeldReason, undone[0].Failure!.Reason);
            Assert.IsTrue(undone[1].Succeeded, undone[1].Failure?.ToString());
            Assert.IsFalse(File.Exists(freeMember.FilePath), "sibling batch file recycled");

            // First restart WHILE the file is STILL held: heldMember must stay hidden, duplicate tags stay removed, unrelated opens.
            heldReopen = await stash.Reopen();

            Assert.IsNotNull(heldReopen.Store);
            Assert.AreEqual(new Failure("Move to the Recycle Bin", "held.png", HeldFileRetry.HeldReason), heldReopen.Failures.Single());
            var listedDuringHold = await stash.All();
            CollectionAssert.AreEquivalent(new[] { existing.Id, unrelated.Id }, listedDuringHold.Select(i => i.Id).ToList(), "all batch members stay hidden during the held reopen (G12, G28)");
            Assert.IsNull((await heldReopen.Store.Item(heldMember.Id)).Value);
            Assert.IsNull((await heldReopen.Store.Item(freeMember.Id)).Value);
            CollectionAssert.AreEqual(new[] { "kept" }, (await heldReopen.Store.Item(existing.Id)).Value!.Tags.ToList(), "duplicate-item tag reversal stays intact");
            Assert.IsTrue(File.Exists(heldMember.FilePath), "held file still waits on disk for retry");
            Assert.IsTrue(MarkedOnDisk(stash, "held.png"), "batch member remains marked deleted");
        }

        // Next clean restart once the hold is released: finishes recycling heldMember and removes its row.
        var cleanReopen = await stash.Reopen();

        Assert.IsEmpty(cleanReopen.Failures, string.Join("; ", cleanReopen.Failures));
        Assert.IsFalse(File.Exists(heldMember.FilePath), "held batch member recycled on clean reopen");
        CollectionAssert.AreEquivalent(new[] { existing.Id, unrelated.Id }, (await stash.All()).Select(i => i.Id).ToList());
        CollectionAssert.AreEqual(new[] { "kept" }, (await cleanReopen.Store!.Item(existing.Id)).Value!.Tags.ToList());
        stash.Close();
        CollectionAssert.AreEquivalent(new[] { existing.Id, unrelated.Id }, stash.SqlQuery("SELECT id FROM items", r => r.GetInt64(0)));

        // Re-importing the removed bytes now adds them fresh rather than seeing a duplicate (G12).
        var reopenedStore = await stash.OpenCleanly();
        var reimported = await reopenedStore.CommitImport(TestStash.Candidate(await stash.Stage("held.png", heldBytes), "held", heldBytes));
        Assert.IsTrue(reimported.Succeeded && !reimported.Value!.AlreadyInStash);
    }

    [TestMethod]
    public async Task AnInterruptedImportBatchUndoKilledBeforeAnyFileIsRecycledStaysHiddenThroughHeldRestart()
    {
        // Even if killed right after the marking transaction (before ANY file in the batch was recycled),
        // an import batch's Undo finishes forward as one batch (G12, G28).
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var existingBytes = TestStash.Bytes(130);
        var existing = await stash.Import("existing", existingBytes);
        var dup = (await store.CommitImport(TestStash.Candidate(await stash.Stage("existing.png", existingBytes), "existing", existingBytes) with { Tags = ["batch"] })).Value!;
        var addedA = await stash.Import("added-a", TestStash.Bytes(131));
        var addedB = await stash.Import("added-b", TestStash.Bytes(132));

        // Refuse every recycle during live UndoImport so both files remain on disk after the commit, as a kill right after commit leaves it.
        stash.RecycleBin.Refusing = _ => true;
        var undone = await store.UndoImport([addedA.Id, addedB.Id], [(existing.Id, dup.GainedTags)]);
        Assert.IsTrue(undone.All(o => !o.Succeeded));
        Assert.IsTrue(File.Exists(addedA.FilePath) && File.Exists(addedB.FilePath));

        // Restart while addedA is still refused (and addedB succeeds): addedA must stay hidden, not resurrected!
        stash.RecycleBin.Refusing = path => path == addedA.FilePath;
        var heldReopen = await stash.Reopen();

        Assert.IsNotNull(heldReopen.Store);
        Assert.AreEqual("added-a.png", heldReopen.Failures.Single().Subject);
        CollectionAssert.AreEqual(new[] { existing.Id }, (await stash.All()).Select(i => i.Id).ToList(), "addedA stays hidden during held reopen");
        Assert.IsEmpty((await heldReopen.Store.Item(existing.Id)).Value!.Tags, "duplicate tag stays reversed");
        Assert.IsFalse(File.Exists(addedB.FilePath), "addedB finished recycling");
        Assert.IsTrue(File.Exists(addedA.FilePath), "addedA still awaits retry");

        stash.RecycleBin.Refusing = _ => false;
        var cleanReopen = await stash.Reopen();

        Assert.IsEmpty(cleanReopen.Failures, string.Join("; ", cleanReopen.Failures));
        Assert.IsFalse(File.Exists(addedA.FilePath));
        CollectionAssert.AreEqual(new[] { existing.Id }, (await stash.All()).Select(i => i.Id).ToList());
    }

    [TestMethod]
    public async Task UndoImportOverAnItemAlreadyDeletedByDeleteKeepsDeletesUndoWorkingCleanly()
    {
        // G18, G12: when UndoImport overlaps an item already deleted by Delete, Delete's held copies and Undo stay intact
        // and restoring via Delete's Undo leaves the item listed (never carrying a batch-undo step on an undeleted row).
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var kept = await stash.Import("kept", TestStash.Bytes(140));
        var both = await stash.Import("both", TestStash.Bytes(141));
        var other = await stash.Import("other", TestStash.Bytes(142));
        var deleted = (await store.Delete([both.Id])).Single().Value!;

        var undone = await store.UndoImport([both.Id, other.Id], []);

        Assert.IsTrue(undone.All(o => o.Succeeded), string.Join("; ", undone.Select(o => o.Failure)));
        Assert.IsFalse(File.Exists(other.FilePath));

        var restored = (await store.UndoDelete([deleted])).Single();

        Assert.IsTrue(restored.Succeeded, restored.Failure?.ToString());
        CollectionAssert.AreEquivalent(new[] { kept.Id, both.Id }, (await stash.All()).Select(i => i.Id).ToList());
        var reopen = await stash.Reopen();
        Assert.IsEmpty(reopen.Failures, string.Join("; ", reopen.Failures));
        CollectionAssert.AreEquivalent(new[] { kept.Id, both.Id }, (await stash.All()).Select(i => i.Id).ToList());
    }

    [TestMethod]
    public async Task AnInterruptedImportBatchUndoOverAnUnrecycledDeletedItemFinishesForwardAtRestartRatherThanRestoringIt()
    {
        // G12, G28: if Delete left a batch member marked with held_copies because its file was refused, and UndoImport
        // then committed over the batch without Delete's Undo being invoked, startup finishes that member forward with
        // the rest of the batch rather than resurrecting it alone.
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var existingBytes = TestStash.Bytes(150);
        var existing = await stash.Import("existing", existingBytes);
        var dup = (await store.CommitImport(TestStash.Candidate(await stash.Stage("existing.png", existingBytes), "existing", existingBytes) with { Tags = ["batch"] })).Value!;
        var x = await stash.Import("member-x", TestStash.Bytes(151));
        var y = await stash.Import("member-y", TestStash.Bytes(152));

        stash.RecycleBin.Refusing = path => path == x.FilePath;
        var deleted = (await store.Delete([x.Id])).Single();
        Assert.IsFalse(deleted.Succeeded, "Delete left x marked with held copies while x's file stayed on disk");

        var undone = await store.UndoImport([x.Id, y.Id], [(existing.Id, dup.GainedTags)]);
        Assert.IsFalse(undone[0].Succeeded);
        Assert.IsTrue(undone[1].Succeeded, undone[1].Failure?.ToString());

        // Restart while x is still refused and Delete's Undo was never invoked: x stays hidden and marked, not restored!
        var heldReopen = await stash.Reopen();
        Assert.IsNotNull(heldReopen.Store);
        Assert.AreEqual("member-x.png", heldReopen.Failures.Single().Subject);
        CollectionAssert.AreEqual(new[] { existing.Id }, (await stash.All()).Select(i => i.Id).ToList(), "x must not return alone");
        Assert.IsEmpty((await heldReopen.Store.Item(existing.Id)).Value!.Tags, "duplicate tag stays reversed");

        stash.RecycleBin.Refusing = _ => false;
        var cleanReopen = await stash.Reopen();
        Assert.IsEmpty(cleanReopen.Failures, string.Join("; ", cleanReopen.Failures));
        Assert.IsFalse(File.Exists(x.FilePath));
        Assert.IsEmpty(stash.WorkFiles(), "Delete's held copy cleaned when row ended");
        CollectionAssert.AreEqual(new[] { existing.Id }, (await stash.All()).Select(i => i.Id).ToList());
    }
}
