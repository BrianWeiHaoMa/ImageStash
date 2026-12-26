using Avalonia.Input;
using ImageStash.Layers;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using SkiaSharp;

namespace ImageStash.Windows.Tests.Editor;

/// <summary>
/// The clipboard after a Save, end to end on the real desktop and the signed-in user's real clipboard (G26, G10, How
/// G26 holds): ImageStash's own copy of the item replaced by the finished picture as saved, its PNG and its bitmap, with
/// no use recorded; text another program put there since, or a copy of another item since, left as it is.
/// </summary>
[TestClass]
public sealed class EditingClipboardRefreshTests
{
    [TestMethod]
    public async Task SaveReplacesImageStashsOwnCopyOfTheItemWithTheFinishedPictureAndRecordsNoUse()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var item = (await shown.OpenStash(Grey(shown, "grey.png"))).Single();
        await Copy(shown, item);
        var copied = TestClipboard.Read();
        Assert.AreEqual((byte)200, Centre(copied.Png!).Red, "the copy is the grey original");

        await SaveABlackBox(shown, editor, item);

        var read = TestClipboard.Read();
        var saved = TrayDesktop.Get(() => shown.Listing.Items.Single());
        CollectionAssert.AreEqual(new[] { saved.FilePath }, read.Files.ToList(), "the finished picture's file (G8)");
        Assert.AreEqual(1, saved.RenderedRevision);
        Assert.AreEqual(SKColors.Black, Centre(read.Png!), "G26: the PNG is the saved picture, black inside the hide");
        Assert.AreEqual(new SKColor(200, 200, 200), Corner(read.Png!), "and grey outside it");
        Assert.IsNotNull(read.DibV5, "with its bitmap, as a copy puts it there");
        Assert.AreEqual(1, shown.Uses(), "G10: the copy's use alone; the refresh records none");
    }

    [TestMethod]
    public async Task TextAnotherProgramPutThereSinceStandsAfterTheSave()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var item = (await shown.OpenStash(Grey(shown, "grey.png"))).Single();
        await Copy(shown, item);
        TestClipboard.PutText("elsewhere");

        await SaveABlackBox(shown, editor, item);

        Assert.AreEqual("elsewhere", TestClipboard.Text(), "G26: only what nothing has changed since ImageStash put it there is replaced");
        Assert.IsEmpty(TestClipboard.Read().Files);
    }

    [TestMethod]
    public async Task ACopyOfAnotherItemSinceStandsAfterTheSave()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var items = await shown.OpenStash(Grey(shown, "grey.png"), shown.Fixture("transparent.png", "other.png"));
        var (grey, other) = (items.Single(item => item.Name == "grey"), items.Single(item => item.Name == "other"));
        await Copy(shown, grey);
        await Copy(shown, other);
        var before = TestClipboard.Read();

        await SaveABlackBox(shown, editor, grey);

        var after = TestClipboard.Read();
        CollectionAssert.AreEqual(new[] { other.FilePath }, after.Files.ToList(), "the other item's copy stands");
        CollectionAssert.AreEqual(before.Png, after.Png);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "Save")]
    [DataRow(true, DisplayName = "Save as new item")]
    public async Task SecondEditPersistsWhileFirstEditsClipboardRefreshWaitsOnHeldClipboard(bool saveAsNew)
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        // Distinct pixels so G12 content deduplication imports both alpha and beta as separate items.
        var items = await shown.OpenStash(Grey(shown, "alpha.png"), Solid(shown, "beta.png", new SKColor(150, 175, 210)));
        var (alpha, beta) = (items.Single(item => item.Name == "alpha"), items.Single(item => item.Name == "beta"));
        await Copy(shown, alpha);
        var usesBefore = shown.Uses();

        await EditorOverlayTests.Open(shown, alpha);
        TrayDesktop.Run(() =>
        {
            editor.Choose("Hide");
            editor.Choose("Black box");
            editor.Drag((0.25, 0.25), (0.75, 0.75));
        });

        Task<Outcome>? savingAlpha = null;
        Outcome savedBeta;
        long newCopyId = 0;
        using (var held = OtherProgramHoldingTheClipboard.Start())
        {
            try
            {
                savingAlpha = TrayDesktop.Get(() => shown.Editing.Save());
                await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.Editing.IsOpen && shown.Handoff.Busy is not null));

                // While alpha's clipboard refresh waits on the held clipboard, open beta via Editing.Open (no UI sleep),
                // set Shrink.Half, and Save / Save as new item, then release the clipboard immediately.
                Assert.IsTrue((await TrayDesktop.Get(() => shown.Editing.Open(beta, EditOrigin.Grid))).Succeeded);
                TrayDesktop.Run(() => shown.Editing.Session!.Shrink = Shrink.Half);
                savedBeta = await TrayDesktop.Get(() => saveAsNew ? shown.Editing.SaveAsNewItem() : shown.Editing.Save());
                if (saveAsNew && savedBeta.Succeeded)
                {
                    newCopyId = TrayDesktop.Get(() => shown.Editing.Session!.Item.Id);
                }

                // Release the clipboard immediately once beta's save returned so alpha's refresh finishes cleanly.
                held.Release();
                Assert.IsTrue(savedBeta.Succeeded, savedBeta.Failure?.Sentence);
                Assert.IsTrue((await savingAlpha).Succeeded);
            }
            finally
            {
                Exception? releaseError = null;
                try
                {
                    held.Release();
                }
                catch (Exception e)
                {
                    releaseError = e;
                }

                if (savingAlpha is not null)
                {
                    await savingAlpha;
                }

                if (releaseError is not null)
                {
                    throw releaseError;
                }
            }
        }

        if (saveAsNew)
        {
            Assert.IsTrue(TrayDesktop.Get(() => shown.Editing.IsOpen), "Save as new item keeps the editor open on beta's new copy (G26)");
            Assert.AreNotEqual(beta.Id, newCopyId);
            Assert.AreEqual(newCopyId, TrayDesktop.Get(() => shown.Editing.Session!.Item.Id), "alpha's delayed refresh does not alter beta's active editor");
            Assert.HasCount(3, TrayDesktop.Get(() => shown.Listing.Items));
            TrayDesktop.Run(() => shown.Editing.Cancel());
        }
        else
        {
            Assert.IsFalse(TrayDesktop.Get(() => shown.Editing.IsOpen), "Save closes beta's editor while alpha's refresh waits (G26)");
            var listedBeta = TrayDesktop.Get(() => shown.Listing.Items.Single(item => item.Id == beta.Id));
            Assert.AreEqual(1, listedBeta.RenderedRevision);
            Assert.HasCount(2, TrayDesktop.Get(() => shown.Listing.Items));
        }

        var read = TestClipboard.Read();
        var savedAlpha = TrayDesktop.Get(() => shown.Listing.Items.Single(item => item.Id == alpha.Id));
        CollectionAssert.AreEqual(new[] { savedAlpha.FilePath }, read.Files.ToList(), "alpha's delayed refresh finishes once the clipboard frees");
        Assert.AreEqual(SKColors.Black, Centre(read.Png!));
        Assert.AreEqual(usesBefore, shown.Uses(), "delayed refresh records no extra use (G10)");
    }

    private static string Grey(ShownWindow shown, string name) => Solid(shown, name, new SKColor(200, 200, 200));

    private static string Solid(ShownWindow shown, string name, SKColor color) => shown.Picture(name, 64, 48, (_, _) => color);

    /// <summary><c>Ctrl+C</c> on the item in the grid, until its use is recorded.</summary>
    private static async Task Copy(ShownWindow shown, StashItem item)
    {
        var uses = shown.Uses();
        TrayDesktop.Run(() =>
        {
            shown.Listing.Focus(item.Id);
            shown.Grid.Focus();
            ShownWindow.Press(shown.Grid, Key.C, KeyModifiers.Control);
        });
        await ShownWindow.Eventually(() => shown.Uses() == uses + 1);
    }

    /// <summary>The editor on the item, a black box over its middle, and Save, awaited through the refresh it runs.</summary>
    private static async Task SaveABlackBox(ShownWindow shown, ShownEditor editor, StashItem item)
    {
        await EditorOverlayTests.Open(shown, item);
        TrayDesktop.Run(() =>
        {
            editor.Choose("Hide");
            editor.Choose("Black box");
            editor.Drag((0.25, 0.25), (0.75, 0.75));
        });
        var saved = await TrayDesktop.Get(() => shown.Editing.Save());
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
    }

    private static SKColor Centre(byte[] png)
    {
        using var bitmap = SKBitmap.Decode(png);
        return bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
    }

    private static SKColor Corner(byte[] png)
    {
        using var bitmap = SKBitmap.Decode(png);
        return bitmap.GetPixel(1, 1);
    }
}
