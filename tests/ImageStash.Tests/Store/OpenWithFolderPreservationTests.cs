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
}
