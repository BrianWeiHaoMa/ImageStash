using System.Diagnostics;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>G6's justified rows at real aspect ratio from the store's facts, the 0.62–2.1 clamp with its crop, and the rows in view (G1, E4).</summary>
[TestClass]
public sealed class JustifiedRowsTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void AFullRowFillsTheWidthExactlyAndTheLastKeepsTheTargetHeight()
    {
        var items = new[] { (300, 200), (300, 200), (300, 200), (300, 200), (200, 200) }
            .Select((size, i) => TestItems.Sized(i + 1, size.Item1, size.Item2)).ToList();

        var rows = JustifiedRows.Layout(items, 600, 100, gap: 0);

        Assert.HasCount(2, rows);
        Assert.HasCount(4, rows[0].Tiles);
        Assert.AreEqual(600, rows[0].Tiles.Sum(t => t.Width), 1e-9);
        Assert.IsTrue(rows[0].Tiles.All(t => Math.Abs(t.Width - 150) < 1e-9 && t.Height == 100));
        var last = rows[1].Tiles.Single();
        Assert.AreEqual((5L, 100.0, 100.0, 100.0), (last.Id, last.Y, last.Width, last.Height));
    }

    [TestMethod]
    public void WithGapsAFullRowsTilesAndGapsSumToTheWidthAndKeepTheirRatios()
    {
        var items = TestItems.Many(40);

        var rows = JustifiedRows.Layout(items, 440, 96);

        foreach (var row in rows.Take(rows.Count - 1))
        {
            var last = row.Tiles[^1];
            Assert.AreEqual(440, last.X + last.Width, 1e-6);
            Assert.IsLessThanOrEqualTo(96 + 1e-9, row.Height);
            foreach (var tile in row.Tiles.Take(row.Tiles.Count - 1))
            {
                Assert.AreEqual(JustifiedRows.Ratio(items[tile.Index].Facts), tile.Width / tile.Height, 1e-9);
            }
        }

        Assert.AreEqual(96, rows[^1].Height);
        CollectionAssert.AreEqual(items.Select(i => i.Id).ToList(), rows.SelectMany(r => r.Tiles).Select(t => t.Id).ToList(), "tiles keep the listing's order");
        for (var r = 1; r < rows.Count; r++)
        {
            Assert.AreEqual(rows[r - 1].Y + rows[r - 1].Height + JustifiedRows.Gap, rows[r].Y, 1e-9);
        }
    }

    [TestMethod]
    public void RatiosOutsideTheRangeAreClampedAndTheirPicturesCroppedToTheTile()
    {
        Assert.AreEqual(2.1, JustifiedRows.Ratio(TestItems.Sized(1, 400, 100).Facts));
        Assert.AreEqual(0.62, JustifiedRows.Ratio(TestItems.Sized(2, 100, 400).Facts));
        Assert.AreEqual(1.5, JustifiedRows.Ratio(TestItems.Sized(3, 300, 200).Facts));

        var wide = JustifiedRows.Cover(400, 100, 210, 100);
        Assert.AreEqual((95.0, 0.0, 210.0, 100.0), (wide.X, wide.Y, wide.Width, wide.Height));
        var tall = JustifiedRows.Cover(100, 400, 62, 100);
        Assert.AreEqual(0, tall.X, 1e-9);
        Assert.AreEqual(100, tall.Width, 1e-9);
        Assert.AreEqual(100 / 0.62, tall.Height, 1e-9);
        Assert.AreEqual((400 - 100 / 0.62) / 2, tall.Y, 1e-9);
        var kept = JustifiedRows.Cover(300, 200, 150, 100);
        Assert.AreEqual((0.0, 0.0, 300.0, 200.0), (kept.X, kept.Y, kept.Width, kept.Height));
    }

    [TestMethod]
    public void TheRowsInViewAreThoseTheBandAndItsMarginTouch()
    {
        var rows = JustifiedRows.Layout(TestItems.Many(5000), 440, 96);

        var (first, last) = JustifiedRows.InView(rows, 0, 600, 600);
        var (scrolledFirst, scrolledLast) = JustifiedRows.InView(rows, 50_000, 600, 0);

        Assert.AreEqual(0, first);
        Assert.IsLessThanOrEqualTo(1200, rows[last].Y);
        Assert.IsGreaterThan(1200, rows[last + 1].Y);
        Assert.IsGreaterThanOrEqualTo(50_000, rows[scrolledFirst].Y + rows[scrolledFirst].Height);
        Assert.IsLessThan(50_000, rows[scrolledFirst - 1].Y + rows[scrolledFirst - 1].Height);
        Assert.IsLessThanOrEqualTo(50_600, rows[scrolledLast].Y);
        Assert.AreEqual((0, -1), JustifiedRows.InView([], 0, 600, 600));
    }

    [TestMethod]
    public void APageLandingBetweenRowsTakesTheRowInItsDirectionOfTravel()
    {
        var rows = JustifiedRows.Layout(TestItems.Many(40), 240, 96);
        var gap = rows[3].Y - JustifiedRows.Gap / 2;
        var firstCentre = rows[0].Y + rows[0].Height / 2;
        var laterCentre = rows[5].Y + rows[5].Height / 2;

        Assert.AreEqual(3, JustifiedRows.PageRow(rows, 0, 1, gap - firstCentre));
        Assert.AreEqual(2, JustifiedRows.PageRow(rows, 5, -1, laterCentre - gap));
    }

    [TestMethod]
    public void TheScopesLastRowKeepsItsTilesSizeAndTheFirstMatchFromElsewhereBeginsARowUnderTheDividerAtEverySize()
    {
        // Two matches in the scope, which do not fill a row, then five from elsewhere.
        var items = Enumerable.Range(1, 7).Select(i => TestItems.Sized(i, 300, 200)).ToList();
        foreach (var size in Enum.GetValues<ThumbnailSize>())
        {
            var rowHeight = JustifiedRows.RowHeight(size);
            var width = rowHeight * 1.5 * 3 + 2 * JustifiedRows.Gap + 1;

            var laid = JustifiedRows.LayoutWithDivider(items, 2, width, rowHeight);

            var divider = laid.Divider!;
            var scopes = laid.Rows[0];
            CollectionAssert.AreEqual(new[] { 0, 1 }, scopes.Tiles.Select(tile => tile.Index).ToList(), $"{size}: the scope's two matches alone in their row");
            Assert.IsTrue(scopes.Tiles.All(tile => tile.Height == rowHeight && Math.Abs(tile.Width - rowHeight * 1.5) < 1e-9),
                $"{size}: the scope's last row keeps the target height and its tiles' own widths, as a list's last row does (G6)");
            Assert.AreEqual(GridDivider.BandHeight, divider.Height, $"{size}: the divider's band is one height at every size");
            Assert.AreEqual(scopes.Y + scopes.Height + JustifiedRows.Gap, divider.Y, 1e-9, $"{size}: the divider lies under the scope's last row");
            var below = laid.Rows[1];
            Assert.AreEqual((2, 0.0, divider.Bottom), (below.Tiles[0].Index, below.Tiles[0].X, below.Y), $"{size}: the first match from elsewhere begins a row under the divider");
            Assert.AreEqual(width, below.Tiles.Sum(tile => tile.Width) + JustifiedRows.Gap * (below.Tiles.Count - 1), 1e-9, $"{size}: a full row below still fills the width");
            CollectionAssert.AreEqual(Enumerable.Range(0, 7).ToList(), laid.Rows.SelectMany(row => row.Tiles).Select(tile => tile.Index).ToList(), $"{size}: every item once, in the list's order");
            Assert.AreEqual(5, divider.Count);
        }
    }

    [TestMethod]
    public void TheDividerReadsTheNumberOfMatchesBelowItHeadsTheGridWhenTheScopeListsNoneAndIsAbsentWhenNoneLiesElsewhere()
    {
        var items = Enumerable.Range(1, 5).Select(i => TestItems.Sized(i, 300, 200)).ToList();

        Assert.AreEqual("Elsewhere in your stash · 3", JustifiedRows.LayoutWithDivider(items, 2, 440, 96).Divider!.Words);
        var headed = JustifiedRows.LayoutWithDivider(items, 0, 440, 96);
        Assert.AreEqual((0.0, 5), (headed.Divider!.Y, headed.Divider.Count), "the scope lists none: the divider heads the grid");
        Assert.AreEqual(headed.Divider.Bottom, headed.Rows[0].Y, "and every row lies under it");
        Assert.IsNull(JustifiedRows.LayoutWithDivider(items, 5, 440, 96).Divider, "every match is the scope's");
        Assert.IsNull(JustifiedRows.LayoutWithDivider(items, null, 440, 96).Divider, "one list");
        CollectionAssert.AreEqual(JustifiedRows.Layout(items, 440, 96).SelectMany(row => row.Tiles).ToList(),
            JustifiedRows.LayoutWithDivider(items, null, 440, 96).Rows.SelectMany(row => row.Tiles).ToList(), "one list is laid as before");
    }

    [TestMethod]
    public void FiveThousandItemsAreLaidOutWellWithinTheSecond()
    {
        var items = TestItems.Many(5000);

        var clock = Stopwatch.StartNew();
        var rows = JustifiedRows.Layout(items, 1200, JustifiedRows.RowHeight(ThumbnailSize.Small));
        clock.Stop();

        TestContext.WriteLine($"5,000 items laid out in {clock.Elapsed.TotalMilliseconds:F1} ms, {rows.Count} rows");
        Assert.AreEqual(5000, rows.Sum(r => r.Tiles.Count));
        Assert.IsLessThan(100, clock.Elapsed.TotalMilliseconds);
    }

    [TestMethod]
    public void TheFiveSizesHaveFiveRowHeightsTheThreeOfEarlierBuildsAsTheyWere()
    {
        var heights = Enum.GetValues<ThumbnailSize>().Select(JustifiedRows.RowHeight).ToList();

        Assert.HasCount(5, heights.Distinct());
        CollectionAssert.AreEqual(heights.Order().ToList(), heights);
        CollectionAssert.AreEqual(new[] { 64.0, 96.0, 136.0 }, heights.Take(3).ToList(), "Small, Medium and Large as before; the two after them larger (G6, G31)");
        Assert.AreEqual(ThumbnailSize.Medium, new Settings().ThumbnailSize, "Medium is the default");
    }

    [TestMethod]
    public void TheWidestPictureAloneInARowAtTheLargestSizeIsNoWiderThanAGridAsNarrowAsTheFlyoutsOrTheWindowsSmallest()
    {
        // The grid's margins take 10 on each side of the window's width.
        foreach (var width in new[] { WindowSize.FlyoutDefault.Width - 20, WindowSize.Minimum.Width - 20 })
        {
            var rows = JustifiedRows.Layout([TestItems.Sized(1, 2100, 1000)], width, JustifiedRows.RowHeight(ThumbnailSize.Huge));

            var tile = rows.Single().Tiles.Single();
            Assert.IsLessThanOrEqualTo(width + 1e-9, tile.X + tile.Width, $"a {JustifiedRows.WidestRatio} picture at the largest size in a grid {width} wide (G6: justified rows)");
            Assert.AreEqual(JustifiedRows.WidestRatio, tile.Width / tile.Height, 1e-9, "at its ratio");
        }
    }

    [TestMethod]
    public async Task ASizeStepLaysTheRowsOutAtItsHeightAsksForLargerThumbnailsAndIsRememberedAcrossARestart()
    {
        using var scratch = new ScratchFolder();
        var failures = new List<Failure>();
        var keeper = new SettingsKeeper(scratch.Path, Settings.Load(scratch.Path, TestStash.ShortRetry), TestStash.ShortRetry, TimeSpan.Zero, failures.Add);
        var items = TestItems.Many(30);
        void Step(int steps) => keeper.Change(s => s with { ThumbnailSize = JustifiedRows.Step(s.ThumbnailSize, steps) });

        Step(3);
        var huge = keeper.Current.ThumbnailSize;
        Step(1);
        var stillHuge = keeper.Current.ThumbnailSize;
        Step(-4);
        var small = keeper.Current.ThumbnailSize;
        Step(-1);
        await keeper.Flush();

        Assert.AreEqual((ThumbnailSize.Huge, ThumbnailSize.Huge, ThumbnailSize.Small), (huge, stillHuge, small), "five sizes, held at the ends");
        Assert.AreEqual(ThumbnailSize.Small, keeper.Current.ThumbnailSize);
        Assert.AreEqual(ThumbnailSize.Small, Settings.Load(scratch.Path, TestStash.ShortRetry).Settings.ThumbnailSize, "a restart opens at the last size");
        Assert.IsEmpty(failures);
        var heights = Enum.GetValues<ThumbnailSize>().Select(size => JustifiedRows.Layout(items, 440, JustifiedRows.RowHeight(size)).Max(row => row.Height)).ToList();
        CollectionAssert.AreEqual(heights.Order().ToList(), heights, "the rows are laid out taller at each larger size");
        Assert.HasCount(5, heights.Distinct());
        var bounds = Enum.GetValues<ThumbnailSize>().Select(size => Thumbnails<object>.Bound(items[0].Facts, JustifiedRows.RowHeight(size), 1.5)).ToList();
        CollectionAssert.AreEqual(bounds.Order().ToList(), bounds);
        Assert.HasCount(5, bounds.Distinct(), "each size asks for its thumbnails at its own bound");
    }
}
