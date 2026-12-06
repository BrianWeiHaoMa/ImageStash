using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditedItems;

namespace ImageStash.Tests.Store;

/// <summary>
/// Placed Save recovery (State: Save, G26, G28): an already-placed first or second Save carrying recorded facts
/// completes directly via <see cref="ItemSave.CompleteSave"/> without calling the renderer or overwriting the placed
/// render, keeping its recorded facts paired even if a missing font would render different dimensions.
/// </summary>
[TestClass]
public sealed class ItemSaveRecoveryPlacedTests
{
    private static readonly MediaFacts StillPng = new(ImageFormat.Png, 8, 6, false, 1, 0);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PlacedSaveWithRecordedFactsCompletesWithoutCallingRenderer(bool secondSave)
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var cat = secondSave ? await SecondSavePlaced(stash) : await FirstSavePlaced(stash);
        var placedBytes = File.ReadAllBytes(stash.Folder.InRoot("cat.png"));
        var rendererCalled = false;
        stash.Renderer = (orig, name, layers, format, workPath, retry) =>
        {
            rendererCalled = true;
            return Refusing(orig, name, layers, format, workPath, retry);
        };

        var opening = await stash.Open();

        Assert.IsEmpty(opening.Failures, string.Join("; ", opening.Failures));
        Assert.IsFalse(rendererCalled, "placed Save with PlaceRender.Facts must complete without calling Renderer");
        Assert.IsEmpty(stash.RenderCalls);
        CollectionAssert.AreEqual(placedBytes, File.ReadAllBytes(stash.Folder.InRoot("cat.png")));
        var row = Row(stash, cat.Id);
        Assert.IsEmpty(row.Steps);
        Assert.AreEqual(row.LayerRevision, row.RenderedRevision);
        Assert.AreEqual(StillPng, (await Listed(stash.Store!, cat.Id)).Facts);
    }

    [TestMethod]
    public async Task PlacedSecondSaveKeepsRecordedFactsPairedWhenCompleteSaveCannotCommitYet()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var cat = await SecondSavePlaced(stash);
        var placedBytes = File.ReadAllBytes(stash.Folder.InRoot("cat.png"));
        var placedStep = Row(stash, cat.Id).Steps.Single();
        // Even if a missing font would cause a fresh render to produce different dimensions, recovery must not overwrite the placed file.
        stash.Renderer = (orig, name, layers, format, workPath, retry) =>
        {
            var distinct = MediaFixtures.DistinctPng(9, 20, 30);
            File.WriteAllBytes(workPath, distinct);
            return Outcome<MediaRender>.Of(new MediaRender(new MediaFacts(ImageFormat.Png, 20, 30, false, 1, 0), System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(orig))));
        };

        var opening = await stash.Open();

        Assert.IsEmpty(opening.Failures, string.Join("; ", opening.Failures));
        Assert.IsEmpty(stash.RenderCalls);
        CollectionAssert.AreEqual(placedBytes, File.ReadAllBytes(stash.Folder.InRoot("cat.png")));
        Assert.AreEqual(placedStep.Facts, (await Listed(stash.Store!, cat.Id)).Facts);
    }
}
