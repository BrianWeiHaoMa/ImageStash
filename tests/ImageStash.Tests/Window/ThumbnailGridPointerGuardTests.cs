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
/// <see cref="ThumbnailGrid"/> double-click identity/replacement guards (G8, G10, G19, N3) and press-time selection
/// snapshots for drag-out and click-collapse (G9, G17).
/// </summary>
[TestClass]
public sealed class ThumbnailGridPointerGuardTests
{
    [TestMethod]
    public async Task DoubleClickRequiresMatchingTileIdAndStashGenerationForPlainAndCtrlClicks()
    {
        using var listed = await ListedStash.Open();
        using var replacement = new TestStash();
        await replacement.Open();
        var first = await listed.Stash.Import("first", MediaFixtures.DistinctPng(1));
        var second = await listed.Stash.Import("second", MediaFixtures.DistinctPng(2));
        await listed.Listing.ShowScope(Scope.All);

        var importedFirst = await replacement.Import("imported first", MediaFixtures.DistinctPng(3));
        Assert.AreEqual(first.Id, importedFirst.Id, "replacement stash reuses ID 1");

        ControlThread.Run(() =>
        {
            var grid = MakeGrid(listed.Listing, 400);
            var tileA = TileOf(grid, first.Id);
            var tileB = TileOf(grid, second.Id);
            var doubleClicks = 0;
            var previews = 0;
            grid.TileDoubleClicked += () => doubleClicks++;
            grid.TilePreviewRequested += () => previews++;

            // Plain click on A then rapid click (ClickCount=2) on B must not paste.
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            Press(grid, tileB.Bounds.Center, clickCount: 2, KeyModifiers.None);
            Assert.AreEqual(0, doubleClicks, "cross-tile double-click must not hand off (N3)");

            // Ctrl+click on A then rapid Ctrl+click (ClickCount=2) on B must not open preview.
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.Control);
            Press(grid, tileB.Bounds.Center, clickCount: 2, KeyModifiers.Control);
            Assert.AreEqual(0, previews, "cross-tile Ctrl+double-click must not open preview (G19)");

            // Positive control: two rapid plain clicks on A fire TileDoubleClicked; two Ctrl+clicks on A fire TilePreviewRequested.
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            Press(grid, tileA.Bounds.Center, clickCount: 2, KeyModifiers.None);
            Assert.AreEqual(1, doubleClicks, "same-tile plain double-click hands off (G8)");

            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.Control);
            Press(grid, tileA.Bounds.Center, clickCount: 2, KeyModifiers.Control);
            Assert.AreEqual(1, previews, "same-tile Ctrl+double-click opens preview (G19)");

            // Click 1 on ID 1 before stash replacement, then Click 2 on ID 1 after replacement must not double-click.
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            listed.Listing.StashReplaced();
            listed.Listing.StashOpened(replacement.Store!).GetAwaiter().GetResult();
            listed.Listing.ShowScope(Scope.All).GetAwaiter().GetResult();
            LayOut(grid, 400);
            var replacedTile = TileOf(grid, importedFirst.Id);

            Press(grid, replacedTile.Bounds.Center, clickCount: 2, KeyModifiers.None);
            Assert.AreEqual(1, doubleClicks, "same numeric ID across stash replacement must not double-click paste");

            // Same check for Ctrl+double-click across replacement.
            Press(grid, replacedTile.Bounds.Center, clickCount: 1, KeyModifiers.Control);
            listed.Listing.StashReplaced();
            Press(grid, replacedTile.Bounds.Center, clickCount: 2, KeyModifiers.Control);
            Assert.AreEqual(1, previews, "same numeric ID across stash replacement must not Ctrl+double-click preview");
        });
    }

    [TestMethod]
    public async Task DragAndClickCollapseUsePressTimeSelectionSnapshotAndCancelWhenSelectionChanges()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.Import("a", MediaFixtures.DistinctPng(10));
        var b = await listed.Stash.Import("b", MediaFixtures.DistinctPng(11));
        var c = await listed.Stash.Import("c", MediaFixtures.DistinctPng(12));
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() =>
        {
            var grid = MakeGrid(listed.Listing, 500);
            var tileA = TileOf(grid, a.Id);
            var drags = new List<GridDrag>();
            grid.DragStarted += drags.Add;

            // 1. Multi-select [A, B], press A, then async refresh replaces selection with [C]: drag must cancel (never drag C)
            // and must not arm a double-click paste on the next click.
            var doubleClicks = 0;
            grid.TileDoubleClicked += () => doubleClicks++;
            listed.Listing.Focus(a.Id);
            listed.Listing.Toggle(b.Id);
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            listed.Listing.Focus(c.Id);
            MoveLeftDown(grid, tileA.Bounds.Center + new Point(12, 0));
            Assert.IsEmpty(drags, "selection changed after press must cancel drag instead of dragging C (G9)");
            ReleaseLeft(grid, tileA.Bounds.Center);
            Press(grid, tileA.Bounds.Center, clickCount: 2, KeyModifiers.None);
            Assert.AreEqual(0, doubleClicks, "a canceled drag must not arm a double-click paste on the next click (N3)");

            // 2. Multi-select [A, B], press A, then selection becomes [C]: release must not collapse C back to A.
            listed.Listing.Focus(a.Id);
            listed.Listing.Toggle(b.Id);
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            listed.Listing.Focus(c.Id);
            ReleaseLeft(grid, tileA.Bounds.Center);
            CollectionAssert.AreEqual(new[] { c.Id }, listed.Listing.Selection.ToList(), "click-collapse must cancel when selection changed after press");

            // 3. Stash replacement between press and drag/release cancels both.
            listed.Listing.Focus(a.Id);
            listed.Listing.Toggle(b.Id);
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            listed.Listing.StashReplaced();
            MoveLeftDown(grid, tileA.Bounds.Center + new Point(12, 0));
            Assert.IsEmpty(drags, "stash replacement after press must cancel drag");

            // 4. Positive control: unchanged press-time selection drags [A, B] and unmodified release collapses to [A].
            listed.Listing.Focus(a.Id);
            listed.Listing.Toggle(b.Id);
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            MoveLeftDown(grid, tileA.Bounds.Center + new Point(12, 0));
            Assert.HasCount(1, drags, "unchanged selection starts drag");
            CollectionAssert.AreEquivalent(new[] { a.Id, b.Id }, drags[0].Items.Select(item => item.Id).ToList(), "drag carries press-time selection");

            listed.Listing.Focus(a.Id);
            listed.Listing.Toggle(b.Id);
            Press(grid, tileA.Bounds.Center, clickCount: 1, KeyModifiers.None);
            ReleaseLeft(grid, tileA.Bounds.Center);
            CollectionAssert.AreEqual(new[] { a.Id }, listed.Listing.Selection.ToList(), "release without drag collapses unchanged multi-selection to pressed tile");
        });
    }

    private static ThumbnailGrid MakeGrid(Listing listing, double width)
    {
        var thumbnails = new Thumbnails<Bitmap>(1, 0, TimeSpan.Zero, FrameBitmap.Of,
            action => Dispatcher.UIThread.Post(action), image => image.Dispose(), failure => Assert.Fail(failure.Sentence));
        var grid = new ThumbnailGrid(listing, thumbnails, () => ThumbnailSize.Medium);
        LayOut(grid, width);
        return grid;
    }

    private static void LayOut(ThumbnailGrid grid, double width)
    {
        grid.Measure(new Size(width, double.PositiveInfinity));
        grid.Arrange(new Rect(0, 0, width, grid.DesiredSize.Height));
    }

    private static GridTile TileOf(ThumbnailGrid grid, long id) =>
        grid.Rows.SelectMany(row => row.Tiles).Single(tile => tile.Id == id);

    private static void Press(ThumbnailGrid grid, Point at, int clickCount, KeyModifiers modifiers)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        grid.RaiseEvent(new PointerPressedEventArgs(grid, pointer, grid, at, 0, props, modifiers, clickCount));
    }

    private static void MoveLeftDown(ThumbnailGrid grid, Point at)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        grid.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grid, pointer, grid, at, 0, props, KeyModifiers.None));
    }

    private static void ReleaseLeft(ThumbnailGrid grid, Point at)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        grid.RaiseEvent(new PointerReleasedEventArgs(grid, pointer, grid, at, 0, props, KeyModifiers.None, MouseButton.Left));
    }
}
