using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The divider where a search's matches from elsewhere begin (G4), from the listing the window's own search leaves, laid
/// as the grid lays it (<see cref="JustifiedRows.Of"/>): it reads their number, and shows only while a search starts in
/// a scope that lists some and the rest lie elsewhere; the keys, a range, a <c>Shift</c>-click and <c>Ctrl+A</c> cross it
/// as if it were not there, from the grid and the search box (G7, G17), and so do the preview's steps (G19); it is no
/// item to the pointer (G7, G8); and the grid's extent and a key's reveal count its band (G7, G16).
/// </summary>
[TestClass]
public sealed class ThumbnailGridDividerTests
{
    private const double Width = 440;

    [TestMethod]
    public async Task TheDividerReadsHowManyMatchesLieElsewhereAndOneFewerOnceOneOfThemIsDeleted()
    {
        using var listed = await ListedStash.Open();
        var (favorites, others) = await Searched(listed, favorites: 2, others: 3);

        var laid = Laid(listed);

        Assert.AreEqual("Elsewhere in your stash · 3", laid.Divider!.Words, "the matches from elsewhere, not the stash or every match");
        CollectionAssert.AreEquivalent(favorites.Select(item => item.Id).ToList(),
            laid.Rows.SelectMany(row => row.Tiles).Where(tile => tile.Y < laid.Divider.Y).Select(tile => tile.Id).ToList(), "the favorites above it");
        CollectionAssert.AreEquivalent(others.Select(item => item.Id).ToList(),
            laid.Rows.SelectMany(row => row.Tiles).Where(tile => tile.Y >= laid.Divider.Bottom).Select(tile => tile.Id).ToList(), "the others below it");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var grid = Grid(listed.Listing);
            Assert.AreEqual("Elsewhere in your stash · 3", grid.Divider!.Words, "the grid lays what the listing's rows hold");

            Assert.IsTrue((await listed.Deletion.Delete([others[0]])).Succeeded);
            await listed.Listing.Settle();
            Dispatcher.UIThread.RunJobs();
            grid.Measure(new Size(Width, double.PositiveInfinity));

            Assert.AreEqual("Elsewhere in your stash · 2", grid.Divider!.Words, "at the next listing, on the grid itself");
        }));
        Assert.AreEqual("Elsewhere in your stash · 2", Laid(listed).Divider!.Words);
    }

    [TestMethod]
    public async Task TheDividerShowsOnlyWhileASearchStartsInAScopeAndHeadsTheGridWhenTheScopeListsNoMatch()
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 3);
        Assert.IsNotNull(Laid(listed).Divider, "a search in Favorites, matches on both sides");

        await listed.Listing.SetQuery("fav");
        Assert.IsNull(Laid(listed).Divider, "every match is the scope's");

        await listed.Listing.SetQuery("plain");
        var headed = Laid(listed);
        Assert.AreEqual((0.0, 3), (headed.Divider!.Y, headed.Divider.Count), "Favorites lists none: the divider heads the grid");
        Assert.AreEqual(headed.Divider.Bottom, headed.Rows[0].Y, "what is listed lies under it");

        await listed.Listing.SetQuery("");
        Assert.IsNull(Laid(listed).Divider, "the search cleared");

        await listed.Listing.SetQuery("cat");
        Assert.IsNotNull(Laid(listed).Divider);
        await listed.Press(Key.D4, KeyModifiers.Control, KeyPlace.SearchBox);
        Assert.AreEqual((Scope.All, "cat"), (listed.Listing.Scope, listed.Listing.Query), "All's key keeps the search");
        Assert.IsNull(Laid(listed).Divider, "in All, one list");

        await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox);
        Assert.IsNotNull(Laid(listed).Divider, "back in Favorites");
        listed.Settings.Change(settings => settings with { SearchLooksIn = SearchLooksIn.WholeStash });
        await listed.Listing.SetQuery("cat ");
        Assert.IsNull(Laid(listed).Divider, "a search looking in the whole stash is one list");
    }

    [TestMethod]
    [DataRow(KeyPlace.Grid)]
    [DataRow(KeyPlace.SearchBox)]
    public async Task DownFromTheScopesLastRowReachesTheTileBelowTheDividerAndUpReturns(KeyPlace place)
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 6);
        listed.GridViewport = (Width, 600);
        var items = listed.Listing.Items;
        var rows = Laid(listed).Rows;
        var from = rows[0].Tiles[^1];
        var below = rows[1].Tiles.Single(tile => tile.X <= from.CentreX && from.CentreX < tile.X + tile.Width);
        Assert.AreEqual(listed.Listing.ElsewhereStart, rows[1].Tiles[0].Index, "the row under the scope's is the first from elsewhere");

        listed.Listing.Focus(from.Id);
        await listed.Press(Key.Down, KeyModifiers.None, place);
        Assert.AreEqual(below.Id, listed.Listing.Focused, "Down reaches the tile nearest below, past the divider");
        CollectionAssert.AreEqual(new[] { below.Id }, listed.Listing.Selection.ToList());

        await listed.Press(Key.Up, KeyModifiers.None, place);
        Assert.AreEqual(from.Id, listed.Listing.Focused, "Up returns across it");

        if (place == KeyPlace.Grid)
        {
            listed.Listing.Focus(items[0].Id);
            await listed.Press(Key.PageDown, KeyModifiers.None, place);
            Assert.IsGreaterThanOrEqualTo(listed.Listing.ElsewhereStart!.Value, listed.Listing.PlaceOf(listed.Listing.Focused!.Value)!.Value, "Page Down passes it");
            await listed.Press(Key.Home, KeyModifiers.None, place);
            Assert.AreEqual(items[0].Id, listed.Listing.Focused, "Home passes it");
            await listed.Press(Key.End, KeyModifiers.None, place);
            Assert.AreEqual(items[^1].Id, listed.Listing.Focused, "End passes it");
        }
    }

    [TestMethod]
    [DataRow(KeyPlace.Grid)]
    [DataRow(KeyPlace.SearchBox)]
    public async Task ARangeAShiftClickAndCtrlAReachAcrossTheDividerEveryItemBetweenInTheListsOrder(KeyPlace place)
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 6);
        listed.GridViewport = (Width, 600);
        var items = listed.Listing.Items.Select(item => item.Id).ToList();
        listed.Listing.Focus(items[1]);

        await listed.Press(Key.Down, KeyModifiers.Shift, place);

        var reached = listed.Listing.PlaceOf(listed.Listing.Focused!.Value)!.Value;
        Assert.IsGreaterThanOrEqualTo(listed.Listing.ElsewhereStart!.Value, reached, "Shift+Down reaches a tile below the divider");
        CollectionAssert.AreEqual(items.Skip(1).Take(reached).ToList(), listed.Listing.SelectedItems.Select(item => item.Id).ToList(),
            "from the scope's last match through the reached tile, every item between, none short");

        listed.Listing.Focus(items[0]);
        listed.Listing.ExtendTo(items[^1]);
        CollectionAssert.AreEqual(items, listed.Listing.SelectedItems.Select(item => item.Id).ToList(), "a Shift-click across it");

        listed.Listing.Focus(items[0]);
        listed.Listing.SelectAll();
        Assert.HasCount(8, listed.Listing.Selection, "Ctrl+A selects every match, both sides");
    }

    [TestMethod]
    public async Task ThePreviewStepsFromTheScopesLastMatchToTheFirstFromElsewhere()
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 3);
        var items = listed.Listing.Items;
        listed.PreviewOpen = true;
        listed.PreviewItem = items[1];

        await listed.Press(Key.Right, KeyModifiers.None, KeyPlace.Preview);
        Assert.AreEqual(items[2].Id, listed.PreviewItem!.Id, "the step after the scope's last is the first from elsewhere (G19)");

        await listed.Press(Key.Left, KeyModifiers.None, KeyPlace.Preview);
        Assert.AreEqual(items[1].Id, listed.PreviewItem!.Id);
    }

    [TestMethod]
    public async Task APointOnTheDividerFindsNoTileForAPressAMenuOrAHover()
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 3);
        ControlThread.Run(() =>
        {
            var grid = Grid(listed.Listing);
            var line = grid.Divider!;
            var view = new Rect(0, 0, Width, 600);
            foreach (var y in new[] { line.Y + 0.5, line.Y + line.Height / 2, line.Bottom - 0.5 })
            {
                foreach (var x in new[] { 1.0, Width / 2, Width - 1 })
                {
                    var onLine = new Point(x, y);
                    Assert.IsNull(grid.TileAt(onLine), $"a press or a right-click at {onLine} finds no tile, as on blank space (G7, G8)");
                    Assert.IsNull(grid.HoverAt(onLine, view), $"no tile is hovered at {onLine}");
                }
            }

            var above = grid.Rows[0].Tiles[0];
            var below = grid.Rows[1].Tiles[0];
            Assert.AreEqual(above.Id, grid.TileAt(above.Bounds.Center)?.Id, "the tiles on either side are found");
            Assert.AreEqual(below.Id, grid.TileAt(below.Bounds.Center)?.Id);
        });
    }

    [TestMethod]
    public async Task TheGridsExtentCountsTheBandOnceAndAKeyRevealsTheFirstTileBelowItWithTheDivider()
    {
        using var listed = await ListedStash.Open();
        await Searched(listed, favorites: 2, others: 6);
        ControlThread.Run(() =>
        {
            var grid = Grid(listed.Listing);
            var line = grid.Divider!;
            var start = listed.Listing.ElsewhereStart!.Value;
            var belowAlone = JustifiedRows.Layout(listed.Listing.Items.Skip(start).ToList(), Width, JustifiedRows.RowHeight(ThumbnailSize.Medium));
            // Avalonia rounds a control's desired size to whole pixels.
            Assert.AreEqual(line.Bottom + belowAlone[^1].Y + belowAlone[^1].Height, grid.DesiredSize.Height, 1,
                "the grid is as tall as the rows above, the band once, and the rows below");
            grid.RoomBelow = 40;
            grid.Measure(new Size(Width, double.PositiveInfinity));
            Assert.AreEqual(grid.Rows[^1].Y + grid.Rows[^1].Height + 40, grid.DesiredSize.Height, 1, "the room under the notices follows the last row");

            grid.Arrange(new Rect(0, 0, Width, 300));
            Rect? requested = null;
            grid.AddHandler(Control.RequestBringIntoViewEvent, (_, args) => requested = args.TargetRect);
            listed.Listing.Focus(grid.Rows[0].Tiles[^1].Id);
            listed.Listing.MoveFocus(Direction.Down, grid.Rows);
            grid.BringFocusedIntoView();

            var reached = grid.Rows[1].Tiles.Single(tile => tile.Id == listed.Listing.Focused);
            var clear = reached.Bounds.Inflate(JustifiedRows.Gap);
            Assert.AreEqual(new Rect(clear.X, line.Y, clear.Width, clear.Bottom + 40 - line.Y), requested,
                "the tile whole, clear of the notices' room, with the divider heading its row");

            listed.Listing.MoveFocus(Direction.Last, grid.Rows);
            grid.BringFocusedIntoView();
            var last = grid.Rows[^1].Tiles.Single(tile => tile.Id == listed.Listing.Focused).Bounds.Inflate(JustifiedRows.Gap);
            Assert.AreEqual(last.WithHeight(last.Height + 40), requested, "End shows the last row clear of the room");

            // A click on a tile under the divider asks for the tile alone: scrolling the divider in between the two presses
            // of a double-click would move the second off the tile (G8, G19).
            var clicked = grid.Rows[1].Tiles[0];
            listed.Listing.Focus(clicked.Id);
            Dispatcher.UIThread.RunJobs();
            grid.BringFocusedIntoView();
            Assert.AreEqual(clicked.Bounds.Inflate(JustifiedRows.Gap), requested, "a focus moved by the pointer is revealed as before, without the divider");
        });
    }

    [TestMethod]
    public async Task ASearchTheScopeListsNoneOfRevealsItsFirstMatchWithTheDividerHeadingTheGridAndAClickTheTileAlone()
    {
        using var listed = await ListedStash.Open();
        for (var index = 0; index < 12; index++)
        {
            await listed.Stash.Import($"cat plain {index}");
        }

        var favorites = new List<StashItem>();
        for (var index = 0; index < 12; index++)
        {
            favorites.Add(await listed.Stash.Import($"fav {index}"));
        }

        await listed.Stash.Store!.SetFavorite(favorites, true);
        await listed.Listing.ShowScope(Scope.Favorites);
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var grid = Grid(listed.Listing);
            grid.Arrange(new Rect(0, 0, Width, 300));
            Rect? requested = null;
            grid.AddHandler(Control.RequestBringIntoViewEvent, (_, args) => requested = args.TargetRect);

            // A word only pictures outside Favorites carry. A scroller asked for the tile alone scrolls to the tile's top
            // when the grid was scrolled down, leaving the divider above the view. The grid's own posted reveal is what
            // answers, once the new rows are laid out.
            async Task Typed(string query)
            {
                requested = null;
                await listed.Listing.SetQuery(query);
                await listed.Listing.Settle();
                grid.Measure(new Size(Width, double.PositiveInfinity));
                grid.Arrange(new Rect(0, 0, Width, 300));
                Dispatcher.UIThread.RunJobs();
            }

            await Typed("cat");
            var line = grid.Divider!;
            Assert.AreEqual(0.0, line.Y, "the divider heads the grid");
            Assert.AreEqual(listed.Listing.Items[0].Id, listed.Listing.Focused, "the first match is selected");
            var first = grid.Rows[0].Tiles[0].Bounds.Inflate(JustifiedRows.Gap);
            var headed = new Rect(first.X, line.Y, first.Width, first.Bottom - line.Y);
            Assert.AreEqual(headed, requested, "the search's own reveal brings the divider heading the grid with its first match");

            var firstMatch = listed.Listing.Focused;
            await Typed("cat plain");
            Assert.AreEqual(firstMatch, listed.Listing.Focused, "the narrowed search keeps its first match");
            Assert.AreEqual(headed, requested, "a narrowed search that keeps its first match reveals it with the divider too");

            requested = null;
            var clicked = grid.Rows[0].Tiles[1];
            listed.Listing.Focus(clicked.Id);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(clicked.Bounds.Inflate(JustifiedRows.Gap), requested, "a click's reveal in the same row is the tile alone");

            requested = null;
            await listed.Listing.Refresh();
            await listed.Listing.Settle();
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(clicked.Id, listed.Listing.Focused, "a refresh keeps the selection");
            Assert.IsNull(requested, "a refresh keeping the selection leaves the grid where it was");
        }));
    }

    /// <summary>Favorites chosen and "cat" typed: <paramref name="favorites"/> favorites match, and <paramref name="others"/> pictures elsewhere.</summary>
    private static async Task<(List<StashItem> Favorites, List<StashItem> Others)> Searched(ListedStash listed, int favorites, int others)
    {
        var stash = listed.Stash;
        var rest = new List<StashItem>();
        for (var index = 0; index < others; index++)
        {
            rest.Add(await stash.Import($"cat plain {index}"));
        }

        var chosen = new List<StashItem>();
        for (var index = 0; index < favorites; index++)
        {
            chosen.Add(await stash.Import($"cat fav {index}"));
        }

        await stash.Import("dog");
        await stash.Store!.SetFavorite(chosen, true);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("cat");
        Assert.AreEqual(favorites, listed.Listing.ElsewhereStart, "the favorites first, then the others");
        return (chosen, rest);
    }

    private static GridLayout Laid(ListedStash listed) => JustifiedRows.Of(listed.Listing, Width, JustifiedRows.RowHeight(ThumbnailSize.Medium));

    /// <summary>The window's grid over the listing, measured as its scroller measures it; nothing decoded.</summary>
    private static ThumbnailGrid Grid(Listing listing)
    {
        var thumbnails = new Thumbnails<Bitmap>(1, 0, TimeSpan.Zero, FrameBitmap.Of,
            action => Dispatcher.UIThread.Post(action), image => image.Dispose(), failure => Assert.Fail(failure.Sentence));
        var grid = new ThumbnailGrid(listing, thumbnails, () => ThumbnailSize.Medium);
        grid.Measure(new Size(Width, double.PositiveInfinity));
        return grid;
    }
}
