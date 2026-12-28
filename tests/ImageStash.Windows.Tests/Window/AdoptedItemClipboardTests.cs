using Avalonia.Controls;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using SkiaSharp;
using static ImageStash.Windows.Tests.Support.ShownCopies;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The signed-in user's real clipboard once another program has rewritten a copied picture's Open with… copy in another
/// format (G26, G27), read as an app that takes files first and as one that takes the picture first would read it: both
/// give the adopted picture, and after its notification's Undo both give the one it replaced; another program's copy, made
/// after ImageStash's, is still there. The Open-with dialog is the check's own, closing at once.
/// </summary>
[TestClass]
public sealed class AdoptedItemClipboardTests
{
    private static readonly SKColor First = new(200, 40, 40);
    private static readonly SKColor Second = new(40, 40, 200);

    [TestMethod]
    public Task BothKindsOfPasteGetTheAdoptedPictureAndAfterItsUndoTheOneItReplaced() => WithACopy(async (shown, copied) =>
    {
        var before = TestClipboard.Read();
        Assert.AreEqual(First, Colour(before), "the copy is the first picture");
        var (rewrite, colour) = AsJpeg(Second);

        var said = await Replaced(shown, copied, rewrite);

        var adopted = TrayDesktop.Get(() => shown.Listing.Items.Single());
        Assert.AreEqual(".jpg", Path.GetExtension(adopted.FilePath), "the item's file is at another path");
        var read = TestClipboard.Read();
        CollectionAssert.AreEqual(new[] { adopted.FilePath }, read.Files.ToList());
        CollectionAssert.AreEqual(rewrite, File.ReadAllBytes(read.Files.Single()), "a file-first read gives the adopted picture");
        Assert.AreEqual(colour, Colour(read), "and so does a picture-first read");
        var pixel = read.DibV5!.AsSpan(BitConverter.ToInt32(read.DibV5!), 4);
        Assert.AreEqual(colour, new SKColor(pixel[2], pixel[1], pixel[0], pixel[3]), "in either form");
        var uses = shown.Uses();

        await TrayDesktop.Get(() => shown.Notifications.Undo(said));

        read = TestClipboard.Read();
        CollectionAssert.AreEqual(new[] { copied.FilePath }, read.Files.ToList());
        Assert.IsTrue(File.Exists(copied.FilePath), "the previous picture is back at its path");
        CollectionAssert.AreEqual(before.Png, read.Png);
        CollectionAssert.AreEqual(before.DibV5, read.DibV5);
        Assert.AreEqual(uses, shown.Uses(), "no use is recorded (G10)");
        TrayDesktop.Run(() => Assert.IsEmpty(shown.Notifications.Shown));
    });

    [TestMethod]
    public Task AnotherProgramsCopyMadeSinceIsStillThere() => WithACopy(async (shown, copied) =>
    {
        TestClipboard.SetClipboard("elsewhere");

        var said = await Replaced(shown, copied, AsJpeg(Second).Bytes);
        Assert.AreEqual("elsewhere", TestClipboard.Text());
        await TrayDesktop.Get(() => shown.Notifications.Undo(said));

        Assert.AreEqual("elsewhere", TestClipboard.Text());
    });

    /// <summary>Open with… chosen on <paramref name="item"/> and its copy rewritten as a program saving it would: the notification saying so, once the clipboard has followed.</summary>
    private static async Task<Notice> Replaced(ShownWindow shown, StashItem item, byte[] rewrite)
    {
        var opened = await TrayDesktop.Get(() => shown.OpenWith.Begin(TopLevel.GetTopLevel(shown.Grid)!, item, _ => { }));
        Assert.IsTrue(opened.Succeeded, opened.Failure?.Sentence);
        var copy = shown.Listing.Store!.OpenWithSessions().GetAwaiter().GetResult().Value!.Sessions.Single().CopyPath;
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.OpenWith.Running));
        File.WriteAllBytes(copy, rewrite);
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Notifications.Shown.Count > 0 && !shown.OpenWith.Running));
        return TrayDesktop.Get(() =>
        {
            var said = shown.Notifications.Shown.Single();
            Assert.AreEqual($"Replaced “{item.Name}” with the picture another program saved.", said.Text);
            return said;
        });
    }

    /// <summary>A flat JPEG of <paramref name="colour"/>, and the colour it decodes to.</summary>
    private static (byte[] Bytes, SKColor Colour) AsJpeg(SKColor colour)
    {
        using var picture = new SKBitmap(8, 6);
        picture.Erase(colour);
        using var encoded = picture.Encode(SKEncodedImageFormat.Jpeg, 100);
        var bytes = encoded.ToArray();
        using var decoded = SKBitmap.Decode(bytes);
        return (bytes, decoded.GetPixel(4, 3));
    }

    /// <summary>Runs <paramref name="check"/> over a shown stash of one picture, copied, leaving nothing of the check's on the clipboard or in the Recycle Bin.</summary>
    private static async Task WithACopy(Func<ShownWindow, StashItem, Task> check)
    {
        using var shown = ShownWindow.Open(dialogs: new PresetDialogs { OpenWithAnswer = () => Task.FromResult(Outcome.Done) });
        try
        {
            var item = (await shown.OpenStash(Flat(shown, "reaction.png", First))).Single();
            await Copy(shown, item);
            await check(shown, item);
        }
        finally
        {
            // A check that failed with the notification up takes it down without its expiry, which would recycle the previous picture.
            TrayDesktop.Run(() => shown.Notifications.Shown.ToList().ForEach(shown.Notifications.Dismiss));
            foreach (var entry in RecycleBinEntries.Within(Path.GetDirectoryName(shown.SettingsPath)!))
            {
                File.Delete(entry.Recycled);
                File.Delete(entry.Record);
            }

            TestClipboard.Empty();
        }
    }
}
