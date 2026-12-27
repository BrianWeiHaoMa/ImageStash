using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A movement key whose turn comes behind an overlay (<see cref="QueuedPreviewStep"/>): it steps the preview only while
/// nothing over the preview has the keys, and an editor or "Tags of …" field over the grid alone keeps page keys off it (G7, G19, G20).
/// </summary>
[TestClass]
public sealed class QueuedPreviewStepTests
{
    [TestMethod]
    [DataRow(Direction.Up, 0)]
    [DataRow(Direction.Left, 0)]
    [DataRow(Direction.PageUp, 0)]
    [DataRow(Direction.Down, 2)]
    [DataRow(Direction.Right, 2)]
    [DataRow(Direction.PageDown, 2)]
    public async Task AStepWaitsForNoFieldListOrEditorToHaveTheKeys(Direction direction, int reached)
    {
        using var listed = await ListedStash.Open();
        var items = await OnTheMiddleOfThree(listed);
        var shown = new List<long>();

        Assert.IsTrue(Take(keysTaken: true), "the key never moves the grid behind the preview");
        Assert.IsEmpty(shown, "the preview stays on its item under what has the keys");
        Assert.IsTrue(Take(keysTaken: false));
        CollectionAssert.AreEqual(new[] { items[reached].Id }, shown);

        bool Take(bool keysTaken) => QueuedPreviewStep.Take(direction, extendSelection: false, previewOpen: true, overlayOpen: true,
            () => keysTaken, listed.PreviewStepping, item => shown.Add(item.Id));
    }

    [TestMethod]
    [DataRow(Direction.PageUp, false, true)]
    [DataRow(Direction.PageDown, false, true)]
    [DataRow(Direction.First, false, true)]
    [DataRow(Direction.Last, false, true)]
    [DataRow(Direction.Down, true, true)]
    [DataRow(Direction.Down, false, false)]
    public async Task WithNoPreviewAKeyThatOnlyTheGridTakesStopsAtAnyOverlay(Direction direction, bool extend, bool stops)
    {
        using var listed = await ListedStash.Open();
        await OnTheMiddleOfThree(listed);

        Assert.AreEqual(stops, Take(overlayOpen: true));
        Assert.IsFalse(Take(overlayOpen: false), "with nothing over the grid the key is the grid's");

        bool Take(bool overlayOpen) => QueuedPreviewStep.Take(direction, extend, previewOpen: false, overlayOpen,
            () => false, listed.PreviewStepping, _ => Assert.Fail("no preview is open"));
    }

    private static async Task<IReadOnlyList<StashItem>> OnTheMiddleOfThree(ListedStash listed)
    {
        for (var i = 1; i <= 3; i++)
        {
            await listed.Stash.Import($"cat {i}", MediaFixtures.DistinctPng(i));
        }

        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;
        listed.PreviewOpen = true;
        listed.PreviewItem = items[1];
        return items;
    }
}
