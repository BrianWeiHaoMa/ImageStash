using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;
using static ImageStash.Tests.Support.TagMenuControls;

namespace ImageStash.Tests.Window;

/// <summary>
/// ChipRow unpinned button reuse and drop hit/visibility/spelling checks (G4, G17).
/// </summary>
[TestClass]
public sealed class ChipRowStabilityTests
{
    [TestMethod]
    public async Task RenamingAnEarlierUnpinnedChipReusesLaterButtonsAndKeepsActiveTagRenameBox()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.Import("a", TestStash.Bytes(1));
        var b = await listed.Stash.Import("b", TestStash.Bytes(2));
        listed.Stash.Tag(a.Id, "alpha");
        listed.Stash.Tag(b.Id, "beta");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = Chips(listed);
            var betaChip = Chip(row, "beta");
            var renameBox = OpenRename(betaChip);
            renameBox.Text = "draft-name";

            // Rename earlier chip #alpha -> #aardvark so index 0 changes while #beta stays at index 1.
            Assert.IsTrue((await listed.Organising.RenameTag(listed.Listing.Store!, "alpha", "aardvark")).Succeeded);
            await listed.Listing.Settle();
            Dispatcher.UIThread.RunJobs();

            var reusedBeta = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "#beta");
            Assert.AreSame(betaChip, reusedBeta, "unchanged unpinned chip button is reused by tag identity");
            Assert.AreSame(renameBox, betaChip.Content, "active TagRenameBox on later chip stays attached");
            Assert.AreEqual("draft-name", renameBox.Text, "in-progress rename draft is preserved");
        }));
    }

    [TestMethod]
    public async Task ChipDropRejectsOutOfBoundsAndHiddenOverflowChipsAndUsesLiveSpellingAfterCaseRename()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var target = await listed.Stash.Import("target", TestStash.Bytes(1));
        var c1 = await listed.Stash.Import("c1", TestStash.Bytes(2));
        var c2 = await listed.Stash.Import("c2", TestStash.Bytes(3));
        var c3 = await listed.Stash.Import("c3", TestStash.Bytes(4));
        listed.Stash.Tag(c1.Id, "alpha");
        listed.Stash.Tag(c2.Id, "alpha");
        listed.Stash.Tag(c3.Id, "overflow-very-long-tag-name");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var drag = new OwnDrag([target]);
            var row = new ChipRow(listed.Listing, listed.Organising, () => drag);
            // Measure wide first so both chips are created, then arrange narrow enough that #overflow is clipped.
            row.Measure(new Size(600, 40));
            Dispatcher.UIThread.RunJobs();
            var alpha = Chip(row, "alpha");
            var overflow = Chip(row, "overflow-very-long-tag-name");
            alpha.Width = 80;
            overflow.Width = 220;
            var size = new Size(340, 40);
            row.Measure(size);
            row.Arrange(new Rect(size));
            Assert.IsTrue(alpha.IsHitTestVisible);
            Assert.IsGreaterThan(0, alpha.Bounds.Width);
            Assert.IsFalse(overflow.IsHitTestVisible, "overflow chip is clipped past the right edge");

            // Drop outside alpha's arranged bounds: must be ignored.
            var outOfBounds = RaiseDrop(alpha, new Point(alpha.Bounds.Width + 25, 10));
            Assert.AreEqual(DragDropEffects.None, outOfBounds);
            Assert.IsFalse(drag.TakenByChip);
            Assert.IsEmpty((await store.Item(target.Id)).Value!.Tags);

            // Drop on hidden overflow chip: must be ignored.
            var hiddenDrop = RaiseDrop(overflow, new Point(1, 1));
            Assert.AreEqual(DragDropEffects.None, hiddenDrop);
            Assert.IsFalse(drag.TakenByChip);
            Assert.IsEmpty((await store.Item(target.Id)).Value!.Tags);

            // Case-only rename #alpha -> #Alpha, tag target with #Alpha, then drop inside bounds:
            // notice must use the live spelling #Alpha, not stale closure #alpha.
            Assert.IsTrue((await store.RenameTag("alpha", "Alpha")).Succeeded);
            Assert.IsTrue((await store.AddTag([target], "Alpha")).Single().Succeeded);
            await listed.Listing.Refresh();
            Dispatcher.UIThread.RunJobs();

            await listed.WaitForOrganising(() =>
            {
                var inside = RaiseDrop(alpha, new Point(5, 5));
                Assert.AreEqual(DragDropEffects.Copy, inside);
            });
            Assert.IsTrue(drag.TakenByChip);
            Assert.AreEqual("1 item already tagged #Alpha", listed.Notices.Shown.Last().Text);
        }));
    }

    private static DragDropEffects RaiseDrop(Button chip, Point position)
    {
        using var data = new DataTransfer();
        var drop = new DragEventArgs(DragDrop.DropEvent, data, chip, position, KeyModifiers.None)
        {
            DragEffects = DragDropEffects.Copy,
        };
        chip.RaiseEvent(drop);
        return drop.DragEffects;
    }
}
