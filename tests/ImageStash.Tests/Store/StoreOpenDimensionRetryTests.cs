using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ExportedStash;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

/// <summary>
/// Legacy upright photo dimension retries across upgrades and restarts (F3, F11, G1, G6, G19, G31, G35, G36, State: The store):
/// held JPEG and WebP originals, v1 unrecorded edited renders, and pending adoption/Undo step facts recover upright dimensions
/// on the next clean open, staged import, and re-export while unrelated items remain usable during holds, and settled v7 opens
/// perform zero photo header reads.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class StoreOpenDimensionRetryTests
{
    [TestMethod]
    public async Task HeldOrientedJpegAndWebPInVersionTwoUpgradeRecoverUprightOnNextCleanOpenExportAndImportAndDoNotRescanAfterSettling()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var jpg = await stash.ImportFixture("portrait-jpg", "oriented-6.jpg");
        var webp = await stash.ImportFixture("portrait-webp", "oriented-6.webp");
        var other = await stash.ImportFixture("other", "oriented-5.jpg");
        stash.Close();

        Unturned(stash, jpg.Id);
        Unturned(stash, webp.Id);
        Unturned(stash, other.Id);
        stash.Sql(VersionThreeStore.WithoutLaterSteps + " PRAGMA user_version = 2");

        // Hold both portrait-jpg and portrait-webp during the initial upgrade open; other opens upright and usable.
        StoreOpening firstOpen = HeldFiles.WhileLocked(jpg.FilePath, () =>
            HeldFiles.WhileLocked(webp.FilePath, () => stash.Open().GetAwaiter().GetResult()));
        Assert.IsNotNull(firstOpen.Store, string.Join("; ", firstOpen.Failures));
        Assert.HasCount(2, firstOpen.Failures, "both held photos are named while opening continues (G35)");
        CollectionAssert.AreEquivalent(
            new[] { "portrait-jpg.jpg", "portrait-webp.webp" },
            firstOpen.Failures.Select(f => f.Subject).ToList());

        var duringHold = await stash.All();
        Assert.AreEqual((40, 24), Size(duringHold.Single(i => i.Id == jpg.Id)));
        Assert.AreEqual((40, 24), Size(duringHold.Single(i => i.Id == webp.Id)));
        Assert.AreEqual((24, 40), Size(duringHold.Single(i => i.Id == other.Id)), "unrelated items recover and remain usable (G35)");
        stash.Close();

        // Next clean open (already migrated to CurrentVersion) retries only the held rows and recovers upright 24 x 40.
        await stash.OpenCleanly();
        var afterRetry = await stash.All();
        var recoveredJpg = afterRetry.Single(i => i.Id == jpg.Id);
        var recoveredWebp = afterRetry.Single(i => i.Id == webp.Id);
        Assert.AreEqual((24, 40), Size(recoveredJpg), "held JPEG recovers upright 24 x 40 on next clean open (G6, G19, G31)");
        Assert.AreEqual((24, 40), Size(recoveredWebp), "held WebP recovers upright 24 x 40 on next clean open (G6, G19, G31)");
        StringAssert.Contains(PreviewFacts.Lines(recoveredJpg, 1024, new UseHistory(0, null), LayerList.Empty, stash.Clock.Now, TimeZoneInfo.Utc)[0], "24 × 40");
        StringAssert.Contains(PreviewFacts.Lines(recoveredWebp, 1024, new UseHistory(0, null), LayerList.Empty, stash.Clock.Now, TimeZoneInfo.Utc)[0], "24 × 40");
        var tiles = JustifiedRows.Layout([recoveredJpg, recoveredWebp], 600, 96).SelectMany(r => r.Tiles).ToDictionary(t => t.Id);
        Assert.IsLessThan(tiles[jpg.Id].Height, tiles[jpg.Id].Width, "recovered JPEG lays out as upright portrait tile (G6)");
        Assert.IsLessThan(tiles[webp.Id].Height, tiles[webp.Id].Width, "recovered WebP lays out as upright portrait tile (G6)");

        // Re-export and import into a fresh stash carries the recovered upright dimensions cleanly (G36).
        var archive = await Export(stash, Keeper(stash, []));
        stash.Close();

        // Subsequent clean open performs zero photo header reads: locking all photo files still opens with zero failures!
        StoreOpening settledOpen = HeldFiles.WhileLocked(jpg.FilePath, () =>
            HeldFiles.WhileLocked(webp.FilePath, () =>
                HeldFiles.WhileLocked(other.FilePath, () => stash.Open().GetAwaiter().GetResult())));
        Assert.IsNotNull(settledOpen.Store, string.Join("; ", settledOpen.Failures));
        Assert.IsEmpty(settledOpen.Failures, "settled opens must scan zero photo headers (G1, G31)");
        stash.Close();

        using var imported = new TestStash();
        var target = await imported.OpenCleanly();
        var result = await target.Import(Keeper(imported, []), archive);
        Assert.IsTrue(result.Succeeded, result.Failure?.Sentence);
        imported.Close();
        await imported.OpenCleanly();
        var importedItems = await imported.All();
        Assert.AreEqual((24, 40), Size(importedItems.Single(i => i.Name == "portrait-jpg")));
        Assert.AreEqual((24, 40), Size(importedItems.Single(i => i.Name == "portrait-webp")));
    }

    [TestMethod]
    public async Task HeldVersionOneUnrecordedRenderRecoversAllSixFactsOnNextCleanOpen()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var edited = await stash.ImportFixture("edited", "oriented-6.jpg");
        var saved = await stash.SaveEdit(edited, new LayerList([new HideLayer(new(0, 0, 4, 4), HideKind.Black, null)]));
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        stash.Close();

        // Version 1 recorded no finished_* facts, and its render was 40 x 24 unturned while original is 24 x 40 upright.
        File.WriteAllBytes(saved.Value!.FilePath, MediaFixtures.Bytes("oriented-1.jpg"));
        Unturned(stash, edited.Id);
        VersionOneStore.Make(stash.Folder.StoreFile);

        // Hold the edited render during the v1 upgrade so finished_* facts remain NULL.
        StoreOpening heldOpen = HeldFiles.WhileLocked(saved.Value.FilePath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(heldOpen.Store, string.Join("; ", heldOpen.Failures));
        Assert.AreEqual(new Failure("Read the picture", Path.GetFileName(saved.Value.FilePath), HeldFileRetry.HeldReason), heldOpen.Failures.Single());
        stash.Close();

        // Next clean open recovers the unrecorded render facts (40 x 24) while keeping the original upright (24 x 40).
        await stash.OpenCleanly();
        var listed = (await stash.All()).Single(i => i.Id == edited.Id);
        var edit = await stash.Store!.ForEdit(edited.Id);
        stash.Close();

        Assert.AreEqual(new MediaFacts(ImageFormat.Jpeg, 40, 24, false, 1, 0), listed.Facts, "render facts recovered on next clean open");
        Assert.AreEqual((24, 40), (edit.Value!.OriginalFacts.Width, edit.Value.OriginalFacts.Height));
    }

    [TestMethod]
    public async Task HeldPendingAdoptionPhotoInVersionTwoUpgradeRecoversUprightOnNextCleanOpen()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        await OpenedWith.AwaitingRewrite(stash, cat, MediaFixtures.Bytes("oriented-6.jpg"));
        using (TestStash.Hold(cat.FilePath))
        {
            Assert.AreEqual(HeldFileRetry.HeldReason, (await stash.Store!.AdoptRewrite(cat.Id)).Failure?.Reason);
        }

        stash.Close();
        // Simulate PlaceAdopted already moved onto disk (root) while the final DB transaction hadn't run yet,
        // carrying legacy pre-orientation 40 x 24 facts in pending_steps.
        var stepsJson = stash.SqlQuery("SELECT pending_steps FROM items WHERE id = $id", r => r.GetString(0), ("$id", cat.Id)).Single();
        var steps = PendingStep.Decode(stepsJson);
        var hold = steps.Single(s => s.Step == PendingStep.HoldInWork);
        var place = steps.Single(s => s.Step == PendingStep.PlaceAdopted);
        File.Move(hold.FromPath(stash.Folder), hold.ToPath(stash.Folder));
        File.Move(place.FromPath(stash.Folder), place.ToPath(stash.Folder));
        stash.Sql("UPDATE items SET pending_steps = replace(pending_steps, '\"width\":24,\"height\":40', '\"width\":40,\"height\":24') WHERE id = $id", ("$id", cat.Id));
        stash.Sql(VersionThreeStore.WithoutLaterSteps + " PRAGMA user_version = 2");

        // Lock the placed adopted photo during v2 upgrade: RecordedSizePass cannot read it, Resolve finishes the SQLite
        // commit with 40 x 24, and the row must remain marked owed for the next clean open!
        var adoptedPath = place.ToPath(stash.Folder);
        StoreOpening heldOpen = HeldFiles.WhileLocked(adoptedPath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(heldOpen.Store, string.Join("; ", heldOpen.Failures));
        Assert.IsTrue(heldOpen.Failures.Any(f => f.Subject == Path.GetFileName(adoptedPath) && f.Reason == HeldFileRetry.HeldReason));
        Assert.AreEqual((40, 24), Size((await stash.All()).Single(i => i.Id == cat.Id)));
        stash.Close();

        // Next clean open recovers the adopted photo's upright 24 x 40 dimensions.
        await stash.OpenCleanly();
        var recovered = (await stash.All()).Single(i => i.Id == cat.Id);
        Assert.AreEqual((ImageFormat.Jpeg, 24, 40), (recovered.Facts.Format, recovered.Facts.Width, recovered.Facts.Height));
    }

    [TestMethod]
    public async Task AlreadyMigratedVersionSixStoreRecoversHeldJpegWebPAndRenderFactsOnCleanOpenStagedImportAndReExportWithZeroRescanAfter()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var jpg = await stash.ImportFixture("portrait-jpg", "oriented-6.jpg");
        var webp = await stash.ImportFixture("portrait-webp", "oriented-6.webp");
        var edited = await stash.ImportFixture("edited", "oriented-8.jpg");
        var saved = await stash.SaveEdit(edited, new LayerList([new HideLayer(new(0, 0, 4, 4), HideKind.Black, null)]));
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        stash.Close();

        // Simulate an already-migrated version-6 store left with unturned dimensions and unrecorded v1 render facts.
        File.WriteAllBytes(saved.Value!.FilePath, MediaFixtures.Bytes("oriented-1.jpg"));
        Unturned(stash, jpg.Id);
        Unturned(stash, webp.Id);
        Unturned(stash, edited.Id);
        stash.Sql("""
            UPDATE items SET finished_format = NULL, finished_width = NULL, finished_height = NULL,
                             finished_animated = NULL, finished_frame_count = NULL, finished_duration_ms = NULL
            WHERE id = $id
            """, ("$id", edited.Id));
        VersionSixStore.Make(stash.Folder.StoreFile);
        Assert.AreEqual(6L, StoreVersion(stash.Folder.StoreFile));

        // Hold portrait-jpg during the v6 -> v7 upgrade: webp and edited recover immediately, jpg is marked owed.
        StoreOpening upgradeOpen = HeldFiles.WhileLocked(jpg.FilePath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(upgradeOpen.Store, string.Join("; ", upgradeOpen.Failures));
        Assert.AreEqual(new Failure("Read the picture", "portrait-jpg.jpg", HeldFileRetry.HeldReason), upgradeOpen.Failures.Single());
        var afterUpgrade = await stash.All();
        Assert.AreEqual((40, 24), Size(afterUpgrade.Single(i => i.Id == jpg.Id)));
        Assert.AreEqual((24, 40), Size(afterUpgrade.Single(i => i.Id == webp.Id)));
        Assert.AreEqual((40, 24), Size(afterUpgrade.Single(i => i.Id == edited.Id)), "edited lists by recovered render facts");

        // Export while jpg is still marked owed (v7 archive with size_check_owed = 1) and import into another stash:
        // staged OpenStaged retries owed rows before swap so the imported stash is immediately upright!
        var owedArchive = await Export(stash, Keeper(stash, []));
        stash.Close();
        Assert.AreEqual(7L, StoreVersion(stash.Folder.StoreFile));
        Assert.AreEqual(1L, stash.SqlQuery("SELECT size_check_owed FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", jpg.Id)).Single());
        Assert.AreEqual(0L, stash.SqlQuery("SELECT size_check_owed FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", webp.Id)).Single());

        using (var stagedTarget = new TestStash())
        {
            var targetStore = await stagedTarget.OpenCleanly();
            var importedOwed = await targetStore.Import(Keeper(stagedTarget, []), owedArchive);
            Assert.IsTrue(importedOwed.Succeeded, importedOwed.Failure?.Sentence);
            stagedTarget.Close();
            await stagedTarget.OpenCleanly();
            var importedItems = await stagedTarget.All();
            Assert.AreEqual((24, 40), Size(importedItems.Single(i => i.Name == "portrait-jpg")));
            Assert.AreEqual((24, 40), Size(importedItems.Single(i => i.Name == "portrait-webp")));
        }

        // Next clean open on the original stash clears size_check_owed and recovers portrait-jpg upright.
        await stash.OpenCleanly();
        var settled = await stash.All();
        Assert.AreEqual((24, 40), Size(settled.Single(i => i.Id == jpg.Id)));
        var editView = await stash.Store!.ForEdit(edited.Id);
        Assert.AreEqual((24, 40), (editView.Value!.OriginalFacts.Width, editView.Value.OriginalFacts.Height));
        stash.Close();
        Assert.AreEqual(0L, stash.SqlQuery("SELECT COUNT(*) FROM items WHERE size_check_owed <> 0", r => r.GetInt64(0)).Single());

        // Subsequent open performs zero photo header reads even with all photo files locked.
        StoreOpening cleanOpen = HeldFiles.WhileLocked(jpg.FilePath, () =>
            HeldFiles.WhileLocked(webp.FilePath, () =>
                HeldFiles.WhileLocked(saved.Value.FilePath, () => stash.Open().GetAwaiter().GetResult())));
        Assert.IsNotNull(cleanOpen.Store, string.Join("; ", cleanOpen.Failures));
        Assert.IsEmpty(cleanOpen.Failures);
    }

    [TestMethod]
    public async Task StagedImportOfAlreadyMigratedVersionSixArchiveRecoversUnturnedPhotosUpright()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("portrait-webp", "oriented-6.webp");
        var exported = await Export(source, Keeper(source, []));
        var v6Archive = Rewritten(
            WithStore(exported, source.Outside("v6-unturned.zip"),
                $"{VersionSixStore.WithoutSeventhStep}\nUPDATE items SET width = 40, height = 24;\nPRAGMA user_version = 6;"),
            source.Outside("v6-manifest.zip"),
            ("manifest.json", Manifest(storeVersion: 6, items: 1)));

        using var target = new TestStash();
        var store = await target.OpenCleanly();
        var imported = await store.Import(Keeper(target, []), v6Archive);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        target.Close();

        await target.OpenCleanly();
        var listed = (await target.All()).Single();
        Assert.AreEqual((24, 40), Size(listed), "staged import of v6 archive upgrades to v7 and recovers upright WebP");
    }

    [TestMethod]
    public async Task PendingRevertRollbackPreservesAndRecoversOwedVersionOneRenderFacts()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var edited = await stash.ImportFixture("edited", "still.png");
        var saved = await stash.SaveEdit(edited, new LayerList([new CropLayer(new(0, 0, 4, 4))]));
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        stash.Close();

        // Version 1 store with unrecorded edited render (4 x 4 crop of 8 x 6 still.png); hold render during v1 -> v7.
        VersionOneStore.Make(stash.Folder.StoreFile);
        StoreOpening heldOpen = HeldFiles.WhileLocked(saved.Value!.FilePath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(heldOpen.Store);

        // Now start a Revert that fails on MoveToRoot because originals\still.png is held, then restart while still held.
        var origPath = stash.Folder.InOriginals(Path.GetFileName(edited.FilePath));
        using (TestStash.Hold(origPath))
        {
            var reverted = await heldOpen.Store!.Revert(saved.Value);
            Assert.IsFalse(reverted.Succeeded);
        }

        stash.Close();
        StoreOpening reopened;
        using (TestStash.Hold(origPath))
        {
            reopened = await stash.Open();
        }

        Assert.IsNotNull(reopened.Store);
        var listed = (await stash.All()).Single(i => i.Id == edited.Id);
        Assert.AreEqual((4, 4), Size(listed), "post-Resolve recovery reads the 4 x 4 render facts after Revert rolls back");
        stash.Close();
        Assert.AreEqual(0L, stash.SqlQuery("SELECT size_check_owed FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", edited.Id)).Single());
    }

    [TestMethod]
    public async Task PendingAdoptionRollbackPreservesAndRecoversOwedJpegOriginalDimensions()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var photo = await stash.ImportFixture("photo", "oriented-6.jpg");
        stash.Close();

        Unturned(stash, photo.Id);
        VersionSixStore.Make(stash.Folder.StoreFile);
        StoreOpening heldOpen = HeldFiles.WhileLocked(photo.FilePath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(heldOpen.Store);

        // Adopt a PNG rewrite, letting HoldInWork move photo.jpg into .work\ while PlaceAdopted stays unplaced;
        // remove watched copy so startup does not re-adopt, then lock staged PNG so Resolve rolls back adoption.
        var copy = await OpenedWith.AwaitingRewrite(stash, photo, MediaFixtures.Bytes("still.png"));
        using (TestStash.Hold(photo.FilePath))
        {
            Assert.AreEqual(HeldFileRetry.HeldReason, (await stash.Store!.AdoptRewrite(photo.Id)).Failure?.Reason);
        }

        stash.Close();
        File.Delete(copy);
        var steps = PendingStep.Decode(stash.SqlQuery("SELECT pending_steps FROM items WHERE id = $id", r => r.GetString(0), ("$id", photo.Id)).Single());
        var holdStep = steps.Single(s => s.Step == PendingStep.HoldInWork);
        var placeStep = steps.Single(s => s.Step == PendingStep.PlaceAdopted);
        File.Move(holdStep.FromPath(stash.Folder), holdStep.ToPath(stash.Folder));

        StoreOpening reopened;
        using (TestStash.Hold(placeStep.FromPath(stash.Folder)))
        {
            reopened = await stash.Open();
        }

        Assert.IsNotNull(reopened.Store);
        var listed = (await stash.All()).Single(i => i.Id == photo.Id);
        Assert.AreEqual((24, 40), Size(listed), "post-Resolve recovery reads upright 24 x 40 once adoption rollback restores photo.jpg");
        stash.Close();
        Assert.AreEqual(0L, stash.SqlQuery("SELECT size_check_owed FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", photo.Id)).Single());
    }

    [TestMethod]
    public async Task SaveAsNewItemCopiesOwedFlagSoCopyAlsoRecoversUprightOnNextCleanOpen()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var photo = await stash.ImportFixture("photo", "oriented-6.jpg");
        stash.Close();

        Unturned(stash, photo.Id);
        VersionSixStore.Make(stash.Folder.StoreFile);
        StoreOpening heldOpen = HeldFiles.WhileLocked(photo.FilePath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(heldOpen.Store);

        var copy = await heldOpen.Store!.SaveAsNewItem(photo, LayerList.Empty, null);
        Assert.IsTrue(copy.Succeeded, copy.Failure?.Sentence);
        stash.Close();

        await stash.OpenCleanly();
        var all = await stash.All();
        Assert.AreEqual((24, 40), Size(all.Single(i => i.Id == photo.Id)));
        Assert.AreEqual((24, 40), Size(all.Single(i => i.Id == copy.Value!.Id)), "Save as new item copy inherited owed flag and recovered upright");
    }

    [TestMethod]
    [DataRow(VersionSixStore.WithoutSeventhStep)]
    [DataRow("UPDATE items SET size_check_owed = 2")]
    public async Task TamperedVersionSevenArchiveWithMissingOrInvalidSizeCheckOwedIsRefusedAsNotAnExport(string corruption)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var bad = WithStore(await Export(source, Keeper(source, [])), source.Outside("bad-v7.zip"), corruption);

        using var target = new TestStash();
        var store = await target.OpenCleanly();
        var imported = await store.Import(Keeper(target, []), bad);

        Assert.IsFalse(imported.Succeeded);
        Assert.IsTrue(imported.Failure!.Refused, imported.Failure.Sentence);
        Assert.AreEqual(TransferReasons.NotAnExport, imported.Failure.Reason);
    }

    [TestMethod]
    public async Task AVersionSixStoreWhoseSeventhStepFailsRollsBackToVersionSix()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        await stash.Import("kept");
        stash.Close();
        // Lower user_version to 6 while keeping size_check_owed in place so step 7 fails on duplicate column.
        stash.Sql("PRAGMA user_version = 6");

        var opening = await stash.Open();

        Assert.IsNull(opening.Store);
        Assert.AreEqual("Open the stash", opening.Failures.Single().Action);
        stash.Close();
        Assert.AreEqual(6L, StoreVersion(stash.Folder.StoreFile));
    }

    [TestMethod]
    public async Task HeldOriginalInPendingRevertRollbackStillRecoversReadableRenderFactsImmediately()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var edited = await stash.ImportFixture("edited", "oriented-6.jpg");
        var saved = await stash.SaveEdit(edited, new LayerList([new CropLayer(new(0, 0, 4, 4))]));
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        stash.Close();

        Unturned(stash, edited.Id);
        VersionOneStore.Make(stash.Folder.StoreFile);
        var origPath = stash.Folder.InOriginals(Path.GetFileName(edited.FilePath));
        // Hold both original and render during v1 -> v7 upgrade so finished_format stays NULL and size_check_owed = 1.
        StoreOpening heldUpgrade = HeldFiles.WhileLocked(origPath, () =>
            HeldFiles.WhileLocked(saved.Value!.FilePath, () => stash.Open().GetAwaiter().GetResult()));
        Assert.IsNotNull(heldUpgrade.Store);

        // Start a Revert that fails on MoveToRoot because origPath is held, leaving Revert pending.
        using (TestStash.Hold(origPath))
        {
            Assert.IsFalse((await heldUpgrade.Store!.Revert(saved.Value!)).Succeeded);
        }

        stash.Close();
        // Reopen while ONLY origPath is held exclusively: pre-Resolve fails on origPath, Resolve rolls back Revert,
        // and post-Resolve must still check the readable 4 x 4 render while keeping size_check_owed = 1 for origPath!
        StoreOpening reopened = HeldFiles.WhileLocked(origPath, () => stash.Open().GetAwaiter().GetResult());
        Assert.IsNotNull(reopened.Store);
        var listed = (await stash.All()).Single(i => i.Id == edited.Id);
        Assert.AreEqual((4, 4), Size(listed), "readable 4 x 4 render facts recovered even though original JPEG stayed held");
        stash.Close();
        Assert.AreEqual(1L, stash.SqlQuery("SELECT size_check_owed FROM items WHERE id = $id", r => r.GetInt64(0), ("$id", edited.Id)).Single());
    }

    [TestMethod]
    public async Task TamperedVersionSevenArchiveWithRealValuedSizeCheckOwedIsRefusedBeforeRetryPass()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        // Rebuild items with BLOB affinity on size_check_owed holding REAL 1.0 (which SQLite `= 1` would match and rewrite to 0).
        var bad = WithStore(await Export(source, Keeper(source, [])), source.Outside("bad-v7-real.zip"), """
            ALTER TABLE items DROP COLUMN size_check_owed;
            ALTER TABLE items ADD COLUMN size_check_owed BLOB NOT NULL DEFAULT 0;
            UPDATE items SET size_check_owed = CAST(1 AS REAL);
            """);

        using var target = new TestStash();
        var store = await target.OpenCleanly();
        var imported = await store.Import(Keeper(target, []), bad);

        Assert.IsFalse(imported.Succeeded);
        Assert.IsTrue(imported.Failure!.Refused, imported.Failure.Sentence);
        Assert.AreEqual(TransferReasons.NotAnExport, imported.Failure.Reason);
    }

    private static void Unturned(TestStash stash, long id) =>
        stash.Sql("UPDATE items SET width = 40, height = 24 WHERE id = $id", ("$id", id));

    private static (int Width, int Height) Size(StashItem item) => (item.Facts.Width, item.Facts.Height);
}
