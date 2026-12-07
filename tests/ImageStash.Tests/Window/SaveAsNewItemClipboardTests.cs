using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Editor and menu Save as new item refreshing the source item's clipboard whenever <c>FinishBeforeChange</c>
/// implicitly publishes a pending Save, Revert, or Rename on the source item — whether the copy succeeds, is refused,
/// or fails after commit (G17, G26).
/// </summary>
[TestClass]
public sealed class SaveAsNewItemClipboardTests
{
    [TestMethod]
    [DataRow(true, "succeeds")]
    [DataRow(false, "succeeds")]
    [DataRow(true, "refused")]
    [DataRow(false, "refused")]
    [DataRow(true, "failsAfterCommit")]
    [DataRow(false, "failsAfterCommit")]
    public async Task PendingSourceSavePublishedBySaveAsNewItemRefreshesSourceClipboard(bool fromEditor, string copyOutcome)
    {
        using var listed = await ListedStash.Open();
        var cat = await Listed(listed, "cat", "still.png");
        await listed.Handoff.Copy(null!, [cat]);

        // Leave a pending Save on cat (PlaceRender refused after commit -> no clipboard refresh yet).
        var defaultRenderer = listed.Renderer;
        var holds = new List<FileStream>();
        listed.Renderer = EditedItems.Holding(holds);
        try
        {
            await listed.Editing.Open(cat, EditOrigin.Grid);
            var session = listed.Editing.Session!;
            session.Tool = session.Hide();
            session.Hide().Choose(HideKind.Black);
            session.DragThrough((2, 2), (5, 4));
            Assert.IsFalse((await listed.Editing.Save()).Succeeded, "pending Save left on source");
        }
        finally
        {
            holds.ForEach(hold => hold.Dispose());
        }

        listed.Renderer = defaultRenderer;
        Assert.IsEmpty(listed.Clipboard.WrittenAgain, "failed Save did not refresh clipboard");

        if (fromEditor)
        {
            await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid);
            var session = listed.Editing.Session!;
            session.Tool = session.Hide();
            session.Hide().Choose(HideKind.Black);
            session.DragThrough((1, 1), (4, 3));
        }

        ApplyCopyFault(listed, copyOutcome);

        var outcome = fromEditor
            ? await listed.Editing.SaveAsNewItem()
            : await listed.Editing.SaveAsNewItem(listed.Listing.Items.Single(), EditOrigin.Grid);

        Assert.AreEqual(copyOutcome == "succeeds", outcome.Succeeded, outcome.Failure?.Sentence);
        var source = (await listed.Stash.Store!.Item(cat.Id)).Value!;
        Assert.AreEqual(1, source.RenderedRevision, "FinishBeforeChange published the pending Save on source");
        var (savedItem, content, _) = listed.Clipboard.WrittenAgain.Single();
        Assert.AreEqual(cat.Id, savedItem, "clipboard refreshed for source item");
        CollectionAssert.AreEqual(File.ReadAllBytes(source.FilePath), content.Png, "clipboard holds source's published render (G26)");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PendingSourceRevertPublishedBySaveAsNewItemRefreshesSourceClipboard(bool fromEditor)
    {
        using var listed = await ListedStash.Open();
        var cat = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.png"), EditedItems.BlackBoxAndBox)).Value!;
        await listed.Listing.Refresh();
        await listed.Handoff.Copy(null!, [cat]);

        // Leave a pending Revert on cat by holding its original in originals\ so MoveToRoot fails after commit.
        var originalPath = listed.Stash.Folder.InOriginals("cat.png");
        using (TestStash.Hold(originalPath))
        {
            Assert.IsFalse((await listed.Editing.RevertToOriginal(cat)).Succeeded, "pending Revert left on source");
        }

        Assert.IsEmpty(listed.Clipboard.WrittenAgain, "failed Revert did not refresh clipboard");

        if (fromEditor)
        {
            await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid);
        }

        var outcome = fromEditor
            ? await listed.Editing.SaveAsNewItem()
            : await listed.Editing.SaveAsNewItem(listed.Listing.Items.Single(), EditOrigin.Grid);

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        var source = (await listed.Stash.Store!.Item(cat.Id)).Value!;
        Assert.IsFalse(source.Edited, "FinishBeforeChange published the pending Revert on source");
        var (savedItem, content, _) = listed.Clipboard.WrittenAgain.Single();
        Assert.AreEqual(cat.Id, savedItem);
        CollectionAssert.AreEqual(MediaFixtures.Bytes("still.png"), content.Png, "clipboard refreshed to source's reverted original (G26)");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PendingSourceRenamePublishedBySaveAsNewItemRefreshesSourceClipboard(bool fromEditor)
    {
        using var listed = await ListedStash.Open();
        // ItemMenu offers Save as new item on edited items (G19, G26), so use an edited item on the menu path.
        var cat = fromEditor
            ? await Listed(listed, "cat", "still.png")
            : (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.png"), EditedItems.BlackBoxAndBox)).Value!;
        await listed.Listing.Refresh();
        await listed.Handoff.Copy(null!, [cat]);

        // Leave a pending Rename on cat by holding its file so File.Move fails after commit.
        using (TestStash.Hold(cat.FilePath))
        {
            Assert.IsFalse((await listed.Renaming.Rename(cat, "tiger")).Succeeded, "pending Rename left on source");
        }

        Assert.IsEmpty(listed.Clipboard.WrittenAgain, "failed Rename did not refresh clipboard");

        if (fromEditor)
        {
            await listed.Editing.Open(listed.Listing.Items.Single(), EditOrigin.Grid);
        }

        var outcome = fromEditor
            ? await listed.Editing.SaveAsNewItem()
            : await listed.Editing.SaveAsNewItem(listed.Listing.Items.Single(), EditOrigin.Grid);

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        var source = (await listed.Stash.Store!.Item(cat.Id)).Value!;
        Assert.AreEqual("tiger.png", source.FileName, "FinishBeforeChange published the pending Rename on source");
        var (savedItem, content, _) = listed.Clipboard.WrittenAgain.Single();
        Assert.AreEqual(cat.Id, savedItem);
        CollectionAssert.AreEqual(new[] { source.FilePath }, content.FilePaths.ToList(), "clipboard refreshed to source's renamed file (G17, G26)");
    }

    [TestMethod]
    public async Task UnfinishedSourceRevertFailingMidRecoveryDoesNotRefreshClipboard()
    {
        using var listed = await ListedStash.Open();
        // Still WebP edited -> finished picture is cat.png, original is originals\cat.webp (two distinct files).
        var cat = (await listed.Stash.SaveEdit(await listed.Stash.ImportFixture("cat", "still.webp"), EditedItems.BlackBoxAndBox)).Value!;
        await listed.Listing.Refresh();
        await listed.Handoff.Copy(null!, [cat]);

        var originalPath = listed.Stash.Folder.InOriginals("cat.webp");
        using (TestStash.Hold(originalPath))
        {
            Assert.IsFalse((await listed.Editing.RevertToOriginal(cat)).Succeeded, "pending Revert left on source");
        }

        // Now release originals\cat.webp but hold root cat.png so MoveToRoot succeeds and DeleteInRoot fails:
        // pending steps stay on the row, so State: A live failure forbids refreshing the clipboard (G26).
        using (TestStash.Hold(cat.FilePath))
        {
            var outcome = await listed.Editing.SaveAsNewItem(cat, EditOrigin.Grid);
            Assert.IsFalse(outcome.Succeeded);
        }

        Assert.IsEmpty(listed.Clipboard.WrittenAgain, "unfinished source change must not refresh clipboard (G26, State: A live failure)");
    }

    private static void ApplyCopyFault(ListedStash listed, string copyOutcome)
    {
        if (copyOutcome == "refused")
        {
            listed.Stash.SqlWhileOpen(
                "CREATE TRIGGER refuse_copy_insert BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT, 'copy insert refused'); END");
        }
        else if (copyOutcome == "failsAfterCommit")
        {
            listed.Stash.SqlWhileOpen(
                "CREATE TRIGGER refuse_copy_clear BEFORE UPDATE OF pending_steps ON items WHEN NEW.pending_steps IS NULL AND OLD.id > 1 BEGIN SELECT RAISE(ABORT, 'copy clear refused'); END");
        }
    }

    private static async Task<StashItem> Listed(ListedStash listed, string name, string fixture)
    {
        var item = await listed.Stash.ImportFixture(name, fixture);
        await listed.Listing.Refresh();
        return listed.Listing.Items.Single(listedItem => listedItem.Id == item.Id);
    }
}
