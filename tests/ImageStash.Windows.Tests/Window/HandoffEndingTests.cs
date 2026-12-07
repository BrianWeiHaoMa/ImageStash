using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// How a copy and a drag-out end on the real window: a drop that landed hides the flyout as Enter's paste does, one that
/// did not leaves it up (G2); the flyout's first hide after a tray summon's copy, or after the landed drop, leaves the next
/// summon clean in the scope it was left on with no search and that scope's first item selected alone (G1).
/// </summary>
[TestClass]
public sealed class HandoffEndingTests
{
    [TestMethod]
    public async Task ADropThatLandedHidesTheFlyoutAndTheNextSummonKeepsItsScopeCleanWithItsFirstItemSelectedAlone()
    {
        var drags = new PresetDrags();
        using var shown = ShownWindow.Open(drags);
        var items = await shown.OpenStash(shown.Picture("my cat.png"), shown.Picture("my dog.png"), shown.Picture("bore.png"));
        var cat = items.Single(item => item.Name == "my cat");
        var bore = items.Single(item => item.Name == "bore");
        var drop = new TaskCompletionSource<Outcome<bool>>();
        drags.Pending = drop.Task;
        TrayDesktop.Run(() =>
        {
            shown.Window.Hide();
            shown.Window.SummonFromTray();
        });
        await TrayDesktop.Get(() => shown.Listing.Settle());
        TrayDesktop.Run(() => ShownWindow.Type(shown.Search, "my"));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.Items.Count == 2));
        await Task.Delay(300);
        TrayDesktop.Run(() =>
        {
            shown.Press(cat.Id);
            shown.MovePointer(cat.Id, 12, 3);
        });
        await Task.Delay(300);

        TrayDesktop.Run(() =>
        {
            Assert.IsTrue(shown.Window.DragInProgress, "the drag is in progress");
            Assert.IsTrue(shown.Window.IsActive, "ImageStash keeps focus through the drop");
            drop.SetResult(Outcome<bool>.Of(true));
        });
        // The use recorded, then the scope read cleanly for the next summon (G1, G10).
        await ShownWindow.Eventually(() => shown.Uses() == 1 && TrayDesktop.Get(() => !shown.Window.IsVisible && shown.Listing.Settled && shown.Listing.Scope == Scope.All && shown.Listing.Query == ""));
        TrayDesktop.Run(shown.Window.SummonFromTray);
        await TrayDesktop.Get(() => shown.Listing.Settle());

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual(Scope.All, shown.Listing.LitChip, "keeps its scope after a landed drag-out (G1)");
            Assert.AreEqual("", shown.Search.Text ?? "", "with no search");
            Assert.AreEqual(bore.Id, shown.Listing.Items[0].Id, "All's newest item first");
            CollectionAssert.AreEqual(new[] { bore.Id }, shown.Listing.Selection.ToList(), "and selected alone");
        });
    }

    [TestMethod]
    public async Task ADragThatLandedNowhereLeavesTheFlyoutUpAsItWas()
    {
        var drags = new PresetDrags { Ends = Outcome<bool>.Of(false) };
        using var shown = ShownWindow.Open(drags);
        var item = (await shown.OpenStash(shown.Picture("nowhere.png"))).Single();
        TrayDesktop.Run(() =>
        {
            shown.Window.Hide();
            shown.Window.SummonFromTray();
        });
        await TrayDesktop.Get(() => shown.Listing.Settle());
        await Task.Delay(300);
        TrayDesktop.Run(() =>
        {
            shown.Press(item.Id);
            shown.MovePointer(item.Id, 12, 3);
        });
        await Task.Delay(500);

        TrayDesktop.Run(() =>
        {
            Assert.IsFalse(shown.Window.DragInProgress, "the drag has ended");
            Assert.IsTrue(shown.Window.IsVisible, "nothing landed, so the flyout stays (G2)");
        });
        Assert.AreEqual(0L, shown.Uses());
    }

    [TestMethod]
    public async Task AfterATraySummonsCopyTheFlyoutsHideLeavesTheNextSummonCleanInItsScopeWithItsFirstItemSelectedAlone()
    {
        using var shown = ShownWindow.Open();
        var items = await shown.OpenStash(shown.Picture("my cat.png"), shown.Picture("my dog.png"), shown.Picture("bore.png"));
        var cat = items.Single(item => item.Name == "my cat");
        var bore = items.Single(item => item.Name == "bore");
        TrayDesktop.Run(() =>
        {
            shown.Window.Hide();
            shown.Window.SummonFromTray();
        });
        await TrayDesktop.Get(() => shown.Listing.Settle());
        TrayDesktop.Run(() => ShownWindow.Type(shown.Search, "my"));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.Items.Count == 2));

        TrayDesktop.Run(() =>
        {
            shown.Listing.Focus(cat.Id);
            // From the tray there is no paste target: Enter copies, and the flyout stays (G8).
            ShownWindow.Tap(shown.Search, Key.Enter);
        });
        await ShownWindow.Eventually(() => shown.Uses() == 1);
        TrayDesktop.Run(() =>
        {
            Assert.IsTrue(shown.Window.IsVisible, "a copy leaves the flyout up");
            Assert.AreEqual("my", shown.Search.Text, "its search kept until it hides (G1)");
            // The open shortcut hides the showing flyout (F5, G2).
            shown.Window.SummonFromShortcut(default, new SummonAnchor(null));
            Assert.IsFalse(shown.Window.IsVisible);
        });
        TrayDesktop.Run(shown.Window.SummonFromTray);
        await TrayDesktop.Get(() => shown.Listing.Settle());

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual(Scope.All, shown.Listing.LitChip, "keeps its scope after a copy's hide (G1)");
            Assert.AreEqual("", shown.Search.Text ?? "", "with no search");
            Assert.AreEqual(bore.Id, shown.Listing.Items[0].Id, "All's newest item first");
            CollectionAssert.AreEqual(new[] { bore.Id }, shown.Listing.Selection.ToList(), "and selected alone");
        });
    }
}
