using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditedItems;
using static ImageStash.Tests.Support.ExportedStash;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

/// <summary>
/// Archive integrity and staged-store validation on <see cref="StashImport"/> and <see cref="StashArchive"/>
/// (G27, G28, G29, G35, G36): IEEE CRC-32 and byte-length checks on uncompressed pictures and metadata entries,
/// reserved/colliding/device-name archive entries, malformed staged JSON, and pure read-only pending-step
/// recoverability validation before writing the staging marker or <see cref="Settings.ImportPending"/>.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class StashImportValidationTests
{
    private readonly List<Failure> failures = [];

    private SettingsKeeper Keeper(TestStash stash) => MovingStash.Keeper(stash, failures);

    [TestMethod]
    public async Task FlippingOneByteInAnUncompressedPictureEntryRefusesTheArchiveAsDamagedWithoutTouchingTheStash()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var corrupted = source.Outside("flipped-picture.zip");
        File.Copy(archive, corrupted, overwrite: true);
        FlipEntryPayloadByte(corrupted, "cat.png");

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var imported = await store.Import(keeper, corrupted);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "flipped-picture.zip", TransferReasons.Damaged), imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    public async Task TruncatingAnUncompressedPictureEntryLengthRefusesTheArchiveAsDamagedWithoutTouchingTheStash()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var truncated = source.Outside("truncated-picture.zip");
        File.Copy(archive, truncated, overwrite: true);
        InflateCentralDirectoryUncompressedLength(truncated, "cat.png", delta: 1);

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var imported = await store.Import(keeper, truncated);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "truncated-picture.zip", TransferReasons.Damaged), imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow("manifest.json")]
    [DataRow("settings.json")]
    public async Task FlippingOneByteInAnUncompressedMetadataEntryRefusesTheArchiveAsDamaged(string entryName)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var corrupted = source.Outside($"flipped-{entryName}.zip");
        RewriteUncompressed(archive, corrupted);
        FlipEntryPayloadByte(corrupted, entryName);

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var summary = StashImport.Summary(corrupted, TestStash.ShortRetry);
        var imported = await store.Import(keeper, corrupted);

        var expected = Failure.Refusal(StashImport.Action, Path.GetFileName(corrupted), TransferReasons.Damaged);
        Assert.AreEqual(expected, summary.Failure);
        Assert.AreEqual(expected, imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow(".work")]
    [DataRow(".WORK")]
    [DataRow("originals")]
    [DataRow("ORIGINALS")]
    [DataRow("CON.png")]
    [DataRow("originals/NUL.jpg")]
    [DataRow("COM1.gif")]
    [DataRow(".imagestash-import-0123456789ab")]
    [DataRow(".imagestash-move-0123456789abcdef0123456789abcdef")]
    [DataRow("stash.db-journal")]
    [DataRow("stash.db-wal")]
    [DataRow("stash.db-shm")]
    public async Task ReservedOrDeviceNameArchiveEntryIsRefusedAsNotAnExportBeforeMarkerOrImportPending(string badEntry)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var bad = Rewritten(archive, source.Outside("bad-entry.zip"), (badEntry, MediaFixtures.Bytes("still.png")));

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var summary = StashImport.Summary(bad, TestStash.ShortRetry);
        var imported = await store.Import(keeper, bad);

        var expected = Failure.Refusal(StashImport.Action, "bad-entry.zip", TransferReasons.NotAnExport);
        Assert.AreEqual(expected, summary.Failure);
        Assert.AreEqual(expected, imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow("MANIFEST.JSON")]
    [DataRow("manifest.json")]
    [DataRow("SETTINGS.JSON")]
    [DataRow("settings.json")]
    public async Task DuplicateCaseInsensitiveMetadataEntryIsRefusedAsNotAnExport(string duplicateName)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var bad = source.Outside("duplicate-meta.zip");
        CopyWithExtraEntry(archive, bad, duplicateName, Entry(archive, duplicateName.ToLowerInvariant()));

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var summary = StashImport.Summary(bad, TestStash.ShortRetry);
        var imported = await store.Import(keeper, bad);

        var expected = Failure.Refusal(StashImport.Action, "duplicate-meta.zip", TransferReasons.NotAnExport);
        Assert.AreEqual(expected, summary.Failure);
        Assert.AreEqual(expected, imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow(-1, null)]
    [DataRow(1, 0L)]
    public async Task NegativeManifestItemsOrZeroStoreVersionIsRefusedAsNotAnExport(int items, long? storeVersion)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var bad = Rewritten(archive, source.Outside("bad-manifest.zip"), ("manifest.json", Manifest(items: items, storeVersion: storeVersion)));

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var summary = StashImport.Summary(bad, TestStash.ShortRetry);
        var imported = await store.Import(keeper, bad);

        var expected = Failure.Refusal(StashImport.Action, "bad-manifest.zip", TransferReasons.NotAnExport);
        Assert.AreEqual(expected, summary.Failure);
        Assert.AreEqual(expected, imported.Failure);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    [DataRow("malformed adoption_undo", "UPDATE items SET adoption_undo = '{not-json'")]
    [DataRow("adoption_undo bad sha256", """UPDATE items SET adoption_undo = '{"revision":1,"layers":"[]","originalFile":"cat.png","inOriginals":true,"facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"short","finishedFile":"cat.png"}'""")]
    [DataRow("malformed layers", "UPDATE items SET layers = '{not-json'")]
    [DataRow("invalid layer model", """UPDATE items SET layers = '[{"kind":"crop","rect":[-1,0,4,4]}]'""")]
    [DataRow("malformed previous_layers", "UPDATE items SET previous_layers = '{not-json'")]
    [DataRow("empty runs in layers", """UPDATE items SET layers = '[{"kind":"mark","mark":"pen","points":[[0,0],[1,1]],"runs":[],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("single-point run in layers", """UPDATE items SET layers = '[{"kind":"mark","mark":"pen","points":[[0,0],[1,1]],"runs":[[[0,0]]],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("non-array run in layers", """UPDATE items SET layers = '[{"kind":"mark","mark":"marker","points":[[0,0],[1,1]],"runs":[[0,0],[1,1]],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("runs on arrow in layers", """UPDATE items SET layers = '[{"kind":"mark","mark":"arrow","points":[[0,0],[1,1]],"runs":[[[0,0],[1,1]],[[2,2],[3,3]]],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("runs on box in layers", """UPDATE items SET layers = '[{"kind":"mark","mark":"box","rect":[0,0,4,4],"runs":[[[0,0],[1,1]]],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("malformed runs in previous_layers", """UPDATE items SET previous_layers = '[{"kind":"mark","mark":"pen","points":[[0,0],[1,1]],"runs":[[[0,0]]],"color":"#c81e1eff","thickness":"thin"}]'""")]
    [DataRow("empty pending_steps array", "UPDATE items SET pending_steps = '[]'")]
    [DataRow("illegal pending_steps order", """UPDATE items SET pending_steps = '[{"step":"place render","from":"w.png","to":"cat.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0}},{"step":"move to originals","from":"cat.png","to":"cat.png"}]'""")]
    [DataRow("save missing facts", """UPDATE items SET pending_steps = '[{"step":"place render","from":"w.png","to":"cat.png"}]'""")]
    [DataRow("adoption missing sha256", """UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"a.png","to":"cat.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0}}]'""")]
    public async Task MalformedStagedJsonOrIllegalPendingStepsIsRefusedAsNotAnExport(string _, string sql)
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var bad = WithStore(archive, source.Outside("bad-rows.zip"), sql);

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var imported = await store.Import(keeper, bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "bad-rows.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    public async Task DecodedPendingStepWhoseRequiredDiskFileIsAbsentIsRefusedAsNotAnExport()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("cat", "still.png");
        var archive = await Export(source, Keeper(source));
        var sha = new string('A', 64);
        // Without .work\, PlaceAdopted reads as IsDone (listed = 1, matching manifest.Items == 1), so only the
        // read-only recoverability check on the missing root target rejects this archive.
        var bad = WithStore(archive, source.Outside("missing-target-step.zip"),
            $$"""UPDATE items SET pending_steps = '[{"step":"hold in work","from":"cat.png","to":"h.png"},{"step":"place adopted","from":"a.png","to":"missing.png","facts":{"format":"Png","width":8,"height":6,"animated":false,"frameCount":1,"durationMs":0},"sha256":"{{sha}}"}]'""");

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);
        var before = Tree(target.Folder.Root);

        var imported = await store.Import(keeper, bad);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "missing-target-step.zip", TransferReasons.NotAnExport), imported.Failure);
        Assert.IsNull(imported.Value);
        Assert.IsEmpty(target.RecycleBin.Asked);
        Assert.IsNull(keeper.Current.ImportPending);
        Assert.IsEmpty(Beside(target));
        CollectionAssert.AreEqual(before, Tree(target.Folder.Root));
    }

    [TestMethod]
    public async Task AnOrdinaryItemNamedWithAMarkerPrefixExportsAndImportsCleanly()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture(".imagestash-move-cat", "still.png");
        var archive = await Export(source, Keeper(source));

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);

        var imported = await store.Import(keeper, archive);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        target.Close();
        Assert.IsNotNull((await target.Open()).Store);
        Assert.AreEqual(".imagestash-move-cat", (await target.All()).Single().Name);
    }

    [TestMethod]
    public async Task ACraftedExportWithARecoverablePendingSaveWithoutWorkFolderImportsAndRecoversCleanly()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        // FirstSaveMoved leaves a pending first Save whose original is in originals\ and whose render waits in .work\.
        var pending = await FirstSaveMoved(source, "still.webp");
        source.Close();

        // Package a crafted export carrying stash.db (with pending_steps IS NOT NULL) and originals/cat.webp, with NO .work\.
        var dbBytes = File.ReadAllBytes(source.Folder.StoreFile);
        var origFile = Directory.EnumerateFiles(source.Folder.Originals).Single();
        var origName = Path.GetFileName(origFile);
        var crafted = Zip(
            source.Outside("recoverable-pending-save.zip"),
            ("manifest.json", Manifest(items: 1)),
            ("settings.json", Json(TravellingSettings.Of(new Settings()))),
            ("stash.db", dbBytes),
            ("originals/" + origName, File.ReadAllBytes(origFile)));

        using var target = new TestStash();
        var store = await Target(target);
        var keeper = Keeper(target);

        var imported = await store.Import(keeper, crafted);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.ToString());
        Assert.IsNull(keeper.Current.ImportPending);
        target.Close();
        var reopened = await target.Open();
        Assert.IsNotNull(reopened.Store, string.Join("; ", reopened.Failures));
        Assert.IsEmpty(reopened.Failures);
        var item = (await target.All()).Single();
        Assert.AreEqual(pending.Id, item.Id);
        Assert.IsTrue(File.Exists(item.FilePath), "the pending Save rendered into the root at open");
        Assert.AreEqual(BlackBoxAndBox, (await reopened.Store.ForEdit(item.Id)).Value!.Layers);
    }

    private static async Task<StashStore> Target(TestStash stash)
    {
        var store = await stash.OpenCleanly();
        await stash.Import("existing");
        return store;
    }

    private static void RewriteUncompressed(string sourceZip, string destinationZip)
    {
        using var from = ZipFile.OpenRead(sourceZip);
        using var to = ZipFile.Open(destinationZip, ZipArchiveMode.Create);
        foreach (var entry in from.Entries)
        {
            using var read = entry.Open();
            using var write = to.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
            read.CopyTo(write);
        }
    }

    private static void CopyWithExtraEntry(string sourceZip, string destinationZip, string extraName, byte[] extraBytes)
    {
        using var from = ZipFile.OpenRead(sourceZip);
        using var to = ZipFile.Open(destinationZip, ZipArchiveMode.Create);
        foreach (var entry in from.Entries)
        {
            using var read = entry.Open();
            using var write = to.CreateEntry(entry.FullName).Open();
            read.CopyTo(write);
        }

        using var extra = to.CreateEntry(extraName).Open();
        extra.Write(extraBytes);
    }

    private static void FlipEntryPayloadByte(string zipPath, string entryName)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var nameBytes = Encoding.ASCII.GetBytes(entryName);
        for (var at = 0; at + 30 + nameBytes.Length < bytes.Length; at++)
        {
            if (BitConverter.ToUInt32(bytes, at) == 0x0403_4b50
                && BitConverter.ToUInt16(bytes, at + 26) == nameBytes.Length
                && bytes.AsSpan(at + 30, nameBytes.Length).SequenceEqual(nameBytes))
            {
                var dataOffset = at + 30 + nameBytes.Length + BitConverter.ToUInt16(bytes, at + 28);
                bytes[dataOffset] ^= 0x01;
                File.WriteAllBytes(zipPath, bytes);
                return;
            }
        }

        throw new InvalidOperationException($"Entry '{entryName}' not found in '{zipPath}'.");
    }

    private static void InflateCentralDirectoryUncompressedLength(string zipPath, string entryName, uint delta)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var nameBytes = Encoding.ASCII.GetBytes(entryName);
        for (var at = 0; at + 46 + nameBytes.Length <= bytes.Length; at++)
        {
            if (BitConverter.ToUInt32(bytes, at) == 0x0201_4b50
                && BitConverter.ToUInt16(bytes, at + 28) == nameBytes.Length
                && bytes.AsSpan(at + 46, nameBytes.Length).SequenceEqual(nameBytes))
            {
                var uncompressedSize = BitConverter.ToUInt32(bytes, at + 24);
                BitConverter.TryWriteBytes(bytes.AsSpan(at + 24, 4), uncompressedSize + delta);
                File.WriteAllBytes(zipPath, bytes);
                return;
            }
        }

        throw new InvalidOperationException($"Central directory entry '{entryName}' not found in '{zipPath}'.");
    }
}
