using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The pinned section in the chip row on the real desktop (G2, G4, G5, G17): the section's place and divider before
/// other chips, Untagged and pinned room at minimum width, and a tile drag-out dropped onto a grey pinned chip.
/// </summary>
[TestClass]
public sealed class ChipRowPinnedTests
{
    private const string EveryTag = "Every tag";

    [TestMethod]
    public async Task PinnedSectionStandsBeforeOtherChipsWithDividerAndFitsBesideUntaggedAndEveryTagAtMinimumWidth()
    {
        using var shown = Open();
        var items = await shown.OpenStash(shown.Picture("bare.png"), shown.Picture("tagged.png"));
        await shown.Tag([items[1]], "alpha beta gamma delta epsilon");
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("delta"))).Succeeded);
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));

        TrayDesktop.Run(() =>
        {
            var chips = shown.ShownChips();
            CollectionAssert.AreEqual(new[] { "Recent", "Hot", "Favorites", "All" }, chips.Take(4).ToArray());
            Assert.AreEqual("#delta", chips[4], "pinned chip stands ahead of other tag chips (G4)");
            Assert.HasCount(2, shown.ChipRow.Children.OfType<Border>(), "scope divider and pinned section divider");
            var deltaBounds = shown.Chip("#delta").Bounds;
            var alphaBounds = shown.Chip("#alpha").Bounds;
            var sectionDivider = shown.ChipRow.Children.OfType<Border>().Last();
            Assert.IsTrue(sectionDivider.IsHitTestVisible);
            Assert.IsLessThan(sectionDivider.Bounds.Left, deltaBounds.Right);
            Assert.IsLessThan(alphaBounds.Left, sectionDivider.Bounds.Right);
        });

        await TrayDesktop.Get(() => shown.Listing.SetUntaggedOnly(true));
        TrayDesktop.Run(() =>
        {
            shown.Window.Width = WindowSize.Minimum.Width;
            shown.Window.Height = WindowSize.Minimum.Height;
        });
        await Eventually(() => TrayDesktop.Get(() => Math.Abs(shown.Window.ClientSize.Width - WindowSize.Minimum.Width) <= 0.5));

        TrayDesktop.Run(() =>
        {
            var chips = shown.ShownChips();
            CollectionAssert.AreEqual(new[] { "Recent", "Hot", "Favorites", "All" }, chips.Take(4).ToArray());
            Assert.AreEqual(Listing.UntaggedLabel, chips[4], "Untagged stands ahead of pinned chips (G5)");
            Assert.AreEqual("#delta", chips[5], "pinned chip takes room before other tag chips");
            Assert.AreEqual(EveryTag, chips[^1], "Every tag stays at the right edge");
            Assert.AreEqual(shown.ChipRow.Bounds.Width, shown.Chip(EveryTag).Bounds.Right, 0.5);
        });
    }

    [TestMethod]
    public async Task DragOutReleasedOverGreyPinnedChipAppliesTagWithoutRecordingUseAndLeavesFlyoutUp()
    {
        var drags = new PresetDrags();
        using var shown = Open(drags);
        var items = await shown.OpenStash(shown.Picture("cat.png"), shown.Picture("dog.png"));
        await shown.Tag([items[0]], "cat");
        await shown.Tag([items[1]], "dog");
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("cat"))).Succeeded);
        await TrayDesktop.Get(() => shown.Listing.SetQuery("dog"));
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Chip("#cat").Opacity < 1));

        var data = await shown.Files(items[1].FilePath);
        var target = await shown.DropTargetAt("#cat");
        var effects = new List<DragDropEffects>();
        drags.During = () =>
        {
            effects.Add(RaiseDrag(target, DragDrop.DragEnterEvent, data));
            effects.Add(RaiseDrag(target, DragDrop.DropEvent, data));
        };
        drags.Ends = Outcome<bool>.Of(false);

        ChipRowTests.Drag(shown, items[1]);
        await Eventually(() => !shown.Handoff.Dragging);
        await Eventually(() => shown.TagsOf(items[1].Id).Contains("cat"));

        CollectionAssert.AreEqual(new[] { DragDropEffects.Copy, DragDropEffects.Copy }, effects, "grey pinned chip accepts tile drop (G17)");
        Assert.Contains("cat", shown.TagsOf(items[1].Id), "dropped tile received the pinned tag");
        Assert.AreEqual(0, shown.Uses(), "dropping on a pinned chip records no use (G10)");
        TrayDesktop.Run(() => Assert.IsTrue(shown.Window.IsVisible, "the flyout stays up (G2)"));
    }

    [TestMethod]
    public async Task DraggingAPinnedChipReordersItWithoutFilteringOrHidingAndEscCancelsDrag()
    {
        using var pointer = TestMouse.PutBackAfterwards();
        using var shown = Open();
        var items = await shown.OpenStash(shown.Picture("one.png"));
        // Short tags, so all three pinned chips fit beside the four scopes and Every tag at the flyout's default width.
        await shown.Tag(items, "al be ga");
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("al"))).Succeeded);
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("be"))).Succeeded);
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("ga"))).Succeeded);
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        await shown.ClickSearchInFront();

        TrayDesktop.Run(() => Assert.IsLessThan(shown.ChipRow.Children.OfType<Button>().Single(chip => chip.Content is StackPanel).Bounds.Left, shown.Chip("#ga").Bounds.Right, "every pinned chip stands before Every tag"));
        var al = TestMouse.Centre(TrayDesktop.Get(() => shown.Chip("#al")));
        var alLeft = TrayDesktop.Get(() => shown.Chip("#al").Bounds.Left);
        var pastGa = TrayDesktop.Get(() =>
        {
            var chip = shown.Chip("#ga");
            return chip.PointToScreen(new Point(chip.Bounds.Width + 20, chip.Bounds.Height / 2));
        });

        // Drag #al past #ga and press Esc: drag cancels without reordering, clearing search, or hiding flyout.
        TestMouse.Press(al);
        TestMouse.MoveTo(pastGa);
        await Eventually(() => TrayDesktop.Get(() => shown.Chip("#al").ZIndex == 1));
        TestHotKeys.Tap(0x1B);
        await Eventually(() => TrayDesktop.Get(() => shown.Chip("#al").ZIndex == 0));
        TestMouse.Release(pastGa);
        TrayDesktop.Run(() =>
        {
            Assert.IsTrue(shown.Window.IsVisible, "Esc during pinned chip drag does not hide the flyout (G2)");
            CollectionAssert.AreEqual(new[] { "al", "be", "ga" }, shown.Listing.PinnedChips.Select(c => c.Tag).ToArray());
        });

        // Hit tests answer from the last rendered frame: the next press finds #al only once a frame shows it back in place.
        await Eventually(() => TrayDesktop.Get(() => shown.Chip("#al").Bounds.Left == alLeft));
        await Task.Delay(200);

        // Drag #al past #ga and release: reorders to be, ga, al without clicking or hiding.
        TestMouse.Press(al);
        TestMouse.MoveTo(pastGa);
        await Eventually(() => TrayDesktop.Get(() => shown.Chip("#al").ZIndex == 1));
        TestMouse.Release(pastGa);
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.PinnedChips.Select(c => c.Tag).SequenceEqual(["be", "ga", "al"])));

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual("", shown.Listing.Query, "drag reorder does not toggle tag search");
            Assert.IsTrue(shown.Window.IsVisible, "flyout stays up after pinned chip reorder (G2)");
            Assert.AreEqual(0, shown.Uses(), "pinned chip reorder records no use (G10)");
        });
    }
}
