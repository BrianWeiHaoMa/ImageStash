using Avalonia.Input;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using SkiaSharp;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The signed-in user's real clipboard once a Delete in the shown window has ended without Undo (G26, G18), read as an
/// app that takes files first and as one that takes the picture first would read it: nothing of an item that is gone,
/// though another picture has come under its name since; the one item left of two copied; and another program's copy,
/// made after ImageStash's, still there.
/// </summary>
[TestClass]
public sealed class DeletedItemClipboardTests
{
    private static readonly SKColor First = new(200, 40, 40);
    private static readonly SKColor Second = new(40, 40, 200);

    [TestMethod]
    public async Task APictureTakingADeletedOnesNameIsNeverPastedInItsPlace()
    {
        using var desk = new Desk();
        var shown = desk.Shown;
        var gone = (await shown.OpenStash(Flat(shown, "reaction.png", First))).Single();
        await Copy(shown, gone);
        Assert.AreEqual(First, Colour(TestClipboard.Read()), "the copy is the first picture");

        await DeleteAndLetTheNoticeEnd(desk, gone);
        var later = (await TrayDesktop.Get(() => shown.Import.Drop(new([new("reaction.png", Flat(shown, "reaction.png", Second), null, false)], false, false, [])))).Single().Item!;

        Assert.AreEqual(gone.FilePath, later.FilePath, "the second picture is at the very path the copy named");
        var read = TestClipboard.Read();
        Assert.IsEmpty(read.Files, "a file-first read gives nothing, never the second picture");
        Assert.IsNull(read.Png, "and so does a picture-first read");
        Assert.IsNull(read.DibV5);
    }

    [TestMethod]
    public async Task OfTwoCopiedTheOneLeftIsReadBothWays()
    {
        using var desk = new Desk();
        var shown = desk.Shown;
        var items = await shown.OpenStash(Flat(shown, "gone.png", First), Flat(shown, "left.png", Second));
        var (gone, left) = (items.Single(item => item.Name == "gone"), items.Single(item => item.Name == "left"));
        await Copy(shown, left);
        var alone = TestClipboard.Read();
        await Copy(shown, gone, left);
        Assert.HasCount(2, TestClipboard.Read().Files);

        await DeleteAndLetTheNoticeEnd(desk, gone);

        var read = TestClipboard.Read();
        CollectionAssert.AreEqual(new[] { left.FilePath }, read.Files.ToList());
        Assert.AreEqual(Second, Colour(read), "one still left carries its picture (G8)");
        CollectionAssert.AreEqual(alone.DibV5, read.DibV5, "and its bitmap, as a copy of it alone puts them there");
        Assert.AreEqual(2, shown.Uses(), "the copies' uses of the one left; the other's went with its row, and none is recorded since (G10)");
    }

    [TestMethod]
    public async Task AnotherProgramsCopyMadeSinceIsStillThere()
    {
        using var desk = new Desk();
        var shown = desk.Shown;
        var gone = (await shown.OpenStash(Flat(shown, "gone.png", First))).Single();
        await Copy(shown, gone);
        TestClipboard.SetClipboard("elsewhere");

        await DeleteAndLetTheNoticeEnd(desk, gone);

        Assert.AreEqual("elsewhere", TestClipboard.Text());
    }

    private static string Flat(ShownWindow shown, string name, SKColor colour) => shown.Picture(name, 8, 6, (_, _) => colour);

    private static SKColor Colour(ClipboardRead read)
    {
        using var picture = SKBitmap.Decode(read.Png!);
        return picture.GetPixel(4, 3);
    }

    /// <summary><c>Ctrl+C</c> in the grid with <paramref name="items"/> selected, its uses recorded.</summary>
    private static async Task Copy(ShownWindow shown, params StashItem[] items)
    {
        var uses = shown.Uses();
        TrayDesktop.Run(() =>
        {
            shown.Listing.Select(items.Select(item => item.Id).ToList(), items[0].Id);
            shown.Grid.Focus();
            ShownWindow.Tap(shown.Grid, Key.C, KeyModifiers.Control);
        });
        await ShownWindow.Eventually(() => shown.Uses() == uses + items.Length && TrayDesktop.Get(() => shown.Handoff.Busy is null));
    }

    /// <summary>Del in the grid on <paramref name="item"/>, then the notice's whole time run out, and what its end started answered.</summary>
    private static async Task DeleteAndLetTheNoticeEnd(Desk desk, StashItem item)
    {
        var shown = desk.Shown;
        TrayDesktop.Run(() =>
        {
            shown.Listing.Select([item.Id], item.Id);
            shown.Grid.Focus();
            ShownWindow.Tap(shown.Grid, Key.Delete);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Notices.Shown.Any(notice => notice.Text.StartsWith("Deleted ", StringComparison.Ordinal))));
        TrayDesktop.Run(() =>
        {
            desk.Clock.Advance(Notices.LastingAtMost);
            shown.Notices.Sweep();
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.Notices.Finishing && shown.Handoff.Busy is null));
        TrayDesktop.Run(() => Assert.IsFalse(shown.Notices.Shown.Any(notice => notice.NamesAProblem), shown.Said()));
        Assert.IsFalse(File.Exists(item.FilePath));
    }

    /// <summary>The shown window on a clock the check moves, leaving nothing of the check's on the clipboard or in the Recycle Bin.</summary>
    private sealed class Desk : IDisposable
    {
        public Desk() => Shown = ShownWindow.Open(noticeClock: Clock);

        public StoppedClock Clock { get; } = new();

        public ShownWindow Shown { get; }

        public void Dispose()
        {
            var folder = Path.GetDirectoryName(Shown.SettingsPath)!;
            try
            {
                Shown.Dispose();
            }
            finally
            {
                foreach (var entry in RecycleBinEntries.Within(folder))
                {
                    File.Delete(entry.Recycled);
                    File.Delete(entry.Record);
                }

                TestClipboard.Empty();
            }
        }
    }
}
