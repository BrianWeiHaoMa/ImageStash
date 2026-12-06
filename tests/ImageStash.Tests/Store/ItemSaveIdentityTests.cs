using ImageStash.Editor;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditedItems;

namespace ImageStash.Tests.Store;

/// <summary>
/// Original-identity verification on layerless Save and Save as new item (G21, G26, G27, G35): finishing a stalled
/// Open with… Undo or forward adoption never lets a layerless editor Save erase restored layers or a layerless Save as
/// new item copy the wrong original, while explicit menu Revert to original still reverts to the current original.
/// </summary>
[TestClass]
public sealed class ItemSaveIdentityTests
{
    [TestMethod]
    public async Task LayerlessEditorSaveAfterStalledAdoptionUndoRefusesAndPreservesRestoredLayers()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var saved = await stash.SaveEdit(original, BlackBoxAndBox);
        Assert.IsTrue(saved.Succeeded, saved.Failure?.ToString());

        var adoptedBytes = MediaFixtures.DistinctPng(5, 12, 10);
        await OpenedWith.AwaitingRewrite(stash, saved.Value!, adoptedBytes);
        var adopted = await OpenedWith.Adopt(stash, original.Id);
        Assert.IsFalse(adopted.Edited);

        // Hold the adopted file so UndoAdoption stalls at SetAsideAdopted (row remains listed on B).
        using (TestStash.Hold(adopted.FilePath))
        {
            var stalled = await store.UndoAdoption(original.Id, adopted.RenderedRevision);
            Assert.IsFalse(stalled.Succeeded);
        }

        // Open Edit on B (0 layers); Save with empty layers must finish UndoAdoption (restoring A + layers) and refuse.
        using var session = await EditorSessions.Open(stash, adopted);
        Assert.IsTrue(session.Layers.IsEmpty);

        var result = await session.Save();

        Assert.AreEqual(EditEnding.Refused, result.Ending);
        Assert.AreEqual(ItemSave.ChangedWhileRendered, result.Failure?.Reason);
        var after = (await store.ForEdit(original.Id)).Value!;
        Assert.IsTrue(after.Item.Edited, "original A's restored layers must remain intact");
        Assert.AreEqual(BlackBoxAndBox, after.Layers);
        Assert.AreEqual(BlackBoxAndBox, after.RenderedLayers);
    }

    [TestMethod]
    public async Task LayerlessSaveAfterTemporarilyUnlistedStalledAdoptionUndoRefusesAndPreservesRestoredLayers()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var saved = await stash.SaveEdit(original, BlackBoxAndBox);
        Assert.IsTrue(saved.Succeeded, saved.Failure?.ToString());

        var adoptedBytes = MediaFixtures.DistinctPng(5, 12, 10);
        await OpenedWith.AwaitingRewrite(stash, saved.Value!, adoptedBytes);
        var adopted = await OpenedWith.Adopt(stash, original.Id);
        // Rename after adoption so UndoAdoption's RenameInOriginals must move originals\cat.png -> originals\dog.png.
        adopted = (await store.Rename(adopted, "dog")).Value!;
        var shownB = (await store.ForEdit(original.Id)).Value!.OriginalSha256;

        // Hold originals\cat.png so UndoAdoption sets aside B then stalls on RenameInOriginals (row temporarily unlisted).
        var originalInOriginals = stash.Folder.InOriginals("cat.png");
        using (TestStash.Hold(originalInOriginals))
        {
            var stalled = await store.UndoAdoption(original.Id, adopted.RenderedRevision);
            Assert.IsFalse(stalled.Succeeded);
        }

        Assert.IsNull((await store.Item(original.Id)).Value, "row is temporarily unlisted while UndoAdoption is stopped mid-step");

        var refused = await store.Save(adopted, LayerList.Empty, null, expectedOriginalSha256: shownB);

        Assert.IsFalse(refused.Succeeded);
        Assert.AreEqual(ItemSave.ChangedWhileRendered, refused.Failure?.Reason);
        var after = (await store.ForEdit(original.Id)).Value!;
        Assert.IsTrue(after.Item.Edited, "original A's restored layers must remain intact");
        Assert.AreEqual(BlackBoxAndBox, after.Layers);
    }

    [TestMethod]
    public async Task LayerlessSaveAsNewItemAfterStalledForwardAdoptionRefusesAndCreatesNoNewItem()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var adoptedBytes = MediaFixtures.DistinctPng(5, 12, 10);
        await OpenedWith.AwaitingRewrite(stash, original, adoptedBytes);

        // Hold original's file so forward adoption stalls at HoldInWork (row remains listed on A).
        using (TestStash.Hold(original.FilePath))
        {
            var stalled = await store.AdoptRewrite(original.Id);
            Assert.IsFalse(stalled.Succeeded);
        }

        using var session = await EditorSessions.Open(stash, original);

        var result = await session.SaveAsNewItem();

        Assert.AreEqual(EditEnding.Refused, result.Ending);
        Assert.AreEqual(ItemSave.ChangedWhileRendered, result.Failure?.Reason);
        Assert.HasCount(1, await stash.All(), "no new item should be created");
    }

    [TestMethod]
    public async Task LayerlessSaveAsNewItemAfterTemporarilyUnlistedStalledAdoptionRefusesAndCreatesNoNewItem()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var shownA = (await store.ForEdit(original.Id)).Value!.OriginalSha256;
        var adoptedBytes = MediaFixtures.DistinctPng(5, 12, 10);
        await OpenedWith.AwaitingRewrite(stash, original, adoptedBytes);

        // Hold the adopted work file after HoldInWork succeeds so PlaceAdopted stalls (row temporarily unlisted).
        using var hold = await HoldPlacedWorkFileDuringAdoption(stash, original.Id);
        Assert.IsNotNull(hold);
        hold.Dispose();

        Assert.IsNull((await store.Item(original.Id)).Value, "row is temporarily unlisted while PlaceAdopted is stopped");

        var refused = await store.SaveAsNewItem(original, LayerList.Empty, null, expectedOriginalSha256: shownA);

        Assert.IsFalse(refused.Succeeded);
        Assert.AreEqual(ItemSave.ChangedWhileRendered, refused.Failure?.Reason);
        Assert.HasCount(1, await stash.All(), "no new item should be created");
    }

    [TestMethod]
    public async Task ExplicitMenuRevertToOriginalStillRevertsWithoutExpectedOriginalHash()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var original = await stash.ImportFixture("cat", "still.png");
        var saved = (await stash.SaveEdit(original, BlackBoxAndBox)).Value!;

        var reverted = await store.Save(saved, LayerList.Empty, null);

        Assert.IsTrue(reverted.Succeeded, reverted.Failure?.ToString());
        Assert.IsFalse(reverted.Value!.Edited);
        Assert.AreEqual(LayerList.Empty, (await store.ForEdit(original.Id)).Value!.Layers);
    }

    /// <summary>Holds the taken adoption file in <c>.work\</c> during <see cref="StashStore.AdoptRewrite"/> so <c>HoldInWork</c> succeeds and <c>PlaceAdopted</c> fails.</summary>
    internal static async Task<FileStream?> HoldPlacedWorkFileDuringAdoption(TestStash stash, long id)
    {
        FileStream? hold = null;
        var previous = stash.Reader;
        stash.Reader = (path, name, retry) =>
        {
            var read = previous(path, name, retry);
            if (hold is null && stash.Folder.IsWorkFile(path))
            {
                hold = TestStash.Hold(path);
            }

            return read;
        };
        try
        {
            var adopted = await stash.Store!.AdoptRewrite(id);
            Assert.IsFalse(adopted.Succeeded, "PlaceAdopted should fail while .work\\ file is held");
            return hold;
        }
        finally
        {
            stash.Reader = previous;
        }
    }
}
