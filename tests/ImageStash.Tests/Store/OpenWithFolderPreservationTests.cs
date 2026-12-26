using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// Preserving active Open with… session folders when the watched copy is temporarily absent while sibling files exist
/// (G27, G28, R8): startup and repeat BeginOpenWith keep the session and sibling <c>.tmp</c> file intact so the rewrite
/// adopts once renamed into place, while empty or missing session folders still end or replace the session.
/// </summary>
[TestClass]
public sealed class OpenWithFolderPreservationTests
{
    [TestMethod]
    public async Task AtStartMissingCopyWithSiblingTmpFileKeepsSessionAndAdoptsOnceRenamedIntoPlace()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var copy = await OpenedWith.Begin(stash, cat);
        var recorded = OpenedWith.Record(stash, cat.Id);
        var rewrite = MediaFixtures.DistinctPng(7, 11, 9);
        var tmp = copy + ".tmp";
        stash.Close();

        File.Delete(copy);
        File.WriteAllBytes(tmp, rewrite);

        var opening = await stash.Open();

        Assert.IsEmpty(opening.Failures, string.Join("; ", opening.Failures));
        Assert.AreEqual(recorded, OpenedWith.Record(stash, cat.Id), "session stays recorded while sibling .tmp exists");
        Assert.IsTrue(File.Exists(tmp), "sibling .tmp file is never deleted by startup sweep");

        File.Move(tmp, copy);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, cat.Id));
        var adopted = await OpenedWith.Adopt(stash, cat.Id);
        CollectionAssert.AreEqual(rewrite, File.ReadAllBytes(adopted.FilePath));
    }

    [TestMethod]
    public async Task RepeatBeginOpenWithMissingCopyWithSiblingTmpFileKeepsSessionAndTmpFile()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var copy = await OpenedWith.Begin(stash, cat);
        var recorded = OpenedWith.Record(stash, cat.Id);
        var rewrite = MediaFixtures.DistinctPng(8, 10, 10);
        var tmp = copy + ".tmp";

        File.Delete(copy);
        File.WriteAllBytes(tmp, rewrite);

        var again = await store.BeginOpenWith(cat);

        Assert.IsTrue(again.Succeeded, again.Failure?.ToString());
        Assert.AreEqual(copy, again.Value, "existing session copy path is returned while sibling .tmp exists");
        Assert.AreEqual(recorded, OpenedWith.Record(stash, cat.Id));
        Assert.IsTrue(File.Exists(tmp), "sibling .tmp file is preserved");
        Assert.HasCount(1, OpenedWith.Folders(stash));

        File.Move(tmp, copy);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, cat.Id));
        var adopted = await OpenedWith.Adopt(stash, cat.Id);
        CollectionAssert.AreEqual(rewrite, File.ReadAllBytes(adopted.FilePath));
    }

    [TestMethod]
    public async Task RepeatOpenWithOnUnchangedCopyDeletesOnlyKnownCopyAndPreservesSiblingFileByteForByte()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var copy = await OpenedWith.Begin(stash, cat);
        var oldFolder = Path.GetDirectoryName(copy)!;
        var project = Path.Combine(oldFolder, "cat.psd");
        var projectBytes = new byte[] { 0x38, 0x42, 0x50, 0x53, 0, 1, 2, 3, 4, 5 };
        File.WriteAllBytes(project, projectBytes);

        var refreshed = await OpenedWith.Begin(stash, cat);

        Assert.AreNotEqual(OpenedWith.FolderOf(copy), OpenedWith.FolderOf(refreshed));
        Assert.IsFalse(File.Exists(copy), "old known copy is removed on replacement (G27)");
        Assert.IsTrue(File.Exists(project), "sibling project file survives repeat Open with… (G27, G29)");
        CollectionAssert.AreEqual(projectBytes, File.ReadAllBytes(project));

        // Restart sweep must also preserve the non-empty unrecorded folder while removing any empty unrecorded folder.
        var emptyOrphan = Path.Combine(stash.OpenWithRoot!, "empty-orphan");
        Directory.CreateDirectory(emptyOrphan);
        stash.Close();
        await stash.OpenCleanly();

        Assert.IsFalse(Directory.Exists(emptyOrphan), "empty unrecorded folder is removed at start");
        Assert.IsTrue(File.Exists(project), "sibling project file survives startup sweep");
        CollectionAssert.AreEqual(projectBytes, File.ReadAllBytes(project));
    }

    [TestMethod]
    public async Task DeleteExpiryAndRestartPreserveSiblingFileBesideEndedOpenWithCopy()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var copy = await OpenedWith.Begin(stash, cat);
        var sessionFolder = Path.GetDirectoryName(copy)!;
        var sibling = Path.Combine(sessionFolder, "layered.xcf");
        var siblingBytes = new byte[] { 10, 20, 30, 40, 50 };
        File.WriteAllBytes(sibling, siblingBytes);

        Assert.IsTrue((await store.Delete([cat.Id])).Single().Succeeded);
        Assert.IsTrue((await store.FinishDelete([cat.Id])).Single().Succeeded);

        Assert.IsFalse(File.Exists(copy), "known copy removed when session ends");
        Assert.IsTrue(File.Exists(sibling), "sibling survives session end");
        CollectionAssert.AreEqual(siblingBytes, File.ReadAllBytes(sibling));

        stash.Close();
        await stash.OpenCleanly();

        Assert.IsTrue(File.Exists(sibling), "sibling survives restart sweep after item deletion (G29)");
        CollectionAssert.AreEqual(siblingBytes, File.ReadAllBytes(sibling));
    }

    [TestMethod]
    public async Task BackupZipSavedBesideOpenWithCopySurvivesImportStashReplacementByteForByte()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.Refresh();
        var copy = await OpenedWith.Begin(listed.Stash, cat);
        var sessionFolder = Path.GetDirectoryName(copy)!;

        // Export current stash into a backup ZIP saved beside the open-with copy, and create another export to import.
        var backupZip = Path.Combine(sessionFolder, "backup.zip");
        var exported = await listed.Stash.Store!.Export(listed.Settings, backupZip);
        Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);
        var backupBytes = File.ReadAllBytes(backupZip);
        var inspected = StashImport.Inspect(backupZip, TestStash.ShortRetry);
        Assert.IsTrue(inspected.Succeeded, inspected.Failure?.Sentence);

        var replacementZip = await ExportedStash.Of(listed.Stash.Outside("replacement.zip"), null, "other");
        var replaced = await listed.ImportStash(replacementZip);
        Assert.IsTrue(replaced.Succeeded, replaced.Failure?.Sentence);

        Assert.IsFalse(File.Exists(copy), "replaced stash's known copy is removed");
        Assert.IsTrue(File.Exists(backupZip), "backup ZIP saved beside open-with copy survives Import stash… replacement (G29, G36)");
        CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(backupZip));
        Assert.IsTrue(StashImport.Inspect(backupZip, TestStash.ShortRetry).Succeeded, "backup ZIP remains valid after replacement");
    }

    [TestMethod]
    public async Task ChainedRefreshAfterHeldCleanupAndInterruptedImportCleanAllKnownCopiesWhilePreservingSiblings()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "still.png");
        var copy1 = await OpenedWith.Begin(stash, cat);
        var sibling1 = Path.Combine(Path.GetDirectoryName(copy1)!, "draft1.psd");
        var bytes1 = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(sibling1, bytes1);

        // Refresh 1 normally replaces copy1 with copy2; simulate a scanner holding copy1 right after the DB commit so
        // copy1 remains on disk and recorded in PendingDeletes when Refresh 2 runs.
        var copy1Bytes = File.ReadAllBytes(copy1);
        var copy1Folder = OpenedWith.FolderOf(copy1);
        var copy2 = await OpenedWith.Begin(stash, cat);
        Assert.AreNotEqual(copy1Folder, OpenedWith.FolderOf(copy2));
        File.WriteAllBytes(copy1, copy1Bytes);
        var pending1 = new OpenWithCleanup(copy1Folder, Path.GetFileName(copy1));
        var withPending1 = OpenedWith.Record(stash, cat.Id)!.WithPendingDelete(pending1);
        stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", withPending1.Encode()), ("$id", cat.Id));

        var sibling2 = Path.Combine(Path.GetDirectoryName(copy2)!, "draft2.psd");
        var bytes2 = new byte[] { 5, 6, 7, 8 };
        File.WriteAllBytes(sibling2, bytes2);

        // Refresh 2 while copy1 is held: copy2 is replaced and deleted immediately, while copy1 stays chained in PendingDeletes!
        string copy3;
        using (new FileStream(copy1, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            copy3 = await OpenedWith.Begin(stash, cat);
        }

        Assert.AreNotEqual(OpenedWith.FolderOf(copy2), OpenedWith.FolderOf(copy3));
        Assert.IsFalse(File.Exists(copy2), "second replaced copy deleted immediately on Refresh 2");
        Assert.IsTrue(File.Exists(copy1), "held first replaced copy stays on disk and chained in PendingDeletes");
        CollectionAssert.Contains(OpenedWith.Record(stash, cat.Id)!.PendingDeletes!.ToList(), pending1);

        stash.Close();
        await stash.OpenCleanly();

        Assert.IsFalse(File.Exists(copy1), "first replaced copy cleaned at restart even after a second refresh");
        Assert.IsFalse(File.Exists(copy2), "second replaced copy stays gone");
        Assert.IsTrue(File.Exists(copy3), "current session copy stays intact");
        Assert.IsNull(OpenedWith.Record(stash, cat.Id)!.PendingDeletes);
        CollectionAssert.AreEqual(bytes1, File.ReadAllBytes(sibling1), "sibling beside first copy survives");
        CollectionAssert.AreEqual(bytes2, File.ReadAllBytes(sibling2), "sibling beside second copy survives");

        // Now simulate a kill during Import stash… after moving the old stash aside to -replaced and new stash into place.
        var backupBesideCopy3 = Path.Combine(Path.GetDirectoryName(copy3)!, "stash-backup.zip");
        var backupBytes = new byte[] { 0x50, 0x4B, 0x03, 0x04, 9, 8, 7 };
        File.WriteAllBytes(backupBesideCopy3, backupBytes);
        stash.Close();

        var keeper = MovingStash.Keeper(stash, []);
        var pendingImport = StashImportFolders.Record(stash.Folder.Root, TravellingSettings.Of(keeper.Current));
        var newStashTemp = stash.Outside("new-stash-temp");
        Directory.CreateDirectory(newStashTemp);
        File.WriteAllText(Path.Combine(newStashTemp, pendingImport.Marker), string.Empty);
        Directory.Move(stash.Folder.Root, pendingImport.ReplacedFolder);
        Directory.Move(newStashTemp, stash.Folder.Root);

        Assert.IsTrue((await keeper.ChangeNow(s => s with
        {
            StashFolder = stash.Folder.Root,
            ImportPending = pendingImport,
        })).Succeeded);

        var finished = await StashImport.FinishAtStart(keeper, stash.RecycleBin, stash.Folder.Root, TestStash.ShortRetry, stash.OpenWithRoot);
        Assert.IsEmpty(finished, string.Join("; ", finished));
        Assert.IsFalse(File.Exists(copy3), "interrupted Import stash… finish at start deletes replaced stash's known copy");
        Assert.IsTrue(File.Exists(backupBesideCopy3), "backup beside open-with copy survives interrupted Import stash… finish at start");
        CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(backupBesideCopy3));
    }
}
