using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>Movement keys pressed in the grid behind a Space that has yet to open the preview (G7, G19).</summary>
public sealed partial class PendingQueryKeysTests
{
    [TestMethod]
    [DataRow(Key.Delete, false, false)]
    [DataRow(Key.Delete, false, true)]
    [DataRow(Key.Delete, true, false)]
    [DataRow(Key.Delete, true, true)]
    [DataRow(Key.Enter, false, false)]
    [DataRow(Key.Enter, false, true)]
    [DataRow(Key.Enter, true, false)]
    [DataRow(Key.Enter, true, true)]
    public async Task APageKeyQueuedBehindSpaceStepsThePreviewBeforeTheNextKey(Key act, bool back, bool scopeRead)
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);
        Key[] presses = back ? [Key.Down, Key.Space, Key.PageUp, act] : [Key.Space, Key.PageDown, act];
        if (scopeRead)
        {
            Assert.IsTrue((await listed.Stash.Store!.SetFavorite(matches, true)).All(result => result.Succeeded));
        }

        await PressDuringRead(listed, scopeRead, presses);

        var reached = matches[back ? 0 : 1];
        if (act == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { reached.FilePath }, listed.Stash.RecycleBin.Asked, "Del takes the item stepped to, alone (G18)");
            Assert.IsNull((await listed.Stash.Store!.Item(reached.Id)).Value);
            Assert.AreEqual(matches[back ? 1 : 2].Id, listed.PreviewItem?.Id, "the preview goes on from the item stepped to");
        }
        else
        {
            CollectionAssert.AreEqual(new[] { reached.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(), "Enter hands over the item stepped to, alone (G8)");
            Assert.AreEqual(reached.Id, listed.PreviewItem?.Id);
            CollectionAssert.AreEqual(new[] { reached.Id }, listed.Listing.Selection.ToArray(), "the item shown is selected alone (G19)");
        }

        Assert.IsTrue(listed.PreviewOpen);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task APageKeyQueuedAtTheListsEndLeavesThePreviewThereAndTheNextKeyActs(bool back)
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);
        Key[] presses = back ? [Key.Space, Key.PageUp, Key.Delete] : [Key.End, Key.Space, Key.PageDown, Key.Delete];

        await PressDuringRead(listed, scopeRead: false, presses);

        CollectionAssert.AreEqual(new[] { matches[back ? 0 : 3].FilePath }, listed.Stash.RecycleBin.Asked, "that way the step does nothing (G19)");
    }

    [TestMethod]
    public async Task PageKeysQueuedBehindSpaceEachStepOneItemInPressOrder()
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);

        await PressDuringRead(listed, scopeRead: false, Key.Space, Key.PageUp, Key.PageDown, Key.PageDown, Key.Enter);

        CollectionAssert.AreEqual(new[] { matches[2].FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "the step back from the first does nothing, and only then two go on; a step lost, or taken out of order, ends elsewhere");
    }

    [TestMethod]
    [DataRow(Key.F2, KeyModifiers.None)]
    [DataRow(Key.T, KeyModifiers.Control)]
    public async Task APageKeyQueuedBehindAPreviewFieldLeavesTheGridAloneAndDiscardsTheActAfterIt(Key opensField, KeyModifiers modifiers)
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);
        var pressed = new List<Task>();
        using (listed.Stash.HoldStore())
        {
            _ = listed.Listing.SetQuery("cat");
            if (opensField == Key.T)
            {
                pressed.Add(listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid));
            }

            pressed.Add(listed.Press(opensField, modifiers, KeyPlace.Grid));
            pressed.Add(listed.Press(Key.PageDown, KeyModifiers.None, KeyPlace.Grid));
            pressed.Add(listed.Press(Key.Delete, KeyModifiers.None, KeyPlace.Grid));
        }

        await Task.WhenAll(pressed);
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked, "Del belongs to the field (G7)");
        Assert.AreEqual(matches[0].Id, listed.PreviewItem?.Id);
        CollectionAssert.AreEqual(new[] { matches[0].Id }, listed.Listing.Selection.ToArray());
    }

    [TestMethod]
    [DataRow(Key.PageDown)]
    [DataRow(Key.Down)]
    public async Task AStepQueuedBehindAnEditStillOpeningLeavesThePreviewOnTheItemEdited(Key step)
    {
        using var listed = await Listed();
        var (newer, _) = await DogAndTwoCats(listed);
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            Task opened, edited, stepped, copied;
            using (listed.Stash.HoldStore())
            {
                _ = listed.Listing.SetQuery("cat");
                opened = listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid);
                edited = listed.Press(Key.E, KeyModifiers.Control, KeyPlace.Grid);
                stepped = listed.Press(step, KeyModifiers.None, KeyPlace.Grid);
                copied = listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
            }

            await Task.WhenAll(opened, edited, stepped, copied);
            Assert.AreEqual(newer.Id, listed.Editing.Session?.Item.Id);
            Assert.AreEqual(newer.Id, listed.PreviewItem?.Id, "the editor opens over the item it was asked for (G20)");
            CollectionAssert.AreEqual(new[] { newer.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(), "Ctrl+C copies the item edited");
            listed.Editing.Cancel();
        }));
    }

    [TestMethod]
    [DataRow(Key.Home)]
    [DataRow(Key.End)]
    public async Task HomeAndEndQueuedBehindSpaceMoveNothing(Key key)
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);

        await PressDuringRead(listed, scopeRead: false, Key.Down, Key.Space, key, Key.Delete);

        CollectionAssert.AreEqual(new[] { matches[1].FilePath }, listed.Stash.RecycleBin.Asked, "only the grid takes Home and End (G7, G19)");
    }

    [TestMethod]
    [DataRow(Key.Down)]
    [DataRow(Key.Up)]
    public async Task AShiftArrowQueuedBehindSpaceDiscardsTheActAfterIt(Key arrow)
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);
        Task opened, extended, deleted;
        using (listed.Stash.HoldStore())
        {
            _ = listed.Listing.SetQuery("cat");
            opened = listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid);
            extended = listed.Press(arrow, KeyModifiers.Shift, KeyPlace.Grid);
            deleted = listed.Press(Key.Delete, KeyModifiers.None, KeyPlace.Grid);
        }

        await Task.WhenAll(opened, extended, deleted);
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked, "the range the person asked for was never made, so nothing is deleted");
        Assert.IsTrue(listed.PreviewOpen);
        Assert.AreEqual(matches[0].Id, listed.PreviewItem?.Id);
        CollectionAssert.AreEqual(new[] { matches[0].Id }, listed.Listing.Selection.ToArray());
    }

    [TestMethod]
    public async Task APageKeyRevealsAnUnmovedFocusOnlyInTheGrid()
    {
        using var listed = await Listed();
        var matches = await FourCats(listed);
        await listed.Listing.SetQuery("cat");
        listed.Listing.Focus(matches[^1].Id);
        var revealed = 0;

        await Keys(listed).Move(Direction.PageDown, () => revealed++);
        Assert.AreEqual(1, revealed, "a scrolled-away focus the key cannot move comes back into view");

        await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid);
        await Keys(listed).Move(Direction.PageDown, () => revealed++);
        Assert.AreEqual(1, revealed, "behind the preview there is no grid to scroll");
        Assert.AreEqual(matches[^1].Id, listed.PreviewItem?.Id);
    }

    /// <summary>The keys pressed in the grid while the four cats are still being read, by a search or as Favorites, then all of them done.</summary>
    private static async Task PressDuringRead(ListedStash listed, bool scopeRead, params Key[] presses)
    {
        var pressed = new List<Task>();
        using (listed.Stash.HoldStore())
        {
            pressed.Add(scopeRead ? listed.Listing.ShowScope(Scope.Favorites) : listed.Listing.SetQuery("cat"));
            Assert.IsFalse(listed.Listing.Settled);
            pressed.AddRange(presses.Select(key => listed.Press(key, KeyModifiers.None, KeyPlace.Grid)));
            Assert.IsFalse(listed.PreviewOpen, "Space waits for what is being read");
        }

        await Task.WhenAll(pressed);
        await listed.Listing.Settle();
    }
}
