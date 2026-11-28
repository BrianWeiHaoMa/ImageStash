using System.Runtime.Versioning;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.ExportedStash;

namespace ImageStash.Tests.Store;

[TestClass]
public sealed class PinnedTagsTests
{
    [TestMethod]
    public async Task AStoreRewoundToVersionFiveOpensAtVersionSixWithEveryTagAndNothingPinnedThenTakesAPin()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var a = await stash.Import("a", TestStash.Bytes(1));
        var b = await stash.Import("b", TestStash.Bytes(2));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([a, b], "mood")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([b], "cat")));
        stash.Close();
        VersionFiveStore.Make(stash.Folder.StoreFile);
        Assert.AreEqual(5L, StoreVersion(stash.Folder.StoreFile));
        var tagsBefore = stash.TagRows();

        var reopened = await stash.OpenCleanly();

        Assert.AreEqual((long)StoreSchema.CurrentVersion, StoreVersion(stash.Folder.StoreFile));
        Assert.AreEqual(6, StoreSchema.CurrentVersion);
        CollectionAssert.AreEqual(tagsBefore, stash.TagRows());
        Assert.IsEmpty(await Pinned(reopened));

        var pinned = await reopened.PinTag("mood");
        Assert.IsTrue(pinned.Succeeded, pinned.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "mood" }, await Pinned(reopened));

        stash.Close();
        var again = await stash.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "mood" }, await Pinned(again));
    }

    [TestMethod]
    public async Task PinningAndUnpinningPersistInPinOrderAcrossReopenAndPinningTwiceKeepsPlace()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.Import("item", TestStash.Bytes(1));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "Alpha Beta Gamma")));

        Assert.IsTrue((await store.PinTag("beta")).Succeeded);
        Assert.IsTrue((await store.PinTag("alpha")).Succeeded);
        Assert.IsTrue((await store.PinTag("gamma")).Succeeded);
        // Pinning an already-pinned tag keeps its place and does not duplicate it.
        var versionBefore = store.ListingVersion;
        Assert.IsTrue((await store.PinTag("ALPHA")).Succeeded);
        Assert.AreEqual(versionBefore, store.ListingVersion, "re-pinning an already-pinned tag with the same stored spelling writes nothing");

        CollectionAssert.AreEqual(new[] { "Beta", "Alpha", "Gamma" }, await Pinned(store));

        stash.Close();
        var reopened = await stash.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "Beta", "Alpha", "Gamma" }, await Pinned(reopened));

        // Listing reads carry the pinned tags in the same read as the tag counts.
        var searchListing = await reopened.ListSearch("item", SearchFirst.WholeStash);
        Assert.IsTrue(searchListing.Catalogue.Succeeded, searchListing.Catalogue.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "Beta", "Alpha", "Gamma" }, searchListing.Catalogue.Value!.Pinned.ToArray());

        Assert.IsTrue((await reopened.UnpinTag("alpha")).Succeeded);
        CollectionAssert.AreEqual(new[] { "Beta", "Gamma" }, await Pinned(reopened));

        // Unpinning a live tag that is not pinned is a no-op and writes nothing.
        var unpinAgainVersion = reopened.ListingVersion;
        Assert.IsTrue((await reopened.UnpinTag("alpha")).Succeeded);
        Assert.AreEqual(unpinAgainVersion, reopened.ListingVersion);

        // Pinning it again joins the end.
        Assert.IsTrue((await reopened.PinTag("alpha")).Succeeded);
        stash.Close();
        var third = await stash.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "Beta", "Gamma", "Alpha" }, await Pinned(third));
    }

    [TestMethod]
    public async Task PinAndUnpinRefuseATagNoListedItemCarriesIncludingDeletedAndPendingItems()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var listed = await stash.Import("listed", TestStash.Bytes(1));
        var deletedItem = await stash.Import("deleted", TestStash.Bytes(2));
        var pending = await stash.Import("pending", TestStash.Bytes(3));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([listed], "Live")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([deletedItem], "Gone")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([pending], "Waiting")));
        Assert.IsTrue((await store.PinTag("Live")).Succeeded);

        var deleted = (await store.Delete([deletedItem.Id])).Single();
        Assert.IsTrue(deleted.Succeeded, deleted.Failure?.ToString());

        var staged = await stash.Stage("waiting.png", TestStash.Bytes(40));
        var waitingSteps = PendingStep.Encode([PendingStep.Place(Path.GetFileName(staged), pending.FileName)]);
        stash.SqlWhileOpen("UPDATE items SET pending_steps = $steps WHERE id = $id", ("$id", pending.Id), ("$steps", waitingSteps));
        File.Move(pending.FilePath, stash.Outside("waiting elsewhere.png"));

        var versionBefore = store.ListingVersion;
        foreach (var missing in new[] { "Never", "Gone", "Waiting" })
        {
            var pin = await store.PinTag(missing);
            Assert.IsFalse(pin.Succeeded);
            Assert.IsTrue(pin.Failure!.Refused, pin.Failure.Sentence);
            Assert.AreEqual(PinnedTags.PinAction, pin.Failure.Action);
            Assert.AreEqual($"#{missing}", pin.Failure.Subject);
            StringAssert.Contains(pin.Failure.Reason, "no item carries");

            var unpin = await store.UnpinTag(missing);
            Assert.IsFalse(unpin.Succeeded);
            Assert.IsTrue(unpin.Failure!.Refused, unpin.Failure.Sentence);
            Assert.AreEqual(PinnedTags.UnpinAction, unpin.Failure.Action);
            Assert.AreEqual($"#{missing}", unpin.Failure.Subject);
            StringAssert.Contains(unpin.Failure.Reason, "no item carries");
        }

        Assert.AreEqual(versionBefore, store.ListingVersion);
        CollectionAssert.AreEqual(new[] { "Live" }, await Pinned(store));
    }

    [TestMethod]
    public async Task NonAsciiTagCaseCorrectionAndMixedCasePinUnpinKeepOnePinInPlaceUnderTheStoredSpelling()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.Import("item", TestStash.Bytes(1));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "alpha école omega")));
        Assert.IsTrue((await store.PinTag("alpha")).Succeeded);
        Assert.IsTrue((await store.PinTag("ÉCOLE")).Succeeded);
        Assert.IsTrue((await store.PinTag("omega")).Succeeded);
        CollectionAssert.AreEqual(new[] { "alpha", "école", "omega" }, await Pinned(store));

        // Pinning again with another non-ASCII case does not duplicate or move it.
        Assert.IsTrue((await store.PinTag("École")).Succeeded);
        CollectionAssert.AreEqual(new[] { "alpha", "école", "omega" }, await Pinned(store));

        // Case correction keeps it pinned once, in its place, under the corrected spelling.
        var renamed = await store.RenameTag("école", "École");
        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.ToString());
        Assert.IsNull(renamed.Value!.Receipt);
        CollectionAssert.AreEqual(new[] { "alpha", "École", "omega" }, await Pinned(store));

        stash.Close();
        var reopened = await stash.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "alpha", "École", "omega" }, await Pinned(reopened));

        // Unpinning through another non-ASCII case (lowercase é against stored École) removes it.
        Assert.IsTrue((await reopened.UnpinTag("école")).Succeeded);
        CollectionAssert.AreEqual(new[] { "alpha", "omega" }, await Pinned(reopened));
    }

    [TestMethod]
    public async Task RenameAndMergeCarryPinsAndUndoRestoresBothWordsDespiteInterveningPinChanges()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var a = await stash.Import("a", TestStash.Bytes(1));
        var b = await stash.Import("b", TestStash.Bytes(2));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([a], "first src last")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([b], "other")));
        Assert.IsTrue((await store.PinTag("first")).Succeeded);
        Assert.IsTrue((await store.PinTag("src")).Succeeded);
        Assert.IsTrue((await store.PinTag("last")).Succeeded);

        // 1. Rename pinned -> unpinned: destination takes source's place; source keeps no pin even if re-added.
        var renamed = await store.RenameTag("src", "dst");
        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "first", "dst", "last" }, await Pinned(store));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([b], "src")));
        CollectionAssert.AreEqual(new[] { "first", "dst", "last" }, await Pinned(store), "source word given again is not pinned");

        // Intervening pin/unpin before Undo: unpin dst, pin src at the end.
        Assert.IsTrue((await store.UnpinTag("dst")).Succeeded);
        Assert.IsTrue((await store.PinTag("src")).Succeeded);
        CollectionAssert.AreEqual(new[] { "first", "last", "src" }, await Pinned(store));

        // Undo puts both words back as before the rename (src at its old place, dst unpinned).
        var undoneRename = await store.UndoItemFacts(renamed.Value!.Receipt!);
        Assert.IsTrue(undoneRename.Outcomes.All(o => o.Succeeded), TestStash.Failures(undoneRename.Outcomes));
        Assert.IsTrue(undoneRename.PinsRestored);
        CollectionAssert.AreEqual(new[] { "first", "src", "last" }, await Pinned(store));

        // 2. Merge pinned -> pinned: destination stays pinned once at its own place.
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([b], "target")));
        Assert.IsTrue((await store.PinTag("target")).Succeeded);
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));

        var merged = await store.RenameTag("src", "target");
        Assert.IsTrue(merged.Succeeded, merged.Failure?.ToString());
        Assert.IsTrue(merged.Value!.Merged);
        CollectionAssert.AreEqual(new[] { "first", "last", "target" }, await Pinned(store));

        // Intervening unpin of target before Undo.
        Assert.IsTrue((await store.UnpinTag("target")).Succeeded);
        CollectionAssert.AreEqual(new[] { "first", "last" }, await Pinned(store));

        var undoneMerge = await store.UndoItemFacts(merged.Value.Receipt!);
        Assert.IsTrue(undoneMerge.Outcomes.All(o => o.Succeeded), TestStash.Failures(undoneMerge.Outcomes));
        Assert.IsTrue(undoneMerge.PinsRestored);
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));

        // 3. Merge unpinned -> pinned: destination stays at its own place; Undo keeps it there.
        var unpinnedMerge = await store.RenameTag("other", "first");
        Assert.IsTrue(unpinnedMerge.Succeeded, unpinnedMerge.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));
        var undoneUnpinnedMerge = await store.UndoItemFacts(unpinnedMerge.Value!.Receipt!);
        Assert.IsTrue(undoneUnpinnedMerge.PinsRestored);
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));

        // 4. Rename unpinned -> unpinned, pin destination in between, Undo unpins destination.
        var unpinnedRename = await store.RenameTag("other", "fresh");
        Assert.IsTrue(unpinnedRename.Succeeded, unpinnedRename.Failure?.ToString());
        Assert.IsTrue((await store.PinTag("fresh")).Succeeded);
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target", "fresh" }, await Pinned(store));
        var undoneUnpinnedRename = await store.UndoItemFacts(unpinnedRename.Value!.Receipt!);
        Assert.IsTrue(undoneUnpinnedRename.PinsRestored);
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));
        // Even if fresh is added again, it is not pinned.
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([b], "fresh")));
        CollectionAssert.AreEqual(new[] { "first", "src", "last", "target" }, await Pinned(store));

        // 5. Rename unpinned -> unpinned with no pins before or after: PinsRestored is false.
        var plainRename = await store.RenameTag("other", "plain");
        Assert.IsTrue(plainRename.Succeeded, plainRename.Failure?.ToString());
        var undonePlain = await store.UndoItemFacts(plainRename.Value!.Receipt!);
        Assert.IsFalse(undonePlain.PinsRestored);
    }

    [TestMethod]
    public async Task RenameUndoRestoresPinsWhenAnyCarrierSurvivesAndChangesNoPinWhenNoneSurvives()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var i1 = await stash.Import("one", TestStash.Bytes(1));
        var i2 = await stash.Import("two", TestStash.Bytes(2));
        var bystander = await stash.Import("bystander", TestStash.Bytes(3));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([i1, i2], "src")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([bystander], "tail")));
        Assert.IsTrue((await store.PinTag("src")).Succeeded);
        Assert.IsTrue((await store.PinTag("tail")).Succeeded);

        // Case 1: every carrier deleted before Undo -> refused for each item, no pin changes.
        var firstRename = await store.RenameTag("src", "dst");
        Assert.IsTrue(firstRename.Succeeded, firstRename.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "dst", "tail" }, await Pinned(store));
        var deletedAll = await store.Delete([i1.Id, i2.Id]);
        Assert.IsTrue(deletedAll.All(o => o.Succeeded));

        var refusedUndo = await store.UndoItemFacts(firstRename.Value!.Receipt!);
        Assert.IsTrue(refusedUndo.Outcomes.All(o => !o.Succeeded && o.Failure!.Refused));
        Assert.IsEmpty(refusedUndo.Changes);
        Assert.IsFalse(refusedUndo.PinsRestored);

        // Verify stored pins did not change: restoring the deleted items still shows dst pinned, not src.
        Assert.IsTrue((await store.UndoDelete([.. deletedAll.Select(o => o.Value!)])).All(o => o.Succeeded));
        CollectionAssert.AreEqual(new[] { "dst", "tail" }, await Pinned(store));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([bystander], "src")));
        CollectionAssert.AreEqual(new[] { "dst", "tail" }, await Pinned(store));
        Assert.AreEqual("", TestStash.Failures(await store.RemoveTag([bystander], "src")));

        // Case 2: one of two carriers deleted before Undo -> surviving carrier gets tag back and pins revert.
        var secondRename = await store.RenameTag("dst", "moved");
        Assert.IsTrue(secondRename.Succeeded, secondRename.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "moved", "tail" }, await Pinned(store));
        var deletedOne = (await store.Delete([i1.Id])).Single();
        Assert.IsTrue(deletedOne.Succeeded);

        var partialUndo = await store.UndoItemFacts(secondRename.Value!.Receipt!);
        Assert.IsFalse(partialUndo.Outcomes[0].Succeeded);
        Assert.IsTrue(partialUndo.Outcomes[1].Succeeded);
        Assert.HasCount(1, partialUndo.Changes);
        Assert.IsTrue(partialUndo.PinsRestored);
        CollectionAssert.AreEqual(new[] { "dst", "tail" }, await Pinned(store));
    }

    [TestMethod]
    public async Task RemoveFromAllAndDeleteHideAPinnedTagAndUndoOrRetaggingRestoresItInPlace()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var keeper = await stash.Import("keeper", TestStash.Bytes(1));
        var lone = await stash.Import("lone", TestStash.Bytes(2));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([keeper], "first last")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([lone], "mid")));
        Assert.IsTrue((await store.PinTag("first")).Succeeded);
        Assert.IsTrue((await store.PinTag("mid")).Succeeded);
        Assert.IsTrue((await store.PinTag("last")).Succeeded);
        CollectionAssert.AreEqual(new[] { "first", "mid", "last" }, await Pinned(store));

        // Remove from all hides it; Undo restores it in place.
        var removed = await store.RemoveTagFromAll("mid", 1);
        Assert.IsTrue(removed.Succeeded, removed.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "first", "last" }, await Pinned(store));

        var undoneRemove = await store.UndoItemFacts(removed.Value!.Receipt!);
        Assert.IsTrue(undoneRemove.Outcomes.All(o => o.Succeeded));
        CollectionAssert.AreEqual(new[] { "first", "mid", "last" }, await Pinned(store));

        // Delete of its last item hides it; Undo restores it in place.
        var deleted = (await store.Delete([lone.Id])).Single();
        Assert.IsTrue(deleted.Succeeded, deleted.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "first", "last" }, await Pinned(store));

        var undoneDelete = (await store.UndoDelete([deleted.Value!])).Single();
        Assert.IsTrue(undoneDelete.Succeeded, undoneDelete.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { "first", "mid", "last" }, await Pinned(store));

        // Removing the tag and giving it again with different casing restores it in place under the new spelling.
        Assert.AreEqual("", TestStash.Failures(await store.RemoveTag([lone], "mid")));
        CollectionAssert.AreEqual(new[] { "first", "last" }, await Pinned(store));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([keeper], "MID")));
        CollectionAssert.AreEqual(new[] { "first", "MID", "last" }, await Pinned(store));
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task MoveCarriesPinnedTagsInOrder()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.ImportFixture("item", "still.png");
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "alpha beta")));
        Assert.IsTrue((await store.PinTag("beta")).Succeeded);
        Assert.IsTrue((await store.PinTag("alpha")).Succeeded);

        var chosen = MovingStash.Chosen(stash);
        var moved = await store.Move(MovingStash.Keeper(stash, []), chosen);
        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);

        stash.Close();
        var opening = await StashStore.Open(chosen, stash.RecycleBin, stash.Retry, stash.Clock, openWithRoot: stash.OpenWithRoot);
        using var movedStore = opening.Store!;
        Assert.IsEmpty(opening.Failures, string.Join("; ", opening.Failures));
        CollectionAssert.AreEqual(new[] { "beta", "alpha" }, await Pinned(movedStore));
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ImportReplacesPinnedTagsWithTheExportsAndMigratesAVersionFiveExport()
    {
        using var source = new TestStash();
        var sourceStore = await source.OpenCleanly();
        var sItem = await source.ImportFixture("source", "still.png");
        Assert.AreEqual("", TestStash.Failures(await sourceStore.AddTag([sItem], "y z")));
        Assert.IsTrue((await sourceStore.PinTag("z")).Succeeded);
        Assert.IsTrue((await sourceStore.PinTag("y")).Succeeded);
        var archive = await Export(source, MovingStash.Keeper(source, []));

        using var target = new TestStash();
        var targetStore = await target.OpenCleanly();
        var tItem = await target.ImportFixture("target", "transparent.png");
        Assert.AreEqual("", TestStash.Failures(await targetStore.AddTag([tItem], "x")));
        Assert.IsTrue((await targetStore.PinTag("x")).Succeeded);
        CollectionAssert.AreEqual(new[] { "x" }, await Pinned(targetStore));

        var imported = await targetStore.Import(MovingStash.Keeper(target, []), archive);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        var reopened = await target.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "z", "y" }, await Pinned(reopened));
        var importedItem = (await target.All()).Single();
        Assert.AreEqual("", TestStash.Failures(await reopened.AddTag([importedItem], "x")));
        CollectionAssert.AreEqual(new[] { "z", "y" }, await Pinned(reopened), "replaced stash's pin did not leak into the imported stash");

        // A version-5 export imports with every tag and nothing pinned.
        var v5File = source.Outside("v5-stash.db");
        File.WriteAllBytes(v5File, Entry(archive, StashFolder.StoreFileName));
        VersionFiveStore.Make(v5File);
        var v5Archive = Rewritten(archive, source.Outside("v5.zip"),
            (StashFolder.StoreFileName, File.ReadAllBytes(v5File)),
            ("manifest.json", Manifest(storeVersion: 5, items: 1)));

        var importedV5 = await reopened.Import(MovingStash.Keeper(target, []), v5Archive);
        Assert.IsTrue(importedV5.Succeeded, importedV5.Failure?.ToString());
        target.Close();
        var reopenedV5 = await target.OpenCleanly();
        Assert.AreEqual((long)StoreSchema.CurrentVersion, StoreVersion(target.Folder.StoreFile));
        Assert.IsEmpty(await Pinned(reopenedV5));
        var v5Item = (await target.All()).Single();
        CollectionAssert.AreEqual(new[] { "y", "z" }, v5Item.Tags.ToArray());
        Assert.IsTrue((await reopenedV5.PinTag("y")).Succeeded);
        CollectionAssert.AreEqual(new[] { "y" }, await Pinned(reopenedV5));
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    [DataRow("DROP TABLE pinned_tags")]
    [DataRow("DROP TABLE pinned_tags; CREATE TABLE pinned_tags (tag TEXT NOT NULL)")]
    [DataRow("CREATE INDEX extra_pin_index ON pinned_tags(tag)")]
    [DataRow("INSERT INTO pinned_tags (tag, pin_order) VALUES ('Δ', 1), ('δ', 2)")]
    [DataRow("INSERT INTO pinned_tags (tag, pin_order) VALUES ('bad', 'not-an-int')")]
    [DataRow("INSERT INTO pinned_tags (tag, pin_order) VALUES ('two words', 1)")]
    [DataRow("INSERT INTO pinned_tags (tag, pin_order) VALUES ('y', 1); UPDATE sqlite_sequence SET seq = 9223372036854775807 WHERE name = 'pinned_tags'")]
    public async Task AnArchiveClaimingVersionSixWithoutItsPinnedTagsSchemaIsRefusedBeforeReplacement(string corruption)
    {
        using var source = new TestStash();
        var sourceStore = await source.OpenCleanly();
        var sItem = await source.ImportFixture("incoming", "still.png");
        Assert.AreEqual("", TestStash.Failures(await sourceStore.AddTag([sItem], "y")));
        var archive = WithStore(await Export(source, MovingStash.Keeper(source, [])), source.Outside("broken-v6.zip"), corruption);

        using var target = new TestStash();
        var targetStore = await target.OpenCleanly();
        var outgoing = await target.ImportFixture("outgoing", "transparent.png");
        Assert.AreEqual("", TestStash.Failures(await targetStore.AddTag([outgoing], "x")));
        Assert.IsTrue((await targetStore.PinTag("x")).Succeeded);

        var imported = await targetStore.Import(MovingStash.Keeper(target, []), archive);

        Assert.IsFalse(imported.Succeeded);
        Assert.IsTrue(imported.Failure!.Refused, imported.Failure.Sentence);
        Assert.AreEqual("broken-v6.zip", imported.Failure.Subject);
        Assert.AreEqual(TransferReasons.NotAnExport, imported.Failure.Reason);
        Assert.AreEqual(outgoing.Name, (await target.All()).Single().Name);
        CollectionAssert.AreEqual(new[] { "x" }, await Pinned(targetStore));
        Assert.IsEmpty(Beside(target));
    }

    [TestMethod]
    public async Task ARefusalWritingPinsDuringRenameRollsBackBothTagsAndPins()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.Import("item", TestStash.Bytes(1));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "src")));
        Assert.IsTrue((await store.PinTag("src")).Succeeded);
        var tagsBefore = stash.TagRows();
        stash.SqlWhileOpen("""
            CREATE TRIGGER refuse_pin_update BEFORE UPDATE ON pinned_tags
            BEGIN SELECT RAISE(FAIL, 'refused pin update'); END
            """);

        var renamed = await store.RenameTag("src", "dst");

        Assert.IsFalse(renamed.Succeeded);
        StringAssert.Contains(renamed.Failure!.Reason, "refused pin update");
        CollectionAssert.AreEqual(tagsBefore, stash.TagRows());
        CollectionAssert.AreEqual(new[] { "src" }, await Pinned(store));
    }

    [TestMethod]
    public async Task ChainedRenamesAndUndosKeepPinOrderStable()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.Import("item", TestStash.Bytes(1));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "A X")));
        Assert.IsTrue((await store.PinTag("A")).Succeeded);
        Assert.IsTrue((await store.PinTag("X")).Succeeded);

        var ab = await store.RenameTag("A", "B");
        Assert.IsTrue(ab.Succeeded, ab.Failure?.ToString());
        var bc = await store.RenameTag("B", "C");
        Assert.IsTrue(bc.Succeeded, bc.Failure?.ToString());

        var undoAb = await store.UndoItemFacts(ab.Value!.Receipt!);
        Assert.IsTrue(undoAb.PinsRestored);
        var orderBefore = await Pinned(store);
        CollectionAssert.AreEqual(new[] { "C", "A", "X" }, orderBefore);

        var cb = await store.RenameTag("C", "B");
        Assert.IsTrue(cb.Succeeded, cb.Failure?.ToString());
        var undoCb = await store.UndoItemFacts(cb.Value!.Receipt!);
        Assert.IsTrue(undoCb.PinsRestored);
        CollectionAssert.AreEqual(orderBefore, await Pinned(store), "reversing the later rename keeps the prior pin order");
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    [DataRow("UTF-16le")]
    [DataRow("UTF-16be")]
    public async Task ImportPreservesPinnedTagsInEitherSQLiteUtf16Encoding(string encoding)
    {
        using var source = new TestStash();
        Directory.CreateDirectory(source.Folder.Root);
        source.Sql($"PRAGMA encoding = '{encoding}'; CREATE TABLE seed (value); DROP TABLE seed;");
        var sourceStore = await source.OpenCleanly();
        var item = await source.ImportFixture("item", "still.png");
        Assert.AreEqual("", TestStash.Failures(await sourceStore.AddTag([item], "éclair 😺")));
        Assert.IsTrue((await sourceStore.PinTag("éclair")).Succeeded);
        Assert.IsTrue((await sourceStore.PinTag("😺")).Succeeded);
        var archive = await Export(source, MovingStash.Keeper(source, []));

        using var target = new TestStash();
        var targetStore = await target.OpenCleanly();
        var imported = await targetStore.Import(MovingStash.Keeper(target, []), archive);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        var reopened = await target.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "éclair", "😺" }, await Pinned(reopened));
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ExportWithEmbeddedNullPinAndHighPinOrderImportsCleanlyAndAppendsNextPin()
    {
        using var source = new TestStash();
        var sourceStore = await source.OpenCleanly();
        var item = await source.ImportFixture("item", "still.png");
        Assert.AreEqual("", TestStash.Failures(await sourceStore.AddTag([item], "ca\0t dog")));
        Assert.IsTrue((await sourceStore.PinTag("ca\0t")).Succeeded);
        var exported = await Export(source, MovingStash.Keeper(source, []));
        var highOrder = WithStore(exported, source.Outside("high-order.zip"), "UPDATE pinned_tags SET pin_order = 65");

        using var target = new TestStash();
        var targetStore = await target.OpenCleanly();
        var imported = await targetStore.Import(MovingStash.Keeper(target, []), highOrder);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        var reopened = await target.OpenCleanly();
        Assert.IsTrue((await reopened.PinTag("dog")).Succeeded);
        CollectionAssert.AreEqual(new[] { "ca\0t", "dog" }, await Pinned(reopened));
    }

    [TestMethod]
    public async Task MovePinnedTagReordersBeforeAndAfterKeepsRowIdsSequentialOrderAndPersistsAcrossReopen()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var item = await stash.Import("item", TestStash.Bytes(1));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([item], "Alpha Beta Gamma Delta")));
        Assert.IsTrue((await store.PinTag("Alpha")).Succeeded);
        Assert.IsTrue((await store.PinTag("Beta")).Succeeded);
        Assert.IsTrue((await store.PinTag("Gamma")).Succeeded);
        Assert.IsTrue((await store.PinTag("Delta")).Succeeded);
        var idsBefore = PinRows(stash).ToDictionary(r => r.Tag, r => r.Id, StringComparer.OrdinalIgnoreCase);

        // Move Delta before Alpha (after: false).
        Assert.IsTrue((await store.MovePinnedTag("delta", "ALPHA", after: false)).Succeeded);
        CollectionAssert.AreEqual(new[] { "Delta", "Alpha", "Beta", "Gamma" }, await Pinned(store));
        var afterFirst = PinRows(stash);
        CollectionAssert.AreEqual(new[] { 1L, 2L, 3L, 4L }, afterFirst.Select(r => r.Order).ToArray());
        foreach (var row in afterFirst)
        {
            Assert.AreEqual(idsBefore[row.Tag], row.Id, $"row id for {row.Tag} stays intact");
        }

        // Move Alpha after Gamma (after: true).
        Assert.IsTrue((await store.MovePinnedTag("Alpha", "Gamma", after: true)).Succeeded);
        CollectionAssert.AreEqual(new[] { "Delta", "Beta", "Gamma", "Alpha" }, await Pinned(store));
        CollectionAssert.AreEqual(new[] { 1L, 2L, 3L, 4L }, PinRows(stash).Select(r => r.Order).ToArray());

        // No-op moves: SameWord and already in place bump no ListingVersion.
        var versionBefore = store.ListingVersion;
        Assert.IsTrue((await store.MovePinnedTag("Beta", "BETA", after: false)).Succeeded);
        Assert.IsTrue((await store.MovePinnedTag("Beta", "Delta", after: true)).Succeeded);
        Assert.IsTrue((await store.MovePinnedTag("Beta", "Gamma", after: false)).Succeeded);
        Assert.AreEqual(versionBefore, store.ListingVersion, "no-op move writes nothing and bumps no ListingVersion");

        // Persists across reopen.
        stash.Close();
        var reopened = await stash.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "Delta", "Beta", "Gamma", "Alpha" }, await Pinned(reopened));
    }

    [TestMethod]
    public async Task MovePinnedTagPreservesDormantRowsRelativePlacesAndRestoresThemInPlace()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var keeper = await stash.Import("keeper", TestStash.Bytes(1));
        var lone = await stash.Import("lone", TestStash.Bytes(2));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([keeper], "first last")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([lone], "dormant")));
        Assert.IsTrue((await store.PinTag("first")).Succeeded);
        Assert.IsTrue((await store.PinTag("dormant")).Succeeded);
        Assert.IsTrue((await store.PinTag("last")).Succeeded);

        // Make dormant lose its last carrier; it stays in pinned_tags between first and last.
        Assert.AreEqual("", TestStash.Failures(await store.RemoveTag([lone], "dormant")));
        CollectionAssert.AreEqual(new[] { "first", "last" }, await Pinned(store));

        // Move last before first: dormant remains after first.
        Assert.IsTrue((await store.MovePinnedTag("last", "first", after: false)).Succeeded);
        CollectionAssert.AreEqual(new[] { "last", "first" }, await Pinned(store));
        CollectionAssert.AreEqual(new[] { "last", "first", "dormant" }, PinRows(stash).Select(r => r.Tag).ToArray());

        // Re-tagging dormant revives it in its preserved slot after first.
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([lone], "dormant")));
        CollectionAssert.AreEqual(new[] { "last", "first", "dormant" }, await Pinned(store));
    }

    [TestMethod]
    public async Task MovePinnedTagRefusesMissingUnpinnedAndUnpinnedNeighborWithoutBumpingListingVersion()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var listed = await stash.Import("listed", TestStash.Bytes(1));
        var deletedItem = await stash.Import("deleted", TestStash.Bytes(2));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([listed], "pinnedA pinnedB unpinned")));
        Assert.AreEqual("", TestStash.Failures(await store.AddTag([deletedItem], "gone")));
        Assert.IsTrue((await store.PinTag("pinnedA")).Succeeded);
        Assert.IsTrue((await store.PinTag("pinnedB")).Succeeded);
        Assert.IsTrue((await store.PinTag("gone")).Succeeded);
        Assert.IsTrue((await store.Delete([deletedItem.Id])).Single().Succeeded);

        var versionBefore = store.ListingVersion;

        // 1. Tag has no listed carrier (never existed or deleted).
        foreach (var missing in new[] { "never", "gone" })
        {
            var res = await store.MovePinnedTag(missing, "pinnedA", after: false);
            Assert.IsFalse(res.Succeeded);
            Assert.IsTrue(res.Failure!.Refused);
            Assert.AreEqual(PinnedTags.MoveAction, res.Failure.Action);
            Assert.AreEqual($"#{missing}", res.Failure.Subject);
            StringAssert.Contains(res.Failure.Reason, "no item carries");
        }

        // 2. Tag is live but not in pinned_tags.
        var notPinned = await store.MovePinnedTag("unpinned", "pinnedA", after: false);
        Assert.IsFalse(notPinned.Succeeded);
        Assert.IsTrue(notPinned.Failure!.Refused);
        Assert.AreEqual(PinnedTags.MoveAction, notPinned.Failure.Action);
        Assert.AreEqual("#unpinned", notPinned.Failure.Subject);
        Assert.AreEqual("it is no longer pinned", notPinned.Failure.Reason);

        // 3. Neighbor has no listed carrier or is not in pinned_tags.
        foreach (var badNeighbor in new[] { "never", "gone", "unpinned" })
        {
            var res = await store.MovePinnedTag("pinnedA", badNeighbor, after: true);
            Assert.IsFalse(res.Succeeded);
            Assert.IsTrue(res.Failure!.Refused);
            Assert.AreEqual(PinnedTags.MoveAction, res.Failure.Action);
            Assert.AreEqual("#pinnedA", res.Failure.Subject);
            Assert.AreEqual($"#{badNeighbor} is no longer pinned", res.Failure.Reason);
        }

        Assert.AreEqual(versionBefore, store.ListingVersion);
        CollectionAssert.AreEqual(new[] { "pinnedA", "pinnedB" }, await Pinned(store));
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ReorderedPinnedTagsCarryThroughMoveExportAndImport()
    {
        using var source = new TestStash();
        var sourceStore = await source.OpenCleanly();
        var item = await source.ImportFixture("pic", "still.png");
        Assert.AreEqual("", TestStash.Failures(await sourceStore.AddTag([item], "one two three")));
        Assert.IsTrue((await sourceStore.PinTag("one")).Succeeded);
        Assert.IsTrue((await sourceStore.PinTag("two")).Succeeded);
        Assert.IsTrue((await sourceStore.PinTag("three")).Succeeded);
        Assert.IsTrue((await sourceStore.MovePinnedTag("three", "one", after: false)).Succeeded);
        CollectionAssert.AreEqual(new[] { "three", "one", "two" }, await Pinned(sourceStore));

        // Export & Import preserve the reordered pins.
        var archive = await Export(source, MovingStash.Keeper(source, []));
        using var target = new TestStash();
        var targetStore = await target.OpenCleanly();
        Assert.IsTrue((await targetStore.Import(MovingStash.Keeper(target, []), archive)).Succeeded);
        target.Close();
        var imported = await target.OpenCleanly();
        CollectionAssert.AreEqual(new[] { "three", "one", "two" }, await Pinned(imported));

        // Move preserves the reordered pins too.
        var chosen = MovingStash.Chosen(source);
        Assert.IsTrue((await sourceStore.Move(MovingStash.Keeper(source, []), chosen)).Succeeded);
        source.Close();
        var opening = await StashStore.Open(chosen, source.RecycleBin, source.Retry, source.Clock, openWithRoot: source.OpenWithRoot);
        using var movedStore = opening.Store!;
        Assert.IsEmpty(opening.Failures, string.Join("; ", opening.Failures));
        CollectionAssert.AreEqual(new[] { "three", "one", "two" }, await Pinned(movedStore));
    }

    private static (long Id, string Tag, long Order)[] PinRows(TestStash stash) =>
        [.. stash.SqlQueryWhileOpen("SELECT id, tag, pin_order FROM pinned_tags ORDER BY pin_order, id",
            r => (r.GetInt64(0), r.GetString(1), r.GetInt64(2)))];

    private static async Task<string[]> Pinned(StashStore store)
    {
        var listing = await store.ListAll();
        Assert.IsTrue(listing.Catalogue.Succeeded, listing.Catalogue.Failure?.ToString());
        return [.. listing.Catalogue.Value!.Pinned];
    }
}
