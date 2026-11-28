using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Untagged in the chip row and its list of every tag on the real desktop (G2, G4, G5, G17): the "Untagged · N" entry
/// at the head of Every tag, the lit "Untagged" chip at the head of the tag chips and its held slot under the pointer,
/// room at default and minimum widths, and a tile drag-out released over the chip leaving the flyout up.
/// </summary>
[TestClass]
public sealed class ChipRowUntaggedTests
{
    private const string EveryTag = "Every tag";

    [TestMethod]
    public async Task EveryTagOpensOnUntaggedAndItsClickLightsTheChipAndHoldsItsSlotOnClickOff()
    {
        using var pointer = TestMouse.PutBackAfterwards();
        using var shown = Open();
        var items = await shown.OpenStash(shown.Picture("bare.png"), shown.Picture("cat.png"), shown.Picture("dog.png"));
        await shown.Tag([items[1]], "cat");
        await shown.Tag([items[2]], "dog");
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        await shown.ClickSearchInFront();

        TrayDesktop.Run(() =>
        {
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#cat", "#dog", EveryTag }, shown.ShownChips(),
                "Every tag shows while an item carries no tag and another carries one (G4)");
            RaiseClick(shown.Chip(EveryTag));
        });
        await Eventually(() => TrayDesktop.Get(() => shown.ChipRow.Picker.IsOpen));

        var entry = TrayDesktop.Get(() =>
        {
            var picker = shown.ChipRow.Picker;
            var label = UntaggedChip.EntryLabel(1);
            Assert.AreEqual(new TagPickerHeader(label, Marked: false), picker.Header);
            var button = Entry(picker, label);
            var firstTag = Entry(picker, "cat");
            Assert.IsLessThan(firstTag.TranslatePoint(default, (Visual)picker.Child!)!.Value.Y,
                button.TranslatePoint(default, (Visual)picker.Child!)!.Value.Y, "Untagged stands above every tag (G4)");
            return button;
        });

        TestMouse.Click(await ChipRowTests.ClickPoint(entry));
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.UntaggedOnly));

        var (untaggedBounds, catBounds) = TrayDesktop.Get(() =>
        {
            Assert.IsTrue(shown.Lit(Listing.UntaggedLabel));
            Assert.AreEqual(UntaggedChip.ToolTipText, ToolTip.GetTip(shown.Chip(Listing.UntaggedLabel)));
            CollectionAssert.AreEqual(new[] { items[0].Id }, shown.Listing.Items.Select(item => item.Id).ToArray());
            var chips = shown.ShownChips();
            Assert.AreEqual(Listing.UntaggedLabel, chips[4], "Untagged stands at the head of the tag chips (G5)");
            return (ChipRowTests.ChipBounds(shown, Listing.UntaggedLabel)[0], ChipRowTests.ChipBounds(shown, "#cat")[0]);
        });

        // Close the picker, then click the lit Untagged chip twice at the same point.
        TrayDesktop.Run(() => Tap(shown.Search, Key.Escape));
        await Eventually(() => TrayDesktop.Get(() => !shown.ChipRow.Picker.IsOpen));

        var spot = await ChipRowTests.ClickPoint(TrayDesktop.Get(() => shown.Chip(Listing.UntaggedLabel)));
        TestMouse.Click(spot);
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && !shown.Listing.UntaggedOnly));

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual(untaggedBounds, ChipRowTests.ChipBounds(shown, Listing.UntaggedLabel)[0], "slot held after click-off (G4, G5)");
            Assert.AreEqual(catBounds, ChipRowTests.ChipBounds(shown, "#cat")[0], "first tag chip did not slide under the pointer");
        });

        TestMouse.Click(spot);
        await Task.Delay(150);
        TrayDesktop.Run(() => Assert.AreEqual("", shown.Listing.Query, "a second click at the same spot does not filter by #cat"));
    }

    [TestMethod]
    public async Task UntaggedChipFitsBeforeTagChipsAndLeavesScopesAndEveryTagInReachAtMinimumWidth()
    {
        using var shown = Open();
        var items = await shown.OpenStash(shown.Picture("bare.png"), shown.Picture("tagged.png"));
        await shown.Tag([items[1]], "alpha beta gamma delta epsilon");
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
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All" }, chips.Take(4).ToArray());
            Assert.AreEqual(Listing.UntaggedLabel, chips[4], "Untagged takes room before any tag chip (G4, G5)");
            Assert.AreEqual(EveryTag, chips[^1], "Every tag stays at the right edge");
            Assert.AreEqual(shown.ChipRow.Bounds.Width, shown.Chip(EveryTag).Bounds.Right, 0.5);
        });
    }

    [TestMethod]
    public async Task DragOutReleasedOverLitUntaggedChipChangesNoTagsAndLeavesFlyoutUp()
    {
        var drags = new PresetDrags();
        using var shown = Open(drags);
        var items = await shown.OpenStash(shown.Picture("bare.png"), shown.Picture("tagged.png"));
        await shown.Tag([items[1]], "cat");
        await TrayDesktop.Get(() => shown.Listing.SetUntaggedOnly(true));

        var data = await shown.Files(items[0].FilePath);
        var target = await shown.DropTargetAt(Listing.UntaggedLabel);
        var effects = new List<DragDropEffects>();
        drags.During = () =>
        {
            effects.Add(RaiseDrag(target, DragDrop.DragEnterEvent, data));
            effects.Add(RaiseDrag(target, DragDrop.DropEvent, data));
        };
        drags.Ends = Outcome<bool>.Of(false);

        ChipRowTests.Drag(shown, items[0]);
        await Eventually(() => !shown.Handoff.Dragging);
        await Task.Delay(200);

        CollectionAssert.AreEqual(new[] { DragDropEffects.None, DragDropEffects.None }, effects, "Untagged accepts no drag (G5, G17)");
        Assert.IsEmpty(shown.TagsOf(items[0].Id), "no tag applied");
        Assert.AreEqual(0, shown.Uses(), "no use recorded");
        TrayDesktop.Run(() => Assert.IsTrue(shown.Window.IsVisible, "the flyout stays up (G2)"));
    }
}
