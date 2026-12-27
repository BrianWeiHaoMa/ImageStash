using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.ExportedStash;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

/// <summary>
/// Ownership verification and unowned-file preservation in Move cleanup (G28, G29, G30, G35, State: Move):
/// pre-existing unowned files in <see cref="Settings.PreviousStashFolderPendingRemoval"/> and
/// <see cref="Settings.MoveCopyInProgress"/> survive startup <see cref="StashMove.FinishAtStart"/>, next
/// <see cref="StashStore.Move"/>, and <see cref="StashStore.Import"/> (<c>CleanLeftOver</c>) with a named failure;
/// unreadable store files beside other files and held owned files keep <c>stash.db</c> and retryable state intact;
/// partial copies without <c>stash.db</c> refuse to delete non-marker files; and directory reparse points outside the
/// pending folder are never traversed.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class MoveCleanupOwnershipTests
{
    private readonly List<Failure> failures = [];

    private SettingsKeeper Keeper(TestStash stash) => MovingStash.Keeper(stash, failures);

    [TestMethod]
    public async Task UnownedFilesInPreviousStashFolderPendingRemovalSurviveStartupCleanupWithNamedFailure()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var edited = await stash.ImportFixture("edited", "still.png");
        Assert.IsTrue((await stash.SaveEdit(edited, EditedItems.BlackBoxAndBox)).Succeeded);
        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");

        // Leave stash.Folder.Root pending removal by holding cat.jpg during Move.
        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value);
            Assert.IsFalse(moved.Succeeded);
        }

        store.Dispose();
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval);

        // Place unowned files in root, originals\, and an unexpected subdirectory inside the pending-removal folder.
        var unownedRoot = Path.Combine(stash.Folder.Root, "keep-root.png");
        var unownedOrig = Path.Combine(stash.Folder.Root, "originals", "keep-orig.png");
        var unownedSubDir = Directory.CreateDirectory(Path.Combine(stash.Folder.Root, "projects")).FullName;
        var unownedSub = Path.Combine(unownedSubDir, "keep-sub.txt");
        var rootBytes = new byte[] { 10, 20, 30, 40 };
        var origBytes = new byte[] { 50, 60, 70, 80 };
        var subBytes = System.Text.Encoding.UTF8.GetBytes("my project notes");
        File.WriteAllBytes(unownedRoot, rootBytes);
        File.WriteAllBytes(unownedOrig, origBytes);
        File.WriteAllBytes(unownedSub, subBytes);

        var named = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);

        Assert.IsNotEmpty(named, "unowned files left behind must be reported as a named failure (G35)");
        CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(unownedRoot), "unowned root file must survive byte-for-byte (G29)");
        CollectionAssert.AreEqual(origBytes, File.ReadAllBytes(unownedOrig), "unowned originals file must survive byte-for-byte (G29)");
        CollectionAssert.AreEqual(subBytes, File.ReadAllBytes(unownedSub), "unowned nested file must survive byte-for-byte (G29)");
        Assert.IsTrue(Directory.Exists(stash.Folder.Root), "containing pending folder stays untouched");
        Assert.IsTrue(Directory.Exists(unownedSubDir), "containing subdirectory stays untouched");
        Assert.IsTrue(File.Exists(stash.Folder.StoreFile), "stash.db stays intact so retryable state is never cleared as NotAStash");
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval, "pending field stays set until unowned files are resolved");

        // Next Move and StashImport both preserve the unowned files, keep stash.db and PreviousStashFolderPendingRemoval intact, and stop cleanly.
        var movedStore = (await stash.OpenAt(movedTo)).Store!;
        var third = Chosen(stash, "third");
        var nextMove = await movedStore.Move(keeper, third);
        Assert.IsFalse(nextMove.Succeeded);
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval);
        Assert.IsEmpty(Directory.GetFileSystemEntries(third));
        CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(unownedRoot));

        var validArchive = await Export(stash, keeper);
        var imported = await movedStore.Import(keeper, validArchive);
        Assert.IsFalse(imported.Succeeded);
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval, "failed Import leaves settings unchanged (G36)");
        Assert.IsNull(Saved(stash).ImportPending);
        CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(unownedRoot));

        // Once the unowned files are removed by the user, cleanup finishes removing stash.db and the old folder and clears the field.
        File.Delete(unownedRoot);
        File.Delete(unownedOrig);
        Directory.Delete(unownedSubDir, recursive: true);
        var resolved = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);
        Assert.IsEmpty(resolved, string.Join("; ", resolved.Select(f => f.Sentence)));
        Assert.IsFalse(Directory.Exists(stash.Folder.Root));
        Assert.IsNull(Saved(stash).PreviousStashFolderPendingRemoval);
    }

    [TestMethod]
    public async Task UnownedFileInMoveCopyInProgressSurvivesStartupNextMoveAndImportWithNamedFailure()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);
        var validArchive = await Export(stash, keeper);

        // Build a partial MoveCopyInProgress containing a copied stash.db, cat.jpg, AND an unowned file.
        var partial = Chosen(stash, "partial");
        File.Copy(stash.Folder.StoreFile, Path.Combine(partial, StashFolder.StoreFileName));
        File.Copy(cat.FilePath, Path.Combine(partial, Path.GetFileName(cat.FilePath)));
        var keep = Path.Combine(partial, "keep-me.png");
        var keepBytes = new byte[] { 9, 8, 7, 6, 5 };
        File.WriteAllBytes(keep, keepBytes);

        // 1. Startup FinishAtStart preserves keep-me.png, stash.db, and MoveCopyInProgress, reporting a named failure.
        var partialDb = Path.Combine(partial, StashFolder.StoreFileName);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = partial })).Succeeded);
        var atStart = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        Assert.IsNotEmpty(atStart, "startup cleanup must report unowned file");
        CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(keep));
        Assert.IsTrue(File.Exists(partialDb), "stash.db stays intact after startup cleanup");
        Assert.AreEqual(partial, Saved(stash).MoveCopyInProgress, "MoveCopyInProgress stays set after startup cleanup");

        // 2. Next Move (FinishLeftOver) preserves keep-me.png, stash.db, and MoveCopyInProgress without copying into third.
        var third = Chosen(stash, "third");
        var moved = await store.Move(keeper, third);
        Assert.IsFalse(moved.Succeeded, "next Move must stop when leftover cleanup hits an unowned file");
        CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(keep));
        Assert.IsTrue(File.Exists(partialDb), "stash.db stays intact after Move leftover cleanup");
        Assert.AreEqual(partial, Saved(stash).MoveCopyInProgress, "MoveCopyInProgress stays set after Move leftover cleanup");
        Assert.IsEmpty(Directory.GetFileSystemEntries(third), "nothing copied to third");

        // 3. StashImport (CleanLeftOver) preserves keep-me.png, stash.db, and MoveCopyInProgress without replacing the stash.
        var imported = await store.Import(keeper, validArchive);
        Assert.IsFalse(imported.Succeeded, "Import must stop when leftover cleanup hits an unowned file");
        CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(keep));
        Assert.IsTrue(File.Exists(partialDb), "stash.db stays intact after Import leftover cleanup");
        Assert.AreEqual(partial, Saved(stash).MoveCopyInProgress, "MoveCopyInProgress stays set after Import leftover cleanup");
        Assert.IsNull(Saved(stash).ImportPending);
    }

    [TestMethod]
    public async Task HeldOwnedFileBesideUnownedFileKeepsStoreFileAndPendingFieldIntactSoCleanupIsNotStrandedAsNotAStash()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");

        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value);
        }

        store.Dispose();
        var unowned = Path.Combine(stash.Folder.Root, "keep.png");
        var keepBytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(unowned, keepBytes);

        // Hold owned cat.jpg while keep.png is also present: stash.db MUST stay intact and field MUST stay set!
        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var duringHold = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);
            Assert.IsNotEmpty(duringHold);
            Assert.IsTrue(File.Exists(stash.Folder.StoreFile), "stash.db must stay intact while owned files remain");
            Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval, "pending field stays set for retry");
            CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(unowned));
        }

        // Once hold releases, next cleanup finishes removing cat.jpg while still preserving keep.png!
        var afterRelease = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);
        Assert.IsNotEmpty(afterRelease);
        Assert.IsFalse(File.Exists(cat.FilePath), "owned cat.jpg was finally removed after hold released");
        CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(unowned), "unowned file still preserved");
    }

    [TestMethod]
    public async Task UnreadableStoreFileBesideOtherFilesDeletesNothingAndKeepsPendingFieldSet()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var keeper = Keeper(stash);
        var partial = Chosen(stash, "corrupt-partial");
        var corruptDb = Path.Combine(partial, StashFolder.StoreFileName);
        var otherFile = Path.Combine(partial, "unknown.png");
        File.WriteAllBytes(corruptDb, System.Text.Encoding.ASCII.GetBytes("not a sqlite database"));
        File.WriteAllBytes(otherFile, [42, 43, 44]);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = partial })).Succeeded);

        var named = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);

        Assert.IsNotEmpty(named, "unreadable store beside other files must report a named failure");
        Assert.AreNotEqual(MoveReasons.NotAStash, named.Single().Reason, "must not be cleared as NotAStash");
        Assert.IsTrue(File.Exists(corruptDb), "unreadable stash.db stays intact");
        CollectionAssert.AreEqual(new byte[] { 42, 43, 44 }, File.ReadAllBytes(otherFile), "other file stays intact");
        Assert.AreEqual(partial, Saved(stash).MoveCopyInProgress, "pending field stays set while unreadable store remains beside other files");
    }

    [TestMethod]
    public async Task CleanupNeverTraversesOrDeletesThroughDirectoryJunctionInsidePendingMoveFolder()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");

        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value);
        }

        store.Dispose();

        // Create an outside directory with a precious file, and put a junction to it inside the pending-removal folder.
        var externalDir = Directory.CreateDirectory(stash.Outside("external-precious")).FullName;
        var precious = Path.Combine(externalDir, "precious.txt");
        File.WriteAllText(precious, "do not delete");
        var linkInsideOld = Path.Combine(stash.Folder.Root, "ext-link");
        using var link = await Junction(linkInsideOld, externalDir);

        var named = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);

        Assert.IsNotEmpty(named, "unexpected directory junction must be reported as a failure");
        Assert.IsTrue(File.Exists(precious), "files beyond a directory junction must never be touched (G29)");
        Assert.AreEqual("do not delete", File.ReadAllText(precious));
        Assert.IsTrue(Directory.Exists(linkInsideOld), "unexpected junction entry stays untouched");
        Assert.IsTrue(File.Exists(stash.Folder.StoreFile), "stash.db stays intact while unexpected junction remains");
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval);
    }

    [TestMethod]
    public async Task OriginalsReplacedWithJunctionKeepsStoreFileAndPendingFieldIntactWithoutDeletingTarget()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var edited = await stash.ImportFixture("edited", "still.png");
        Assert.IsTrue((await stash.SaveEdit(edited, EditedItems.BlackBoxAndBox)).Succeeded);
        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");

        using (new FileStream(stash.Folder.InRoot("edited.png"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value);
        }

        store.Dispose();
        var relocated = Path.Combine(stash.Folder.Root, "kept-originals");
        Directory.Move(stash.Folder.Originals, relocated);
        using var link = await Junction(stash.Folder.Originals, relocated);

        var named = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);

        Assert.IsNotEmpty(named);
        Assert.IsTrue(File.Exists(Path.Combine(relocated, "edited.png")), "files behind originals junction stay intact");
        Assert.IsTrue(File.Exists(stash.Folder.StoreFile), "stash.db stays intact");
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval, "pending field stays set");
    }

    [TestMethod]
    public async Task LoneTruncatedStoreFileInPartialCopyIsCleanedWhileImportMarkerBesideReadableStoreIsPreserved()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var keeper = Keeper(stash);

        // 1. A kill mid-copy of stash.db leaves a lone truncated stash.db with no other files -> cleaned cleanly.
        var truncatedPartial = Chosen(stash, "truncated-only");
        File.WriteAllBytes(Path.Combine(truncatedPartial, StashFolder.StoreFileName), [1, 2, 3, 4]);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = truncatedPartial })).Succeeded);
        var cleanedTruncated = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        Assert.IsEmpty(cleanedTruncated, string.Join("; ", cleanedTruncated.Select(f => f.Sentence)));
        Assert.IsEmpty(Directory.GetFileSystemEntries(truncatedPartial));
        Assert.IsNull(Saved(stash).MoveCopyInProgress);

        // 2. An import marker outside .work\ is not Move's own marker -> left untouched and named (State: Move).
        var withImportMarker = Chosen(stash, "with-import-marker");
        File.Copy(stash.Folder.StoreFile, Path.Combine(withImportMarker, StashFolder.StoreFileName));
        var importMarker = Path.Combine(withImportMarker, ".imagestash-import-0123456789ab");
        File.WriteAllBytes(importMarker, []);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = withImportMarker })).Succeeded);
        var markerResult = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        Assert.IsNotEmpty(markerResult);
        Assert.IsTrue(File.Exists(importMarker), "non-Move marker outside .work\\ must stay untouched");
        Assert.IsTrue(File.Exists(Path.Combine(withImportMarker, StashFolder.StoreFileName)));
        Assert.AreEqual(withImportMarker, Saved(stash).MoveCopyInProgress);
    }

    [TestMethod]
    public async Task BrieflyHeldStoreFileInPendingFolderRetriesAndCleansOnceReleased()
    {
        using var stash = new TestStash { Retry = TimeSpan.FromSeconds(5) };
        await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);
        var partial = Chosen(stash, "held-db-partial");
        var partialDb = Path.Combine(partial, StashFolder.StoreFileName);
        File.Copy(stash.Folder.StoreFile, partialDb);
        File.Copy(cat.FilePath, Path.Combine(partial, Path.GetFileName(cat.FilePath)));
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = partial })).Succeeded);

        // Hold longer than SQLite's 1 s DefaultTimeout so HeldFileRetry.OpenStore must retry.
        var release = HeldFiles.HeldFor(partialDb, TimeSpan.FromMilliseconds(1300));
        var finished = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        await release;

        Assert.IsEmpty(finished, string.Join("; ", finished.Select(f => f.Sentence)));
        Assert.IsEmpty(Directory.GetFileSystemEntries(partial));
        Assert.IsNull(Saved(stash).MoveCopyInProgress);
    }

    [TestMethod]
    public async Task NestedMoveFollowedBySecondMoveCleansWithoutStrandingEmptyAncestorDirectory()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);

        var nested = Directory.CreateDirectory(Path.Combine(stash.Folder.Root, "holding", "inside")).FullName;
        var first = await store.Move(keeper, nested);
        Assert.IsTrue(first.Succeeded, first.Failure?.Sentence);
        Assert.IsFalse(Directory.Exists(Path.Combine(nested, "holding")), "ancestor directory of nested destination must not be copied into the new stash");

        var third = Chosen(stash, "third");
        var movedStore = (await stash.OpenAt(nested)).Store!;
        var second = await movedStore.Move(keeper, third);
        Assert.IsTrue(second.Succeeded, second.Failure?.Sentence);
        Assert.IsFalse(Directory.Exists(nested));
        Assert.IsNull(Saved(stash).PreviousStashFolderPendingRemoval);
    }

    [TestMethod]
    public async Task NewerVersionOrHotJournalStoreWithoutPicturesIsPreservedWithPendingFieldSet()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var keeper = Keeper(stash);

        // 1. A newer-version stash.db with zero pictures must never be deleted as a truncated partial copy.
        var newerFolder = Chosen(stash, "newer-db");
        var newerDb = Path.Combine(newerFolder, StashFolder.StoreFileName);
        File.Copy(stash.Folder.StoreFile, newerDb);
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={newerDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {StoreSchema.CurrentVersion + 1}";
            cmd.ExecuteNonQuery();
        }

        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = newerFolder })).Succeeded);
        var newerResult = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        Assert.IsNotEmpty(newerResult);
        Assert.IsTrue(File.Exists(newerDb), "newer-version store must survive cleanup");
        Assert.AreEqual(newerFolder, Saved(stash).MoveCopyInProgress);

        // 2. A stash.db beside a hot journal or SQLite sidecar must never be deleted as a lone truncated copy.
        var sidecarFolder = Chosen(stash, "with-sidecar");
        var sidecarDb = Path.Combine(sidecarFolder, StashFolder.StoreFileName);
        var journal = Path.Combine(sidecarFolder, StashFolder.StoreFileName + "-journal");
        File.WriteAllBytes(sidecarDb, [1, 2, 3, 4]);
        File.WriteAllBytes(journal, [5, 6, 7, 8]);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = sidecarFolder })).Succeeded);
        var sidecarResult = await StashMove.FinishAtStart(keeper, stash.Folder.Root, stash.Retry);
        Assert.IsNotEmpty(sidecarResult);
        Assert.IsTrue(File.Exists(sidecarDb), "store beside SQLite sidecar must survive");
        Assert.IsTrue(File.Exists(journal), "SQLite sidecar must survive");
        Assert.AreEqual(sidecarFolder, Saved(stash).MoveCopyInProgress);
    }

    [TestMethod]
    public async Task JunctionToLiveWorkInsidePendingFolderDoesNotClearPendingFieldAsTheStashItself()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.ImportFixture("cat", "photo.jpg");
        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");

        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value);
        }

        store.Dispose();
        var workLink = Path.Combine(stash.Folder.Root, "work-link");
        using var link = await Junction(workLink, new StashFolder(movedTo).Work);

        var named = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);

        Assert.IsNotEmpty(named);
        Assert.AreNotEqual(MoveReasons.TheStashItself, named.Single().Reason, "junction to live .work must not classify old folder as live stash");
        Assert.IsTrue(File.Exists(stash.Folder.StoreFile), "stash.db stays intact");
        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval, "pending field stays set");
    }

    [TestMethod]
    public async Task PendingSupersededOriginalInOriginalsIsOwnedDuringMoveCleanupWhileUnownedSiblingSurvives()
    {
        // G29, G30, G35: a superseded previous original recorded in pending_steps under originals\ is owned by the
        // stash copy so Move cleanup removes it cleanly while still preserving any unowned sibling file beside it.
        using var stash = new TestStash();
        var rewriteB = MediaFixtures.DistinctPng(5, 12, 10);
        var rewriteC = MediaFixtures.DistinctPng(6, 9, 7);
        var (_, adoptedB, copy) = await OpenedWith.AdoptedCat(stash, rewriteB, edited: true);
        var supersededA = stash.Folder.InOriginals("cat.png");
        OpenedWith.Rewrite(copy, rewriteC);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, await OpenedWith.Classify(stash, adoptedB.Id));

        var keeper = Keeper(stash);
        var movedTo = Chosen(stash, "moved");
        using (new FileStream(supersededA, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var adoptingC = await stash.Store!.AdoptRewrite(adoptedB.Id);
            Assert.IsFalse(adoptingC.Succeeded, "superseded A held blocks recycle");
            Assert.IsNotNull(adoptingC.Value, "C committed before A's recycle failed");
            var moved = await stash.Store.Move(keeper, movedTo);
            Assert.AreEqual(movedTo, moved.Value, "Move copies readable held file and switches settings");
            Assert.IsFalse(moved.Succeeded, "old folder stays pending removal while superseded A is held");
        }

        stash.Close();
        var unowned = Path.Combine(stash.Folder.Originals, "keep-me.png");
        var unownedBytes = new byte[] { 11, 22, 33, 44 };
        File.WriteAllBytes(unowned, unownedBytes);

        var withUnowned = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);
        Assert.IsNotEmpty(withUnowned, "unowned sibling still blocks clearing");
        Assert.IsFalse(File.Exists(supersededA), "owned superseded original in originals\\ is removed");
        CollectionAssert.AreEqual(unownedBytes, File.ReadAllBytes(unowned), "unowned sibling survives untouched");

        File.Delete(unowned);
        var clean = await StashMove.FinishAtStart(keeper, movedTo, stash.Retry);
        Assert.IsEmpty(clean, string.Join("; ", clean.Select(f => f.Sentence)));
        Assert.IsFalse(Directory.Exists(stash.Folder.Root));
        Assert.IsNull(Saved(stash).PreviousStashFolderPendingRemoval);
    }
}
