using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.ExportedStash;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

/// <summary>
/// Transfer guards on <see cref="StashExport"/>, <see cref="StashImport"/>, and <see cref="StashMove"/>
/// (G29, G30, G35, G36): archive containment against pending Move folders (direct and via junction), candidate
/// staging before Move cleanup with atomic Move-field clearing, volume-root cleanup without deleting the root,
/// pre-copy <c>.work</c>-junction refusal cleanup, and single-stream offer fingerprint/count binding.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class TransferGuardsTests
{
    private readonly List<Failure> failures = [];

    private SettingsKeeper Keeper(TestStash stash) => MovingStash.Keeper(stash, failures);

    [TestMethod]
    public async Task ExportAndImportRefuseArchivePathsInsidePreviousStashFolderPendingRemovalDirectlyAndViaJunctionWithoutDeletingThem()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var plain = await stash.ImportFixture("plain", "photo.jpg");
        var keeper = Keeper(stash);
        var destination = Chosen(stash, "moved");

        using (new FileStream(plain.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, destination);
            Assert.AreEqual(destination, moved.Value);
        }

        Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval);
        store.Dispose();
        var movedStore = (await stash.OpenAt(destination)).Store!;

        // Place an archive inside the pending-removal folder and a junction aliasing that folder.
        var validArchive = await Export(stash, keeper);
        var archiveInOld = Path.Combine(stash.Folder.Root, "backup.zip");
        File.Copy(validArchive, archiveInOld, overwrite: true);
        var junction = stash.Outside("old-link");
        CreateJunction(junction, stash.Folder.Root);
        try
        {
            var exportDirect = await movedStore.Export(keeper, Path.Combine(stash.Folder.Root, "out1.zip"));
            var exportViaJunction = await movedStore.Export(keeper, Path.Combine(junction, "out2.zip"));
            var importDirect = await movedStore.Import(keeper, archiveInOld);
            var importViaJunction = await movedStore.Import(keeper, Path.Combine(junction, "backup.zip"));

            Assert.AreEqual(Failure.Refusal(StashExport.Action, "out1.zip", MoveReasons.InsidePendingMove), exportDirect.Failure);
            Assert.AreEqual(Failure.Refusal(StashExport.Action, "out2.zip", MoveReasons.InsidePendingMove), exportViaJunction.Failure);
            Assert.AreEqual(Failure.Refusal(StashImport.Action, "backup.zip", MoveReasons.InsidePendingMove), importDirect.Failure);
            Assert.AreEqual(Failure.Refusal(StashImport.Action, "backup.zip", MoveReasons.InsidePendingMove), importViaJunction.Failure);
            Assert.IsTrue(File.Exists(archiveInOld), "refused import must not run Move cleanup and delete the archive");
            Assert.IsFalse(File.Exists(Path.Combine(stash.Folder.Root, "out1.zip")));
            Assert.IsFalse(File.Exists(Path.Combine(stash.Folder.Root, "out2.zip")));
            Assert.AreEqual(stash.Folder.Root, Saved(stash).PreviousStashFolderPendingRemoval);
        }
        finally
        {
            RemoveJunction(junction);
        }
    }

    [TestMethod]
    public async Task ExportAndImportRefuseArchivePathsInsideMoveCopyInProgressDirectlyAndViaJunction()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        await stash.ImportFixture("plain", "photo.jpg");
        var keeper = Keeper(stash);
        var validArchive = await Export(stash, keeper);

        var partial = Chosen(stash, "partial-copy");
        var archiveInPartial = Path.Combine(partial, "backup.zip");
        File.Copy(validArchive, archiveInPartial, overwrite: true);
        Assert.IsTrue((await keeper.ChangeNow(s => s with { MoveCopyInProgress = partial })).Succeeded);

        var junction = stash.Outside("partial-link");
        CreateJunction(junction, partial);
        try
        {
            var exportDirect = await store.Export(keeper, Path.Combine(partial, "out1.zip"));
            var exportViaJunction = await store.Export(keeper, Path.Combine(junction, "out2.zip"));
            var importDirect = await store.Import(keeper, archiveInPartial);
            var importViaJunction = await store.Import(keeper, Path.Combine(junction, "backup.zip"));

            Assert.AreEqual(Failure.Refusal(StashExport.Action, "out1.zip", MoveReasons.InsidePendingMove), exportDirect.Failure);
            Assert.AreEqual(Failure.Refusal(StashExport.Action, "out2.zip", MoveReasons.InsidePendingMove), exportViaJunction.Failure);
            Assert.AreEqual(Failure.Refusal(StashImport.Action, "backup.zip", MoveReasons.InsidePendingMove), importDirect.Failure);
            Assert.AreEqual(Failure.Refusal(StashImport.Action, "backup.zip", MoveReasons.InsidePendingMove), importViaJunction.Failure);
            Assert.IsTrue(File.Exists(archiveInPartial), "archive inside MoveCopyInProgress must stay untouched");
            Assert.AreEqual(partial, Saved(stash).MoveCopyInProgress);
        }
        finally
        {
            RemoveJunction(junction);
        }
    }

    [TestMethod]
    public async Task DamagedOrInvalidArchiveLeavesPreviousStashFolderPendingRemovalAndItsFilesUntouched()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var realArchive = await Export(source, Keeper(source));

        var damaged = source.Outside("damaged.zip");
        File.Copy(realArchive, damaged, overwrite: true);
        FlipEntryPayloadByte(damaged, "cat.png");

        var invalidRow = source.Outside("bad-row.zip");
        RewriteStoreInArchive(realArchive, invalidRow, conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE items SET adoption_undo = '{not-json'";
            cmd.ExecuteNonQuery();
        });

        using var target = new TestStash();
        var store = await target.OpenCleanly();
        var plain = await target.ImportFixture("old-pic", "photo.jpg");
        var keeper = Keeper(target);
        var inside = Path.Combine(target.Folder.Root, "nested");
        Directory.CreateDirectory(inside);

        // Hold old-pic during Move so PreviousStashFolderPendingRemoval stays set with old files still on disk.
        using (new FileStream(plain.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await store.Move(keeper, inside);
            Assert.AreEqual(inside, moved.Value);
        }

        store.Dispose();
        var movedStore = (await target.OpenAt(inside)).Store!;
        var oldFilesBefore = Directory.GetFiles(target.Folder.Root);
        Assert.IsNotEmpty(oldFilesBefore);
        Assert.AreEqual(target.Folder.Root, Saved(target).PreviousStashFolderPendingRemoval);

        // Now old-pic is unlocked! If Move cleanup ran before candidate staging/validation, it would delete old files and clear the field.
        var damagedResult = await movedStore.Import(keeper, damaged);
        Assert.AreEqual(Failure.Refusal(StashImport.Action, "damaged.zip", TransferReasons.Damaged), damagedResult.Failure);
        Assert.AreEqual(target.Folder.Root, Saved(target).PreviousStashFolderPendingRemoval);
        Assert.IsNull(Saved(target).ImportPending);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEquivalent(oldFilesBefore, Directory.GetFiles(target.Folder.Root));

        var invalidRowResult = await movedStore.Import(keeper, invalidRow);
        Assert.AreEqual(Failure.Refusal(StashImport.Action, "bad-row.zip", TransferReasons.NotAnExport), invalidRowResult.Failure);
        Assert.AreEqual(target.Folder.Root, Saved(target).PreviousStashFolderPendingRemoval);
        Assert.IsNull(Saved(target).ImportPending);
        Assert.IsEmpty(target.RecycleBin.Asked);
        CollectionAssert.AreEquivalent(oldFilesBefore, Directory.GetFiles(target.Folder.Root));

        // Now import the valid archive: candidate sibling is protected during Move cleanup, and Move field clears atomically with ImportPending.
        var validResult = await movedStore.Import(keeper, realArchive);
        Assert.IsTrue(validResult.Succeeded, validResult.Failure?.Sentence);
        Assert.IsNull(Saved(target).PreviousStashFolderPendingRemoval);
        Assert.IsNull(Saved(target).ImportPending);
        CollectionAssert.AreEqual(new[] { inside }, Directory.GetFileSystemEntries(target.Folder.Root));
    }

    [TestMethod]
    public async Task MoveFoldersEmptyOnVolumeRootDeletesContentsWithoutCallingDirectoryDeleteOnRoot()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        await stash.ImportFixture("cat", "still.png");
        store.Dispose();

        Assert.IsTrue(MoveFolders.IsVolumeRoot(@"E:\"));
        Assert.IsTrue(MoveFolders.IsVolumeRoot(Path.GetPathRoot(stash.Folder.Root)!));
        Assert.IsFalse(MoveFolders.IsVolumeRoot(stash.Folder.Root));

        var newStash = Chosen(stash, "moved-to-folder");
        var steppedPaths = new List<string>();
        Outcome Step(string action, string path, Action work)
        {
            steppedPaths.Add(MoveFolders.Full(path));
            work();
            return Outcome.Done;
        }

        var outcome = MoveFolders.Empty(
            StashMove.Action,
            stash.Folder.Root,
            newStash,
            partialCopy: false,
            Step,
            progress: null,
            isVolumeRoot: folder => MoveFolders.Same(folder, stash.Folder.Root));

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.IsTrue(Directory.Exists(stash.Folder.Root), "the volume root itself stays");
        Assert.IsEmpty(Directory.GetFileSystemEntries(stash.Folder.Root), "all stash files and subfolders were deleted");
        Assert.IsFalse(steppedPaths.Any(p => MoveFolders.Same(p, stash.Folder.Root)), "Directory.Delete must not be called on the volume root");
    }

    [TestMethod]
    public async Task MoveRefusedByJudgeSpellingsOnWorkJunctionResetsMoveStageAndClearsMoveCopyInProgress()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        await stash.ImportFixture("cat", "still.png");
        var keeper = Keeper(stash);
        Assert.IsEmpty(Directory.GetFileSystemEntries(stash.Folder.Work));

        var junction = stash.Outside("work-link");
        CreateJunction(junction, stash.Folder.Work);
        try
        {
            var refused = await store.Move(keeper, junction);

            Assert.AreEqual(Failure.Refusal(StashMove.Action, "work-link", MoveReasons.InsideWork), refused.Failure);
            Assert.IsNull(keeper.Current.MoveCopyInProgress, "pre-copy refusal clears MoveCopyInProgress");
            Assert.IsNull(Saved(stash).MoveCopyInProgress);
        }
        finally
        {
            RemoveJunction(junction);
        }

        // Subsequent Move succeeds cleanly, proving MoveStage was reset to None and MoveCopyInProgress is clear.
        var destination = Chosen(stash, "after-refusal");
        var moved = await store.Move(keeper, destination);
        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);
        Assert.AreEqual(destination, moved.Value);
    }

    [TestMethod]
    public async Task ImportConfirmedDetectsArchiveSwapWithIdenticalCountLengthAndTimestampAndCountChangeOnStoreThread()
    {
        using var sourceA = new TestStash();
        await sourceA.OpenCleanly();
        await sourceA.Import("alpha", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
        var archiveA = await Export(sourceA, Keeper(sourceA));

        using var sourceB = new TestStash();
        await sourceB.OpenCleanly();
        await sourceB.Import("alpha", new byte[] { 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1 });
        var archiveB = await Export(sourceB, Keeper(sourceB));

        // Pad whichever archive is shorter so offeredPath and altPath have identical byte length and LastWriteTimeUtc.
        var offeredPath = sourceA.Outside("offered.zip");
        var altPath = sourceA.Outside("alt.zip");
        PadToEqualLength(archiveA, offeredPath, archiveB, altPath);
        var mtime = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(offeredPath, mtime);
        File.SetLastWriteTimeUtc(altPath, mtime);

        var inspectedA = StashImport.Inspect(offeredPath, TestStash.ShortRetry);
        var inspectedB = StashImport.Inspect(altPath, TestStash.ShortRetry);
        Assert.IsTrue(inspectedA.Succeeded);
        Assert.IsTrue(inspectedB.Succeeded);
        Assert.AreEqual(inspectedA.Value!.Summary.Items, inspectedB.Value!.Summary.Items);
        Assert.AreEqual(new FileInfo(offeredPath).Length, new FileInfo(altPath).Length);
        Assert.AreNotEqual(inspectedA.Value.Fingerprint, inspectedB.Value.Fingerprint);

        using var target = new TestStash();
        var store = await target.OpenCleanly();
        await target.ImportFixture("existing", "still.png");
        var keeper = Keeper(target);

        // Swap offeredPath with altPath (same count, length, timestamp, different bytes).
        File.Copy(altPath, offeredPath, overwrite: true);
        File.SetLastWriteTimeUtc(offeredPath, mtime);

        var swapped = await store.ImportConfirmed(keeper, offeredPath, new ImportExpectation(inspectedA.Value.Fingerprint, 1));
        Assert.IsTrue(swapped.Succeeded, swapped.Failure?.Sentence);
        Assert.IsTrue(swapped.Value!.OfferChanged);
        Assert.AreEqual(inspectedB.Value.Fingerprint, swapped.Value.RefreshedOffer!.Fingerprint);
        Assert.AreEqual(1, swapped.Value.RefreshedCurrentItems);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(Saved(target).ImportPending);

        // Now add an item to target so CurrentItems changes from 1 to 2 while offeredPath matches B.
        await target.ImportFixture("second", "photo.jpg");
        var countChanged = await store.ImportConfirmed(keeper, offeredPath, new ImportExpectation(inspectedB.Value.Fingerprint, 1));
        Assert.IsTrue(countChanged.Succeeded, countChanged.Failure?.Sentence);
        Assert.IsTrue(countChanged.Value!.OfferChanged);
        Assert.AreEqual(2, countChanged.Value.RefreshedCurrentItems);
        Assert.AreEqual(inspectedB.Value.Fingerprint, countChanged.Value.RefreshedOffer!.Fingerprint);
        Assert.IsEmpty(target.RecycleBin.Asked);
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(psi)!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, process.StandardError.ReadToEnd());
    }

    private static void RemoveJunction(string linkPath)
    {
        if (Directory.Exists(linkPath))
        {
            Directory.Delete(linkPath, recursive: false);
        }
    }

    private static void FlipEntryPayloadByte(string zipPath, string entryName)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(entryName);
        var headerPos = FindLocalHeader(bytes, nameBytes);
        Assert.IsGreaterThanOrEqualTo(0, headerPos, $"local header for {entryName} not found");
        var nameLen = BitConverter.ToUInt16(bytes, headerPos + 26);
        var extraLen = BitConverter.ToUInt16(bytes, headerPos + 28);
        var dataOffset = headerPos + 30 + nameLen + extraLen;
        bytes[dataOffset] ^= 0xFF;
        File.WriteAllBytes(zipPath, bytes);
    }

    private static int FindLocalHeader(byte[] bytes, byte[] nameBytes)
    {
        for (var i = 0; i <= bytes.Length - 30 - nameBytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04)
            {
                var nameLen = BitConverter.ToUInt16(bytes, i + 26);
                if (nameLen == nameBytes.Length && bytes.AsSpan(i + 30, nameLen).SequenceEqual(nameBytes))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static void RewriteStoreInArchive(string sourceZip, string destinationZip, Action<Microsoft.Data.Sqlite.SqliteConnection> mutate)
    {
        using var scratch = new ScratchFolder();
        var dbPath = scratch.File("stash.db");
        using (var src = ZipFile.OpenRead(sourceZip))
        {
            src.GetEntry("stash.db")!.ExtractToFile(dbPath, overwrite: true);
        }

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            conn.Open();
            mutate(conn);
        }

        var dbBytes = File.ReadAllBytes(dbPath);
        Rewritten(sourceZip, destinationZip, ("stash.db", dbBytes));
    }

    private static void PadToEqualLength(string srcA, string dstA, string srcB, string dstB)
    {
        File.Copy(srcA, dstA, overwrite: true);
        File.Copy(srcB, dstB, overwrite: true);
        var lenA = new FileInfo(dstA).Length;
        var lenB = new FileInfo(dstB).Length;
        if (lenA == lenB)
        {
            return;
        }

        var (shorter, diff) = lenA < lenB ? (dstA, (int)(lenB - lenA)) : (dstB, (int)(lenA - lenB));
        using var stream = new FileStream(shorter, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Update);
        zip.Comment = new string('x', diff);
    }
}
