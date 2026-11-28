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
            var deltaBounds = ChipRowTests.ChipBounds(shown, "#delta")[0];
            var alphaBounds = ChipRowTests.ChipBounds(shown, "#alpha")[0];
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
        await shown.Tag(items, "alpha beta gamma");
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("alpha"))).Succeeded);
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("beta"))).Succeeded);
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.PinTag("gamma"))).Succeeded);
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        await shown.ClickSearchInFront();

        var alpha = TestMouse.Centre(TrayDesktop.Get(() => shown.Chip("#alpha")));
        var gamma = TestMouse.Centre(TrayDesktop.Get(() => shown.Chip("#gamma")));

        // Drag #alpha past #gamma and press Esc: drag cancels without reordering, clearing search, or hiding flyout.
        TestMouse.Press(alpha);
        TestMouse.MoveTo(gamma);
        TrayDesktop.Run(() =>
        {
            var esc = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = shown.Window };
            shown.Window.RaiseEvent(esc);
            Assert.IsTrue(esc.Handled, "Esc is consumed by cancelling an active pinned chip drag");
        });
        TestMouse.Release(gamma);
        TrayDesktop.Run(() =>
        {
            Assert.IsTrue(shown.Window.IsVisible, "Esc during pinned chip drag does not hide the flyout (G2)");
            CollectionAssert.AreEqual(new[] { "alpha", "beta", "gamma" }, shown.Listing.PinnedChips.Select(c => c.Tag).ToArray());
        });

        // Drag #alpha past #gamma and release: reorders to beta, gamma, alpha without clicking or hiding.
        TestMouse.Press(alpha);
        TestMouse.MoveTo(gamma);
        TestMouse.Release(gamma);
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.PinnedChips.Select(c => c.Tag).SequenceEqual(["beta", "gamma", "alpha"])));

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual("", shown.Listing.Query, "drag reorder does not toggle tag search");
            Assert.IsTrue(shown.Window.IsVisible, "flyout stays up after pinned chip reorder (G2)");
            Assert.AreEqual(0, shown.Uses(), "pinned chip reorder records no use (G10)");
        });
    }
}
