using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Windows.Tests.Support;
using SkiaSharp;
using static ImageStash.Windows.Tests.Support.ShownCopies;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The signed-in user's real clipboard over an Import stash… in the shown window (G26, G36), read as an app that takes
/// files first and as one that takes the picture first would read it: nothing of the replaced stash, though the imported
/// one has another picture at the very path; another program's copy, made after ImageStash's, still there; and, while
/// another program holds the clipboard open, the import refused and the stash as it was.
/// </summary>
[TestClass]
public sealed class ImportedStashClipboardTests
{
    private const string Name = "reaction";
    private static readonly SKColor First = new(200, 40, 40);
    private static readonly SKColor Second = new(40, 40, 200);

    [TestMethod]
    public Task AnImportedPictureAtTheCopiedOnesPathIsNeverPastedInItsPlace() => WithACopyAndAnExport(async (shown, copied, archive) =>
    {
        var imported = await TransferredStash.Import(shown, archive);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        Assert.AreEqual(Second, ColourAt(copied.FilePath), "the imported picture is at the very path the copy named");
        var read = TestClipboard.Read();
        Assert.IsEmpty(read.Files, "a file-first read gives nothing, never the imported picture");
        Assert.IsNull(read.Png, "and so does a picture-first read");
        Assert.IsNull(read.DibV5);
    });

    [TestMethod]
    public Task AnotherProgramsCopyMadeSinceIsStillThereAfterTheImport() => WithACopyAndAnExport(async (shown, _, archive) =>
    {
        TestClipboard.SetClipboard("elsewhere");

        var imported = await TransferredStash.Import(shown, archive);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        Assert.AreEqual("elsewhere", TestClipboard.Text());
    });

    [TestMethod]
    public Task WhileAnotherProgramHoldsTheClipboardTheImportIsRefusedAndTheStashIsAsItWas() => WithACopyAndAnExport(async (shown, copied, archive) =>
    {
        Outcome refused;
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            refused = await TransferredStash.Import(shown, archive);
            holder.Release();
        }

        Assert.AreEqual(Failure.Refusal(StashImport.Action, Path.GetFileName(archive), HeldClipboard.Reason), refused.Failure);
        Assert.AreEqual(First, ColourAt(copied.FilePath), "the stash as it was");
        TrayDesktop.Run(() => Assert.AreEqual(copied.Id, shown.Listing.Items.Single().Id, "and listed"));
        CollectionAssert.AreEqual(new[] { copied.FilePath }, TestClipboard.Read().Files.ToList(), "the copy still pastes its own picture");
        Assert.AreEqual(First, Colour(TestClipboard.Read()));

        var again = await TransferredStash.Import(shown, archive);

        Assert.IsTrue(again.Succeeded, again.Failure?.Sentence);
        Assert.IsEmpty(TestClipboard.Read().Files, "asked again once the clipboard is free, it imports");
    });

    /// <summary>
    /// Runs <paramref name="check"/> over a shown stash of one picture, copied, and an export of another picture under the
    /// same name, leaving nothing of the check's on the clipboard or in the Recycle Bin.
    /// </summary>
    private static async Task WithACopyAndAnExport(Func<ShownWindow, StashItem, string, Task> check)
    {
        using var shown = ShownWindow.Open();
        var item = (await shown.OpenStash(Flat(shown, Name + ".png", First))).Single();
        TransferredStash.CloseNotices(shown);
        var archive = await TransferredStash.ExportOf(shown, (Name, Second));
        try
        {
            await Copy(shown, item);
            Assert.AreEqual(First, Colour(TestClipboard.Read()), "the copy is the first picture");
            await check(shown, item, archive);
        }
        finally
        {
            TransferredStash.RemoveImportsLeftovers(shown, archive);
            TestClipboard.Empty();
        }
    }

    private static SKColor ColourAt(string path)
    {
        using var picture = SKBitmap.Decode(path);
        return picture.GetPixel(4, 3);
    }
}
