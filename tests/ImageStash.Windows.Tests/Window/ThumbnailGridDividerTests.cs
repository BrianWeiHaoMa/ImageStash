using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The divider where a search's matches from elsewhere begin, on the real window (G4, G7): drawn as a line across the
/// grid between the favorites' row and the rows from elsewhere, its words whole at the window's minimum width; a real
/// click on it focuses the grid and leaves the selection, with no menu and no drag; and Down from the favorites' row
/// crosses it to the tile below, revealed whole with its ring.
/// </summary>
public sealed partial class ThumbnailGridTests
{
    [TestMethod]
    public async Task TheDividerIsDrawnAcrossTheGridBetweenTheScopesRowAndTheRowsFromElsewhereAndReadsWholeAtTheMinimumWidth()
    {
        using var shown = await DividedPile(favorites: 2);
        TrayDesktop.Run(shown.Window.SummonPinned);
        await Eventually(() => TrayDesktop.Get(() => shown.Window.IsVisible && shown.Listing.Settled && shown.Grid.Divider is not null));
        TrayDesktop.Run(() =>
        {
            shown.Window.Width = WindowSize.Minimum.Width;
            shown.Window.UpdateLayout();
        });
        await Dispatcher.UIThread.InvokeAsync(shown.Window.UpdateLayout, DispatcherPriority.Background);

        var rendered = await RenderedWindow.Of(shown);
        TrayDesktop.Run(() =>
        {
            var line = shown.Grid.Divider!;
            var rows = shown.Grid.Rows;
            Assert.AreEqual(GridDivider.WordsFor(shown.Listing.ElsewhereCount), line.Words);
            Assert.IsTrue(rows[0].Tiles.All(tile => tile.Index < shown.Listing.ElsewhereStart), "the favorites' row above it");
            Assert.AreEqual(line.Bottom, rows[1].Y, "the rows from elsewhere under it");
            var words = ThumbnailGrid.DividerWords(line, null);
            Assert.IsLessThan(shown.Grid.Bounds.Width, words.Width, $"the words, {words.Width} wide, read whole in a grid {shown.Grid.Bounds.Width} wide at the window's minimum width (L2)");

            // The hairline after the words: somewhere along its row a pixel differs from the band's ground above it.
            var root = (Control)shown.Window.Content!;
            var middle = Math.Round(line.Y + line.Height / 2) + 0.5;
            var drawn = Enumerable.Range(0, 20).Any(step =>
            {
                var x = words.Width + 16 + step * (shown.Grid.Bounds.Width - words.Width - 20) / 20;
                var on = shown.Grid.TranslatePoint(new Point(x, middle), root)!.Value * rendered.Scaling;
                var above = shown.Grid.TranslatePoint(new Point(x, line.Y + 2), root)!.Value * rendered.Scaling;
                return rendered.At((int)on.X, (int)on.Y) != rendered.At((int)above.X, (int)above.Y);
            });
            Assert.IsTrue(drawn, "the divider's line is drawn across the grid after its words (G4)");
        });
    }

    [TestMethod]
    public async Task ARealClickOnTheDividerFocusesTheGridAndKeepsTheSelectionWithNoMenuOrDrag()
    {
        using var pointer = TestMouse.PutBackAfterwards();
        using var shown = await DividedPile(favorites: 2);
        var (menus, dragged) = (0, 0);
        TrayDesktop.Run(() =>
        {
            shown.Grid.ItemMenuRequested += _ => menus++;
            shown.Grid.DragStarted += _ => dragged++;
            shown.Window.SummonPinned();
        });
        await Eventually(() => TrayDesktop.Get(() => shown.Window.IsVisible && shown.Listing.Settled && shown.Grid.Divider is not null));
        var chosen = TrayDesktop.Get(() => shown.Listing.Items[1].Id);
        await Eventually(() => TrayDesktop.Get(() => shown.Window.InputHitTest(shown.Window.PointToClient(TileCentre(shown, chosen))) is ThumbnailGrid));
        var at = TrayDesktop.Get(() =>
        {
            var line = shown.Grid.Divider!;
            return shown.Grid.PointToScreen(new Point(shown.Grid.Bounds.Width / 2, line.Y + line.Height / 2));
        });
        TrayDesktop.Run(() =>
        {
            shown.Listing.Focus(chosen);
            shown.Search.Focus();
        });

        TestMouse.Click(at);
        await Eventually(() => TrayDesktop.Get(() => ReferenceEquals(shown.Focused, shown.Grid)));
        TestMouse.RightClick(at);
        TestMouse.Press(at);
        TestMouse.MoveTo(new PixelPoint(at.X + 10, at.Y));
        TestMouse.Release(new PixelPoint(at.X + 10, at.Y));
        await Task.Delay(300);

        TrayDesktop.Run(() =>
        {
            CollectionAssert.AreEqual(new[] { chosen }, shown.Listing.Selection.ToList(), "a click on the divider leaves the selection (G7)");
            Assert.IsNull(shown.OpenMenu, "no menu after a right-click on the divider");
            Assert.AreEqual((0, 0), (menus, dragged), "no item menu asked for, no drag started");
        });
    }

    [TestMethod]
    public async Task DownFromTheScopesRowCrossesTheDividerToTheTileBelowRevealedWithItsRingAndUpReturns()
    {
        using var pointer = TestMouse.PutBackAfterwards();
        TestMouse.MoveTo(TestMouse.Away);
        using var shown = await DividedPile(favorites: 2);
        TrayDesktop.Run(shown.Window.SummonPinned);
        await Eventually(() => TrayDesktop.Get(() => shown.Window.IsActive && shown.Listing.Settled && shown.Grid.Divider is not null));
        var (from, below) = TrayDesktop.Get(() =>
        {
            var rows = shown.Grid.Rows;
            var last = rows[0].Tiles[^1];
            return (last.Id, rows[1].Tiles.Single(tile => tile.X <= last.CentreX && last.CentreX < tile.X + tile.Width).Id);
        });

        TrayDesktop.Run(() =>
        {
            shown.Listing.Focus(from);
            Tap(shown.Search, Key.Tab);
            Tap(shown.Grid, Key.Down);
            Assert.AreEqual(below, shown.Listing.Focused, "Down reaches the tile nearest below, across the divider (G7)");
        });
        await TheFocusedTileShowsInViewWithItsRing(shown, "Down across the divider");

        TrayDesktop.Run(() =>
        {
            Tap(shown.Grid, Key.Up);
            Assert.AreEqual(from, shown.Listing.Focused, "Up returns across it");
            Tap(shown.Grid, Key.Down, KeyModifiers.Shift);
            var reached = shown.Listing.PlaceOf(below)!.Value;
            CollectionAssert.AreEqual(shown.Listing.Items.Skip(1).Take(reached).Select(item => item.Id).ToList(), shown.Listing.SelectedItems.Select(item => item.Id).ToList(),
                "Shift+Down selects every item between, across the divider (G7, G17)");
        });
    }

    /// <summary>
    /// <see cref="Pile"/> with <paramref name="favorites"/> of its "pile" pictures favorites, Favorites chosen and "pile"
    /// typed: the favorites first, then, under the divider, the rest of the pile.
    /// </summary>
    private static async Task<ShownWindow> DividedPile(int favorites)
    {
        var shown = await Pile();
        var chosen = TrayDesktop.Get(() => shown.Listing.Items.Where(item => item.Name != "first").Take(favorites).ToList());
        Assert.IsTrue((await TrayDesktop.Get(() => shown.Listing.Store!.SetFavorite(chosen, true))).All(outcome => outcome.Succeeded));
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.Favorites));
        await TrayDesktop.Get(() => shown.Listing.SetQuery("pile"));
        TrayDesktop.Run(() => Assert.AreEqual(favorites, shown.Listing.ElsewhereStart, "the favorites first, then the rest of the pile"));
        return shown;
    }
}
