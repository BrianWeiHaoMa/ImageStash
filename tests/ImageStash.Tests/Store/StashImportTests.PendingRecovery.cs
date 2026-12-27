using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditedItems;
using static ImageStash.Tests.Support.ExportedStash;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

public sealed partial class StashImportTests
{
    [TestMethod]
    public async Task ACraftedArchiveWithPendingSupersededOriginalInOriginalsImportsAndSettlesWithoutLosingAdoption()
    {
        // G27, G28, G29, G31, G36: a portable archive carrying a landed superseding adoption C, C's AdoptionUndo for
        // edited B in originals\, and RecycleSupersededInOriginals for A validates cleanly; on open, Resolve recycles A
        // without erasing C's Undo so ExpireAtStart then recycles B cleanly and leaves C intact.
        using var source = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(source, rewriteB, edited: true);
        // Edit B so B's original is in originals\ (cat 2.png) while A remains in originals\ (cat.png) via Undo_B.
        var editedB = (await source.SaveEdit(adoptedB, Arrow)).Value!;
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(source, adoptedB.Id));

        var supersededA = source.Folder.InOriginals("cat.png");
        using (TestStash.Hold(supersededA))
        {
            var adoptingC = await source.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded);
            Assert.IsNotNull(adoptingC.Value);
        }

        source.Close();
        // Package root + originals + stash.db with NO .work\.
        var entries = new List<(string Name, byte[] Bytes)>
        {
            ("manifest.json", Manifest(items: 2)),
            ("settings.json", Json(TravellingSettings.Of(new Settings()))),
            ("stash.db", File.ReadAllBytes(source.Folder.StoreFile)),
        };
        foreach (var file in Directory.EnumerateFiles(source.Folder.Root).Where(f => !StashArchive.IsStoreFileName(Path.GetFileName(f))))
        {
            entries.Add((Path.GetFileName(file), File.ReadAllBytes(file)));
        }

        foreach (var file in Directory.EnumerateFiles(source.Folder.Originals))
        {
            entries.Add(("originals/" + Path.GetFileName(file), File.ReadAllBytes(file)));
        }

        var crafted = Zip(source.Outside("superseded-in-originals.zip"), [.. entries]);

        using var target = new TestStash();
        var targetStore = await Target(target);
        var imported = await targetStore.Import(Keeper(target), crafted);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        var reopened = await target.Open();
        Assert.IsEmpty(reopened.Failures, string.Join("; ", reopened.Failures));
        var listedCat = await Listed(reopened.Store!, adoptedB.Id);
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listedCat.FilePath), "C survives import and recovery intact");
        Assert.IsEmpty(OriginalFiles(target), "both superseded A and B's undo original were recycled from originals\\");
        CollectionAssert.Contains(OpenedWith.Recycled(target), Hash(MediaFixtures.Bytes("still.png")), "superseded A recycled");
        CollectionAssert.Contains(OpenedWith.Recycled(target), Hash(rewriteB), "C's Undo original B recycled at open (not erased/orphaned)");
    }

    [TestMethod]
    public async Task ACraftedArchiveWithSameNameLandedUneditedAdoptionWithoutWorkFolderKeepsAdoptedPictureIntact()
    {
        // G28, G36: when PlaceAdopted already landed under the same root name as HoldInWork and no .work\ exists,
        // startup recovery must recognize HoldInWork as done and keep C in root rather than moving C into .work\.
        using var source = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(source, rewriteB, edited: false);
        var supersededA = source.Folder.InWork(OpenedWith.Undo(source, adoptedB.Id)!.HeldCopy!);
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(source, adoptedB.Id));

        using (TestStash.Hold(supersededA))
        {
            var adoptingC = await source.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded);
        }

        source.Close();
        var entries = new List<(string Name, byte[] Bytes)>
        {
            ("manifest.json", Manifest(items: 2)),
            ("settings.json", Json(TravellingSettings.Of(new Settings()))),
            ("stash.db", File.ReadAllBytes(source.Folder.StoreFile)),
        };
        foreach (var file in Directory.EnumerateFiles(source.Folder.Root).Where(f => !StashArchive.IsStoreFileName(Path.GetFileName(f))))
        {
            entries.Add((Path.GetFileName(file), File.ReadAllBytes(file)));
        }

        var crafted = Zip(source.Outside("same-name-landed-no-work.zip"), [.. entries]);

        using var target = new TestStash();
        var targetStore = await Target(target);
        var imported = await targetStore.Import(Keeper(target), crafted);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        var reopened = await target.Open();
        Assert.IsEmpty(reopened.Failures, string.Join("; ", reopened.Failures));
        var listedCat = await Listed(reopened.Store!, adoptedB.Id);
        Assert.IsTrue(File.Exists(listedCat.FilePath), "C stayed in root");
        CollectionAssert.AreEqual(rewriteC, File.ReadAllBytes(listedCat.FilePath));
        Assert.IsEmpty(target.WorkFiles());
    }

    [TestMethod]
    public async Task ACraftedArchiveWithPendingBatchUndoRowImportsAndFinishesForwardOnReopen()
    {
        using var source = new TestStash();
        var store = await source.OpenCleanly();
        var kept = await source.ImportFixture("kept", "still.png");
        var batch = await source.ImportFixture("batch", "photo.jpg");
        using (TestStash.Hold(batch.FilePath))
        {
            var undone = await store.UndoImport([batch.Id], []);
            Assert.IsFalse(undone.Single().Succeeded);
        }

        source.Close();
        var crafted = Zip(
            source.Outside("pending-batch-undo.zip"),
            ("manifest.json", Manifest(items: 1)),
            ("settings.json", Json(TravellingSettings.Of(new Settings()))),
            ("stash.db", File.ReadAllBytes(source.Folder.StoreFile)),
            (kept.FileName, File.ReadAllBytes(kept.FilePath)),
            (batch.FileName, File.ReadAllBytes(batch.FilePath)));

        using var target = new TestStash();
        var targetStore = await Target(target);
        var imported = await targetStore.Import(Keeper(target), crafted);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();

        // Hold batch.jpg during first open of the imported stash: it stays hidden (never resurrected).
        StoreOpening heldOpen;
        using (TestStash.Hold(target.Folder.InRoot(batch.FileName)))
        {
            heldOpen = await target.Open();
            Assert.IsNotNull(heldOpen.Store);
            Assert.AreEqual("batch.jpg", heldOpen.Failures.Single().Subject);
            Assert.AreEqual(kept.Id, (await target.All()).Single().Id);
        }

        var cleanOpen = await target.Reopen();
        Assert.IsEmpty(cleanOpen.Failures, string.Join("; ", cleanOpen.Failures));
        Assert.AreEqual(kept.Id, (await target.All()).Single().Id);
        Assert.IsFalse(File.Exists(target.Folder.InRoot(batch.FileName)));
    }

    [TestMethod]
    public async Task ACraftedArchiveWhoseSupersededRecycleTargetsAnotherLiveItemsOriginalIsRefused()
    {
        // G29, G36: staging must reject a crafted archive whose RecycleSupersededInOriginals targets another live row's original.
        using var source = new TestStash();
        await source.OpenCleanly();
        var liveEdited = (await source.SaveEdit(await source.ImportFixture("live", "still.png"), Arrow)).Value!;
        var victim = await source.ImportFixture("other", "photo.jpg");
        var archive = await Export(source, Keeper(source));
        var sha = EditedItems.Hash(MediaFixtures.Bytes("photo.jpg"));
        var bad = WithStore(archive, source.Outside("cross-row-recycle.zip"),
            $$"""
            UPDATE items SET pending_steps = '[{"step":"hold in work","from":"other.jpg","to":"h.jpg"},{"step":"place adopted","from":"a.jpg","to":"other.jpg","facts":{"format":"Jpeg","width":40,"height":24,"animated":false,"frameCount":1,"durationMs":0},"sha256":"{{sha}}"},{"step":"recycle superseded in originals","from":"{{liveEdited.FileName}}","to":"{{liveEdited.FileName}}"}]'
            WHERE id = {{victim.Id}}
            """);

        using var target = new TestStash();
        var targetStore = await Target(target);
        var before = Tree(target.Folder.Root);

        var imported = await targetStore.Import(Keeper(target), bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "cross-row-recycle.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    public async Task ACraftedArchiveWithPreLandingOldPictureBytesUnderSameNameIsRefusedAsNotAnExport()
    {
        // G36: an archive captured before PlaceAdopted landed holds the old picture's bytes at cat.png while naming the
        // newer adoption's SHA-256; without .work\, staging must refuse it rather than admitting old bytes under the new hash.
        using var source = new TestStash();
        await source.OpenCleanly();
        var cat = await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var newerSha = EditedItems.Hash(MediaFixtures.DistinctPng(14, 8, 6));
        var bad = WithStore(archive, source.Outside("pre-landing-old-bytes.zip"),
            $$"""
            UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"staged.png","to":"cat.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"{{newerSha}}"}]'
            WHERE id = {{cat.Id}}
            """);

        using var target = new TestStash();
        var targetStore = await Target(target);
        var before = Tree(target.Folder.Root);

        var imported = await targetStore.Import(Keeper(target), bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "pre-landing-old-bytes.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    public async Task ACraftedArchiveWithDeletedBatchRowWhoseAdoptionUndoNamesAnotherLiveOriginalIsRefused()
    {
        // G29, G36: EndMarkedRows expires adoption_undo on a deleted batch member, so staging must refuse an archive
        // where a deleted batch row's adoption_undo targets another live item's file in originals\.
        using var source = new TestStash();
        await source.OpenCleanly();
        var liveEdited = (await source.SaveEdit(await source.ImportFixture("live", "still.png"), Arrow)).Value!;
        var batch = await source.ImportFixture("batch", "photo.jpg");
        var archive = await Export(source, Keeper(source));
        var liveOriginalName = EditedItems.Row(source, liveEdited.Id).OriginalFile;
        var collidingUndo = new AdoptionUndo(
            1, "[]", liveOriginalName, true, null, liveEdited.Facts, EditedItems.Hash(MediaFixtures.Bytes("still.png")), batch.FileName).Encode();
        var bad = WithStore(archive, source.Outside("deleted-batch-undo-collision.zip"),
            $$"""
            UPDATE items SET deleted = 1,
                pending_steps = '[{"step":"batch undo removal","from":"{{batch.FileName}}","to":"{{batch.FileName}}"}]',
                adoption_undo = '{{collidingUndo.Replace("'", "''")}}'
            WHERE id = {{batch.Id}}
            """);
        bad = Rewritten(bad, source.Outside("deleted-batch-undo-collision-manifest.zip"), ("manifest.json", Manifest(items: 1)));

        using var target = new TestStash();
        var targetStore = await Target(target);
        var before = Tree(target.Folder.Root);

        var imported = await targetStore.Import(Keeper(target), bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "deleted-batch-undo-collision-manifest.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow("batch undo on undeleted row", """UPDATE items SET pending_steps = '[{"step":"batch undo removal","from":"cat.png","to":"cat.png"}]'""", 0)]
    [DataRow("batch undo mismatched from/to", """UPDATE items SET deleted = 1, pending_steps = '[{"step":"batch undo removal","from":"cat.png","to":"other.png"}]'""", 0)]
    [DataRow("batch undo wrong file name", """UPDATE items SET deleted = 1, pending_steps = '[{"step":"batch undo removal","from":"other.png","to":"other.png"}]'""", 0)]
    [DataRow("standalone recycle superseded", """UPDATE items SET pending_steps = '[{"step":"recycle superseded in originals","from":"cat.png","to":"cat.png"}]'""", 0)]
    [DataRow("superseded mismatched from/to", """UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"a.png","to":"cat.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},{"step":"recycle superseded in originals","from":"a.png","to":"b.png"}]'""", 1)]
    [DataRow("superseded path traversal", """UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"a.png","to":"cat.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},{"step":"recycle superseded in originals","from":"..\\escape.png","to":"..\\escape.png"}]'""", 1)]
    [DataRow("superseded missing root target", """UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"a.png","to":"missing.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},{"step":"recycle superseded in work","from":"old.png","to":"old.png"}]'""", 1)]
    public async Task MalformedOrIllegalSupersededOrBatchUndoArchiveIsRefusedWithoutTouchingStash(string _, string sql, int manifestItems)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var bad = WithStore(archive, source.Outside("bad-step.zip"), sql);
        bad = Rewritten(bad, source.Outside("bad-step-manifest.zip"), ("manifest.json", Manifest(items: manifestItems)));

        using var target = new TestStash();
        var targetStore = await Target(target);
        var before = Tree(target.Folder.Root);

        var imported = await targetStore.Import(Keeper(target), bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "bad-step-manifest.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }
}
