using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using SkiaSharp;

namespace ImageStash.Tests.Window;

/// <summary>
/// The clipboard once another program's picture has replaced an item ImageStash put there (G26, G27), headless over the
/// recording clipboard: after an Open with… adoption, and after its notification's Undo, it holds the write's items'
/// finished pictures as they then are, a single still's bitmap forms included (G8). Nothing is asked of it for an item the
/// write does not hold, for an adoption or an Undo a held file stopped, until that is finished (State: A live failure), for
/// one refused, or once anything else has changed it; a clipboard that cannot be changed is named once, above the tray,
/// and the adoption or its Undo stands (G35). No use is recorded (G10) and no clipboard data read (N9, R5).
/// </summary>
[TestClass]
public sealed class HandoffRefreshAfterAdoptionTests
{
    // A JPEG over items that are PNGs, so the item's file takes another name with the adoption.
    private static readonly byte[] Photo = MediaFixtures.Bytes("photo.jpg");

    [TestMethod]
    [DataRow(false, DisplayName = "an unedited item")]
    [DataRow(true, DisplayName = "an edited item")]
    public async Task AfterAnAdoptionAndItsUndoTheClipboardHoldsTheItemsPictureAsItThenIs(bool edited)
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed, edited);
        var before = File.ReadAllBytes(cat.FilePath);
        await listed.Handoff.Copy(null!, [cat]);
        var (uses, writes) = (listed.Uses(), listed.Clipboard.Written.Count);

        var said = await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);

        var adopted = Now(listed, cat);
        Assert.AreEqual(".jpg", Path.GetExtension(adopted.FilePath), "the adopted picture is at another path");
        AssertHoldsAlone(listed, adopted, Photo);
        Assert.HasCount(1, listed.Clipboard.WrittenAgain);

        await listed.Notifications.Undo(said);

        var restored = Now(listed, cat);
        Assert.AreEqual((".png", edited), (Path.GetExtension(restored.FilePath), restored.Edited));
        AssertHoldsAlone(listed, restored, before);
        Assert.HasCount(2, listed.Clipboard.WrittenAgain);
        Assert.HasCount(writes, listed.Clipboard.Written);
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked);
        Assert.AreEqual(uses, listed.Uses(), "neither records a use (G10)");
        Assert.AreEqual((0, 0), (listed.Clipboard.Reads, listed.Clipboard.ImageReads), "N9, R5");
        Assert.IsEmpty(listed.Notifications.Shown);
        Assert.IsEmpty(listed.Notices.Shown);
        Assert.IsNull(listed.Handoff.Busy);
    }

    [TestMethod]
    public async Task OfAWriteOfTwoTheOtherItemIsKeptAsItWas()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [dog, cat]);

        var said = await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);

        CollectionAssert.AreEqual(new[] { dog.FilePath, Now(listed, cat).FilePath }, listed.Clipboard.Holds!.FilePaths.ToList(), "in the order copied");
        CollectionAssert.AreEqual(new[] { dog.Id, cat.Id }, listed.Clipboard.Holds.Items.ToList());

        await listed.Notifications.Undo(said);

        CollectionAssert.AreEqual(new[] { dog.FilePath, Now(listed, cat).FilePath }, listed.Clipboard.Holds!.FilePaths.ToList());
        Assert.IsTrue(listed.Clipboard.Holds.FilePaths.All(File.Exists));
    }

    [TestMethod]
    public async Task AnItemOfTheWriteAStandingDeleteHoldsIsLeftOut()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat, dog]);
        await listed.Deletion.Delete([dog]);

        await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);

        AssertHoldsAlone(listed, Now(listed, cat), Photo);
        Assert.IsTrue(listed.Notices.OffersUndo(listed.Notices.Shown.Single()));
    }

    [TestMethod]
    public async Task AWriteWithoutTheItemAnotherProgramsCopyAndTheSearchBoxsTextAreLeftAsTheyAre()
    {
        foreach (var since in new Func<ListedStash, StashItem, StashItem, Task>[]
        {
            async (listed, _, other) => await listed.Handoff.Copy(null!, [other]),
            async (listed, changed, _) =>
            {
                await listed.Handoff.Copy(null!, [changed]);
                listed.Clipboard.AnotherProgramWrites(new ClipboardContent([listed.Stash.Outside("elsewhere.png")], null, null, []));
            },
            async (listed, changed, _) =>
            {
                await listed.Handoff.Copy(null!, [changed]);
                await listed.Handoff.CopyText(null!, "Copy", "some words");
            },
        })
        {
            using var listed = await ListedStash.Open();
            var (cat, dog) = await CatDog(listed);
            await since(listed, cat, dog);
            var stands = listed.Clipboard.Holds;

            var said = await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);
            AssertNothingAsked(listed, stands, "at the adoption");
            await listed.Notifications.Undo(said);

            AssertNothingAsked(listed, stands, "at its Undo");
            Assert.IsEmpty(listed.Notifications.Shown, "a clipboard changed since is no failure");
        }
    }

    [TestMethod]
    public async Task AnAdoptionAHeldFileStoppedIsFollowedOnlyOnceItIsFinished()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat]);
        var copied = listed.Clipboard.Holds;
        await StoppedAdoption(listed, cat, Photo);
        AssertNothingAsked(listed, copied, "while it is stopped (State: A live failure)");
        await LandedYetUnrecorded(listed);
        Assert.IsTrue(File.Exists(Now(listed, cat).FilePath), "listed on the picture now on disk");
        AssertNothingAsked(listed, copied, "while its last step is refused");

        var second = MediaFixtures.DistinctPng(61, 9, 7);
        await Rewritten(listed, cat, second, open: false);

        AssertHoldsAlone(listed, Now(listed, cat), second);
    }

    [TestMethod]
    public async Task AStoppedAdoptionSaveAsNewItemFinishesIsFollowedThen()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat]);
        await StoppedAdoption(listed, cat, Photo);
        await LandedYetUnrecorded(listed);

        var saved = await listed.Editing.SaveAsNewItem(Now(listed, cat), EditOrigin.Grid);

        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        AssertHoldsAlone(listed, Now(listed, cat), Photo);
    }

    [TestMethod]
    public async Task AnAdoptionOrItsUndoTheNextSummonFinishesIsFollowedThen()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        var before = File.ReadAllBytes(cat.FilePath);
        await listed.Handoff.Copy(null!, [cat]);
        var copied = listed.Clipboard.Holds;
        await StoppedAdoption(listed, cat, Photo);
        AssertNothingAsked(listed, copied, "while it is stopped");
        await Summoned(listed);
        AssertHoldsAlone(listed, Now(listed, cat), Photo);

        using var again = await ListedStash.Open();
        (cat, _) = await CatDog(again);
        var said = await OpenedWith.ReplacedThroughTheMenu(again, cat, Photo);
        await again.Handoff.Copy(null!, [Now(again, cat)]);
        copied = again.Clipboard.Holds;
        using (TestStash.Hold(again.Stash.Folder.InWork(OpenedWith.Undo(again.Stash, cat.Id)!.HeldCopy!)))
        {
            await again.Notifications.Undo(said);
        }

        AssertNothingAsked(again, copied, "an Undo stopped after its commit");
        await Summoned(again);
        AssertHoldsAlone(again, Now(again, cat), before);
    }

    [TestMethod]
    public async Task AnUnreadableRewriteAndAnUndoRefusedByNameAskNothing()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat]);
        var copied = listed.Clipboard.Holds;
        await Rewritten(listed, cat, OpenedWith.Garbage());
        AssertNothingAsked(listed, copied, "an unreadable rewrite changes nothing (G27)");
        listed.Notifications.Close(listed.Notifications.Shown.Single());

        await Rewritten(listed, cat, Photo, open: false);
        var said = listed.Notifications.Shown.Single(listed.Notifications.OffersUndo);
        // Saved in the store alone, so nothing but the refused Undo could ask.
        Assert.IsTrue((await listed.Stash.SaveEdit(Now(listed, cat), EditedItems.BlackBoxAndBox)).Succeeded);
        await listed.Listing.Refresh();
        await listed.Handoff.Copy(null!, [Now(listed, cat)]);
        var (stands, asked) = (listed.Clipboard.Holds, listed.Clipboard.WrittenAgain.Count);

        await listed.Notifications.Undo(said);

        Assert.AreEqual(Failure.Refusal(ItemAdoptionUndo.Action, "cat", AdoptionNotifications.ChangedSince).Sentence, listed.Notifications.Shown.Single().Text);
        Assert.HasCount(asked, listed.Clipboard.WrittenAgain, "a refused Undo changes no file");
        Assert.AreSame(stands, listed.Clipboard.Holds);
    }

    [TestMethod]
    public async Task AClipboardHeldPastItsRetriesIsNamedOnceAboveTheTrayAndTheAdoptionAndItsUndoStand()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog) = await CatDog(listed);
        var before = File.ReadAllBytes(cat.FilePath);
        var words = $"Couldn't update the clipboard (cat): {HeldClipboard.Reason}.";
        await listed.Handoff.Copy(null!, [cat]);
        listed.Clipboard.WritesAgain = Outcome<bool>.Fail(RecordingClipboard.Held);

        var said = await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);

        Assert.AreEqual(1, listed.Notifications.Shown.Count(notice => notice.Text == words), "named once (G35)");
        Assert.IsEmpty(listed.Notices.Shown, "above the tray alone, the window being hidden as a rule");
        CollectionAssert.AreEqual(Photo, File.ReadAllBytes(Now(listed, cat).FilePath), "the adoption stands (G26)");
        Assert.IsTrue(listed.Notifications.OffersUndo(said));

        await listed.ItemMenu.Act(ItemMenuAction.OpenWith, null!, [dog], null, NoHide, _ => { });
        await OpenedWith.RewriteWhenFree(listed.Dialogs.OpenedWith.Last(), MediaFixtures.DistinctPng(62, 5, 5));
        await OpenedWith.Eventually(listed, () => !listed.OpenWith.Running && listed.Notifications.Shown.Count(listed.Notifications.OffersUndo) == 2);
        Assert.IsTrue(listed.Notifications.Shown.Any(notice => notice.Text == words), "a later adoption's notification leaves it up (G35)");
        listed.Notifications.Close(listed.Notifications.Shown.Single(notice => notice.Text == words));

        await listed.Notifications.Undo(said);

        Assert.AreEqual(1, listed.Notifications.Shown.Count(notice => notice.NamesAProblem), "one failure again");
        Assert.AreEqual(1, listed.Notifications.Shown.Count(notice => notice.Text == words));
        Assert.IsEmpty(listed.Notices.Shown);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Now(listed, cat).FilePath), "the Undo stands");
    }

    [TestMethod]
    public async Task ACopyMadeWhileTheClipboardFollowsStands()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat]);
        var held = new TaskCompletionSource();
        listed.Clipboard.HoldWriteAgain = held.Task;
        try
        {
            await listed.ItemMenu.Act(ItemMenuAction.OpenWith, null!, [cat], null, NoHide, _ => { });
            await OpenedWith.RewriteWhenFree(listed.Dialogs.OpenedWith.Single(), Photo);
            await OpenedWith.Eventually(listed, () => listed.Clipboard.WrittenAgain.Count == 1);

            Assert.IsTrue(listed.Notifications.OffersUndo(listed.Notifications.Shown.Single()), "the adoption is said without waiting for the clipboard");
            var newer = listed.Handoff.CopyText(null!, "Copy", "newer words");
            Assert.IsFalse(newer.IsCompleted, "one write at a time");
            held.SetResult();
            await newer;
        }
        finally
        {
            held.TrySetResult();
        }

        await Handing.Eventually(() => !listed.OpenWith.Running && !listed.Handoff.WritingOrRefreshing);
        Assert.IsNull(listed.Clipboard.Holds, "the newer copy is the clipboard's");
        Assert.HasCount(1, listed.Clipboard.WrittenAgain);
    }

    [TestMethod]
    public async Task AMoveAskedMeanwhileWaitsForTheClipboardToFollowAndThenTakesItAlong()
    {
        using var listed = await ListedStash.Open();
        var (cat, _) = await CatDog(listed);
        await listed.Handoff.Copy(null!, [cat]);
        var said = await OpenedWith.ReplacedThroughTheMenu(listed, cat, Photo);
        var chosen = MovingStash.Chosen(listed.Stash);
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(chosen);
        var held = new TaskCompletionSource();
        listed.Clipboard.HoldWriteAgain = held.Task;
        Task<Outcome> moving;
        try
        {
            var undoing = listed.Notifications.Undo(said);
            await Handing.Eventually(() => listed.Clipboard.WrittenAgain.Count == 2);

            moving = listed.Moving.MoveTo(null!);
            await Handing.Eventually(() => listed.Moving.Busy?.StartsWith("Waiting for ") == true);
            Assert.IsFalse(listed.Listing.WholeStashActBegun, "nothing is copied while the clipboard follows (State: Move)");
            held.SetResult();
            await undoing;
        }
        finally
        {
            held.TrySetResult();
        }

        var moved = await moving.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);
        CollectionAssert.AreEqual(new[] { Path.Combine(chosen, "cat.png") }, listed.Clipboard.Holds!.FilePaths.ToList(), "the restored picture, where the Move put it (G30)");
    }

    private static PasteHide NoHide => new(() => throw new AssertFailedException("Open with… hides nothing"));

    /// <summary>"cat", from still.png and saved with layers when <paramref name="edited"/>, and "dog", listed in All.</summary>
    private static async Task<(StashItem Cat, StashItem Dog)> CatDog(ListedStash listed, bool edited = false)
    {
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        if (edited)
        {
            var saved = await listed.Stash.SaveEdit(cat, EditedItems.BlackBoxAndBox);
            Assert.IsTrue(saved.Succeeded, saved.Failure?.ToString());
            cat = saved.Value!;
        }

        var dog = await listed.Stash.ImportFixture("dog", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        return (cat, dog);
    }

    /// <summary>The item's Open with… copy rewritten, its dialog opened first unless it was before, until the window has said something of it and rests.</summary>
    private static async Task Rewritten(ListedStash listed, StashItem item, byte[] rewrite, bool open = true)
    {
        if (open)
        {
            await listed.ItemMenu.Act(ItemMenuAction.OpenWith, null!, [item], null, NoHide, _ => { });
            await Handing.Eventually(() => !listed.OpenWith.Running);
        }

        var shown = listed.Notifications.Shown.ToList();
        await OpenedWith.RewriteWhenFree(listed.Dialogs.OpenedWith.Last(), rewrite);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.ToList().Except(shown).Any() && !listed.OpenWith.Running);
    }

    /// <summary>The item's Open with… copy rewritten and its adoption stopped after its commit, the file it takes being held; let go again on return.</summary>
    private static async Task StoppedAdoption(ListedStash listed, StashItem item, byte[] rewrite)
    {
        await listed.ItemMenu.Act(ItemMenuAction.OpenWith, null!, [item], null, NoHide, _ => { });
        await Handing.Eventually(() => !listed.OpenWith.Running);
        List<FileStream> holds = [];
        var reader = listed.Stash.Reader;
        try
        {
            listed.Stash.Reader = OpenedWith.Holding(holds);
            await Rewritten(listed, item, rewrite, open: false);
        }
        finally
        {
            listed.Stash.Reader = reader;
            holds.ForEach(hold => hold.Dispose());
        }

        Assert.IsFalse(listed.Listing.Items.Any(now => now.Id == item.Id), "stopped with its picture in neither place");
    }

    /// <summary>The next summon places a stopped adoption's file, the store refusing the record of it, which it would take again on return: stopped still.</summary>
    private static async Task LandedYetUnrecorded(ListedStash listed)
    {
        listed.Stash.SqlWhileOpen("CREATE TRIGGER refuse_finish BEFORE UPDATE OF pending_steps ON items WHEN NEW.pending_steps IS NULL BEGIN SELECT RAISE(ABORT, 'refused'); END");
        await Summoned(listed);
        listed.Stash.SqlWhileOpen("DROP TRIGGER refuse_finish");
    }

    private static async Task Summoned(ListedStash listed)
    {
        await listed.Summon();
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.Listing.Settled);
    }

    private static StashItem Now(ListedStash listed, StashItem item) => listed.Listing.Items.Single(now => now.Id == item.Id);

    /// <summary>The clipboard holds <paramref name="item"/> alone, its file at its path and both bitmap forms, each decoding as <paramref name="picture"/>.</summary>
    private static void AssertHoldsAlone(ListedStash listed, StashItem item, byte[] picture)
    {
        var holds = listed.Clipboard.Holds!;
        CollectionAssert.AreEqual(new[] { item.FilePath }, holds.FilePaths.ToList());
        CollectionAssert.AreEqual(new[] { item.Id }, holds.Items.ToList());
        CollectionAssert.AreEqual(picture, File.ReadAllBytes(holds.FilePaths.Single()), "the file a file-first paste takes");
        using var expected = Decoded(picture);
        using var png = Decoded(holds.Png!);
        Assert.AreEqual((expected.Width, expected.Height), (png.Width, png.Height), "the PNG a picture-first paste takes");
        CollectionAssert.AreEqual(expected.Bytes, png.Bytes);
        CollectionAssert.AreEqual(expected.Bytes, holds.Bitmap!.Pixels, "and the bitmap");
    }

    private static SKBitmap Decoded(byte[] picture)
    {
        using var codec = SKCodec.Create(new MemoryStream(picture));
        return SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
    }

    private static void AssertNothingAsked(ListedStash listed, ClipboardContent? stands, string why)
    {
        Assert.IsEmpty(listed.Clipboard.WrittenAgain, why);
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked, why);
        Assert.AreSame(stands, listed.Clipboard.Holds, why);
    }
}
