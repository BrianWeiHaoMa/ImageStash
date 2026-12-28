using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The clipboard once an item ImageStash put there has left the stash for good (G26), headless over the recording
/// clipboard: at a Delete's end without Undo (G18), however its notice ends, and at an import's Undo (G12), it holds the
/// write's items the stash still lists, as a copy of them would (G8), or nothing when none is left. Nothing is asked of
/// it at the Delete itself or its Undo, for a write holding none of the removed items, or once anything else has changed
/// it; a clipboard that cannot be changed is named once and the removal stands (G35). No use is recorded (G10) and no
/// clipboard data read (N9, R5).
/// </summary>
[TestClass]
public sealed class HandoffRefreshAfterRemovalTests
{
    [TestMethod]
    public async Task ADeleteAndItsUndoAskNothingOfTheClipboard()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat, dog]);
        var copied = listed.Clipboard.Holds;

        await listed.Deletion.Delete([cat]);
        AssertNothingAsked(listed, copied, "the notice still offers its Undo (G18)");
        await listed.Notices.Undo(listed.Notices.Shown.Single());
        listed.Stash.Clock.Now += Notices.Lasting * 2;
        listed.Notices.Sweep();
        await Finished(listed);

        AssertNothingAsked(listed, copied, "the write stands with both items back");
        Assert.IsTrue(copied!.FilePaths.All(File.Exists));
    }

    [TestMethod]
    [DataRow(false, DisplayName = "its time")]
    [DataRow(true, DisplayName = "its ×")]
    public async Task OnceADeleteEndsTheWriteHoldsTheItemLeftAsACopyOfItAloneWould(bool closed)
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [dog]);
        var alone = listed.Clipboard.Holds!;
        await listed.Handoff.Copy(null!, [cat, dog]);
        var (uses, writes) = (listed.Uses(), listed.Clipboard.Written.Count);

        await listed.Deletion.Delete([cat]);
        await End(listed, closed);

        var holds = listed.Clipboard.Holds!;
        CollectionAssert.AreEqual(new[] { dog.FilePath }, holds.FilePaths.ToList());
        CollectionAssert.AreEqual(new[] { dog.Id }, holds.Items.ToList());
        CollectionAssert.AreEqual(alone.Png, holds.Png, "one still left carries its PNG (G8)");
        CollectionAssert.AreEqual(alone.Bitmap!.Pixels, holds.Bitmap!.Pixels, "and its bitmap");
        Assert.HasCount(1, listed.Clipboard.WrittenAgain);
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked);
        Assert.HasCount(writes, listed.Clipboard.Written);
        Assert.AreEqual(uses - 1, listed.Uses(), "cat's own use went with its row, and none is recorded (G10)");
        Assert.AreEqual((0, 0), (listed.Clipboard.Reads, listed.Clipboard.ImageReads), "N9, R5");
        Assert.IsEmpty(listed.Notices.Shown);
        Assert.IsNull(listed.Handoff.Busy);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task OnceEveryItemOfTheWriteIsGoneTheClipboardIsEmptyAndNotBeforeTheirRowsAre(int copied)
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        var both = new[] { cat, dog }.Take(copied).ToList();
        await listed.Handoff.Copy(null!, both);
        await listed.Deletion.Delete(both);
        var hold = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = hold.Task;

        listed.Notices.Close(listed.Notices.Shown.Single());
        await EditorSessions.Until(() => listed.Clipboard.EmptiesAsked.Count == 1, "the clipboard was never emptied");

        var rows = listed.Stash.SqlQueryWhileOpen("SELECT id FROM items", row => row.GetInt64(0));
        Assert.IsFalse(rows.Intersect(both.Select(item => item.Id)).Any(), "asked once the rows are removed");
        Assert.IsTrue(listed.Handoff.WritingOrRefreshing, "a Move or an import waits for it (G30, G36)");
        hold.SetResult();
        await Finished(listed);

        Assert.IsNull(listed.Clipboard.Holds);
        Assert.IsEmpty(listed.Clipboard.WrittenAgain);
        Assert.IsEmpty(listed.Notices.Shown);
        Assert.IsFalse(listed.Handoff.WritingOrRefreshing);
    }

    [TestMethod]
    public async Task ADeleteAMoveEndsInAHiddenWindowIsFollowedToo()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat, dog]);
        await listed.Deletion.Delete([cat]);
        listed.WindowShowing.Seen(visible: false, minimised: false);
        var chosen = MovingStash.Chosen(listed.Stash);
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(chosen);

        var moved = await listed.Moving.MoveTo(null!).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);
        CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Clipboard.WrittenAgain[0].Content.FilePaths.ToList(), "at the Delete's end, before the copy");
        CollectionAssert.AreEqual(new[] { Path.Combine(chosen, dog.FileName) }, listed.Clipboard.Holds!.FilePaths.ToList(), "then where the Move put it (G30)");
    }

    [TestMethod]
    public async Task AMoveEmptiesAClipboardWhoseItemsAreAllGoneAndCouldNotBeEmptiedBefore()
    {
        using var listed = await ListedStash.Open();
        var (cat, _, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat]);
        await listed.Deletion.Delete([cat]);
        Held(listed);
        await End(listed, closed: true);
        Assert.IsNotNull(listed.Clipboard.Holds, "still held then");
        var chosen = MovingStash.Chosen(listed.Stash);
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(chosen);

        var moved = await listed.Moving.MoveTo(null!).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);
        Assert.IsNull(listed.Clipboard.Holds, "no item of the write is left at the new folder either (G30)");
    }

    [TestMethod]
    public async Task AnItemAnotherDeletesStandingUndoHoldsIsLeftOutToo()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, fish) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat, dog, fish]);
        await listed.Deletion.Delete([dog]);
        var standing = listed.Notices.Shown.Single();
        await listed.Deletion.Delete([cat]);

        listed.Notices.Close(listed.Notices.Shown.Single(notice => notice != standing));
        await Finished(listed);

        CollectionAssert.AreEqual(new[] { fish.FilePath }, listed.Clipboard.Holds!.FilePaths.ToList(), "every item deleted since is left out");
        Assert.IsTrue(listed.Notices.OffersUndo(standing));
    }

    [TestMethod]
    public async Task AFinishTheStoreRefusesLeavesTheClipboardAsItIs()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat, dog]);
        var copied = listed.Clipboard.Holds;
        await listed.Deletion.Delete([cat]);

        using (listed.Stash.HoldWrites())
        {
            listed.Notices.Close(listed.Notices.Shown.Single());
            await Finished(listed);
        }

        AssertNothingAsked(listed, copied, "no row was removed: it stays marked, its file names kept from any other item");
        Assert.HasCount(1, listed.Notices.Shown, "the finish's own failure alone");
    }

    [TestMethod]
    public async Task AnImportsUndoLeavesTheOlderItemOfTheWriteOrAnEmptyClipboard()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "transparent.png");
        var (batch, notice) = await Dropped(listed, "still.png", "photo.jpg");
        await listed.Handoff.Copy(null!, [batch[0], older]);

        await listed.Notices.Undo(notice);

        CollectionAssert.AreEqual(new[] { older.FilePath }, listed.Clipboard.Holds!.FilePaths.ToList());
        Assert.IsNotNull(listed.Clipboard.Holds.Png, "one still left carries its PNG (G8)");
        CollectionAssert.AreEqual(new[] { older.Id }, listed.Listing.Items.Select(item => item.Id).ToList());

        (batch, notice) = await Dropped(listed, "still.png", "photo.jpg");
        await listed.Handoff.Copy(null!, batch);
        var hold = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = hold.Task;
        var undoing = listed.Notices.Undo(notice);
        await EditorSessions.Until(() => listed.Clipboard.EmptiesAsked.Count == 1, "the clipboard was never emptied");

        var files = batch.Count(item => File.Exists(item.FilePath));
        var rows = listed.Stash.SqlQueryWhileOpen("SELECT id FROM items", row => row.GetInt64(0));
        hold.SetResult();
        await undoing;

        Assert.AreEqual(0, files, "asked once the files are gone");
        CollectionAssert.AreEqual(new[] { older.Id }, rows.ToList(), "and the rows");
        Assert.IsNull(listed.Clipboard.Holds, "both of the write's items are gone");
        Assert.IsEmpty(listed.Notices.Shown);
    }

    [TestMethod]
    public async Task AnImportsUndoTheStoreRefusesWholeLeavesTheClipboardAsItIs()
    {
        using var listed = await ListedStash.Open();
        var (batch, notice) = await Dropped(listed, "still.png");
        await listed.Handoff.Copy(null!, batch);
        var copied = listed.Clipboard.Holds;

        using (listed.Stash.HoldWrites())
        {
            await listed.Notices.Undo(notice);
        }

        AssertNothingAsked(listed, copied, "nothing was removed");
        Assert.HasCount(1, listed.Notices.Shown, "the Undo's refusal alone");
    }

    [TestMethod]
    public async Task AnImportsUndoRefusedWhileADeleteHoldsItsItemLeavesTheClipboardForTheDeletesUndo()
    {
        using var listed = await ListedStash.Open();
        var (batch, notice) = await Dropped(listed, "still.png");
        await listed.Handoff.Copy(null!, batch);
        var copied = listed.Clipboard.Holds;
        await listed.Deletion.Delete(batch);
        var deleted = listed.Notices.Shown.Single(shown => shown != notice);
        using (listed.Stash.HoldWrites())
        {
            await listed.Notices.Undo(notice);
        }

        await listed.Notices.Undo(deleted);

        AssertNothingAsked(listed, copied, "the import's Undo removed nothing, and the Delete's brought the item back");
        Assert.IsTrue(File.Exists(batch[0].FilePath));
    }

    [TestMethod]
    public async Task AWriteOfOtherItemsAnotherProgramsCopyAndTheSearchBoxsTextAreLeftAsTheyAre()
    {
        foreach (var since in new Func<ListedStash, StashItem, StashItem, Task>[]
        {
            async (listed, _, other) => await listed.Handoff.Copy(null!, [other]),
            async (listed, gone, _) =>
            {
                await listed.Handoff.Copy(null!, [gone]);
                listed.Clipboard.AnotherProgramWrites(new ClipboardContent([listed.Stash.Outside("elsewhere.png")], null, null, []));
            },
            async (listed, gone, _) =>
            {
                await listed.Handoff.Copy(null!, [gone]);
                await listed.Handoff.CopyText(null!, "Copy", "some words");
            },
        })
        {
            using var listed = await ListedStash.Open();
            var (cat, dog, _) = await CatDogFish(listed);
            await since(listed, cat, dog);
            var stands = listed.Clipboard.Holds;

            await listed.Deletion.Delete([cat]);
            await End(listed, closed: true);
            AssertNothingAsked(listed, stands, "at a Delete's end");

            var (batch, notice) = await Dropped(listed, "still.webp");
            await since(listed, batch[0], dog);
            stands = listed.Clipboard.Holds;
            await listed.Notices.Undo(notice);
            AssertNothingAsked(listed, stands, "at an import's Undo");
            Assert.IsEmpty(listed.Notices.Shown);
        }
    }

    [TestMethod]
    [DataRow(false, DisplayName = "one item left")]
    [DataRow(true, DisplayName = "none left")]
    public async Task AClipboardHeldPastItsRetriesIsNamedOnceAndTheRemovalStands(bool noneLeft)
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        var words = noneLeft
            ? $"Couldn't clear the clipboard: {HeldClipboard.Reason}."
            : $"Couldn't update the clipboard (dog): {HeldClipboard.Reason}.";
        Held(listed);
        await listed.Handoff.Copy(null!, noneLeft ? [cat] : [cat, dog]);

        await listed.Deletion.Delete([cat]);
        await End(listed, closed: true);

        Assert.AreEqual(words, listed.Notices.Shown.Single().Text);
        Assert.DoesNotContain(cat.Id, listed.Stash.SqlQueryWhileOpen("SELECT id FROM items", row => row.GetInt64(0)), "the row removed as with a free clipboard");
        listed.Notices.Close(listed.Notices.Shown.Single());

        var (batch, notice) = await Dropped(listed, "still.webp");
        Held(listed);
        await listed.Handoff.Copy(null!, noneLeft ? batch : [batch[0], dog]);
        await listed.Notices.Undo(notice);

        Assert.AreEqual(words, listed.Notices.Shown.Single().Text);
        Assert.IsFalse((await listed.Stash.All()).Any(item => item.Id == batch[0].Id));
    }

    [TestMethod]
    public async Task ARefusedClipboardChangeIsShownThoughALaterDeleteHasItsNotice()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, _) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat]);
        await listed.Deletion.Delete([cat]);
        var first = listed.Notices.Shown.Single();
        await listed.Deletion.Delete([dog]);
        Held(listed);

        listed.Notices.Close(first);
        await Finished(listed);

        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.Text == $"Couldn't clear the clipboard: {HeldClipboard.Reason}."), "G35");
    }

    [TestMethod]
    public async Task ACopyUnderWayAsTheItemGoesIsFollowedAndANewerCopyIsNeverReplaced()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog, fish) = await CatDogFish(listed);
        await listed.Handoff.Copy(null!, [cat]);
        var writing = new TaskCompletionSource();
        listed.Clipboard.Hold = writing.Task;
        var copying = listed.Handoff.Copy(null!, [cat, dog]);
        await EditorSessions.Until(() => listed.Clipboard.Begun == 2, "the copy never began its write");
        await listed.Deletion.Delete([cat]);
        listed.Notices.Close(listed.Notices.Shown.Single());
        await EditorSessions.Until(() => listed.Handoff.IsRefreshingItem(cat.Id), "the Delete's end never waited for the copy under way");
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked, "the write before that copy is not what the clipboard will hold");
        writing.SetResult();
        await copying;
        await Finished(listed);

        CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Clipboard.Holds!.FilePaths.ToList(), "the copy that held the removed item is followed");

        await listed.Handoff.Copy(null!, [dog, fish]);
        await listed.Deletion.Delete([dog]);
        var again = new TaskCompletionSource();
        listed.Clipboard.HoldWriteAgain = again.Task;
        listed.Notices.Close(listed.Notices.Shown.Single(notice => listed.Notices.OffersUndo(notice)));
        await EditorSessions.Until(() => listed.Clipboard.WrittenAgain.Count == 2, "the clipboard was never written again");
        var newer = listed.Handoff.CopyText(null!, "Copy", "newer words");
        again.SetResult();
        await newer;
        await Finished(listed);

        Assert.IsEmpty(listed.Clipboard.LastWritten, "the newer copy is the clipboard's");
        Assert.IsNull(listed.Clipboard.Holds);
    }

    private static async Task<(StashItem Cat, StashItem Dog, StashItem Fish)> CatDogFish(ListedStash listed)
    {
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var dog = await listed.Stash.ImportFixture("dog", "transparent.png");
        var fish = await listed.Stash.ImportFixture("fish", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);
        return (cat, dog, fish);
    }

    /// <summary>The fixtures dropped as one batch: its items, and its notice with the Undo.</summary>
    private static async Task<(IReadOnlyList<StashItem> Items, Notice Notice)> Dropped(ListedStash listed, params string[] fixtures)
    {
        var results = await listed.Import.Drop(new DropContents(fixtures.Select(fixture => ListedStash.File(MediaFixtures.Path(fixture))).ToList(), false, false, []));
        Assert.IsTrue(results.All(file => file.Result == ImportResultKind.Added), "each fixture is new to the stash");
        return (results.Select(file => file.Item!).ToList(), listed.Notices.Shown.Single(listed.Notices.OffersUndo));
    }

    /// <summary>Another program holds the clipboard open past the retries of the next change of it.</summary>
    private static void Held(ListedStash listed)
    {
        listed.Clipboard.WritesAgain = Outcome<bool>.Fail(RecordingClipboard.Held);
        listed.Clipboard.FailNextEmpty = RecordingClipboard.Held;
    }

    /// <summary>The one notice showing ended, by its time or its ×, and what its end started answered.</summary>
    private static async Task End(ListedStash listed, bool closed)
    {
        var notice = listed.Notices.Shown.Single();
        if (closed)
        {
            listed.Notices.Close(notice);
        }
        else
        {
            listed.Stash.Clock.Now += Notices.Lasting;
            listed.Notices.Sweep();
        }

        await Finished(listed);
    }

    private static Task Finished(ListedStash listed) => EditorSessions.Until(() => !listed.Notices.Finishing, "what the notice's end started never answered");

    private static void AssertNothingAsked(ListedStash listed, ClipboardContent? stands, string why)
    {
        Assert.IsEmpty(listed.Clipboard.WrittenAgain, why);
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked, why);
        Assert.AreSame(stands, listed.Clipboard.Holds, why);
    }
}
