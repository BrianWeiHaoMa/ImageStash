using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using Microsoft.Data.Sqlite;

namespace ImageStash.Tests.Window;

/// <summary>
/// G9, G29, G30, G35, G36: <see cref="ItemMenu.RevealInExplorer"/> re-confirms the live finished-picture path from
/// <see cref="Listing.Store"/> across Rename, Save, <c>Move…</c> store switches, <see cref="Listing.Replacements"/>,
/// deletion (including during <see cref="Preview"/>'s draft wait), and unreadable stores; <see cref="MoveFolders"/> and
/// <see cref="ItemMenu.SaveACopy"/> compare <c>\\?\</c>-prefixed extended paths consistently while keeping trailing-dot
/// folders distinct; and <see cref="ItemMenu.SaveACopy"/> overwrites an existing file only when the save dialog itself
/// reported <see cref="SavedFileChoice.OverwriteConfirmed"/>.
/// </summary>
[TestClass]
public sealed class ItemMenuRevealAndSaveTests
{
    [TestMethod]
    public async Task RevealInExplorerRevealsUpdatedPathAfterRenameAndSave()
    {
        using var listed = await ListedStash.Open();
        var original = await listed.Stash.ImportFixture("still", "still.webp");
        await listed.Listing.Refresh();

        var renamed = await listed.Stash.Store!.Rename(original, "renamed");
        Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);

        // Pass the stale menu-open snapshot captured before Rename.
        var afterRename = await listed.ItemMenu.RevealInExplorer(original);
        Assert.IsTrue(afterRename.Succeeded, afterRename.Failure?.Sentence);
        Assert.AreEqual(renamed.Value!.FilePath, listed.Dialogs.Revealed.Single(), "Reveal uses the renamed file, not the stale menu-open path (G9)");

        // Edit the WebP so its finished picture becomes a PNG, changing FilePath again.
        var saved = await listed.Stash.SaveEdit(renamed.Value, EditedItems.BlackBoxAndBox);
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);

        var afterSave = await listed.ItemMenu.RevealInExplorer(original);
        Assert.IsTrue(afterSave.Succeeded, afterSave.Failure?.Sentence);
        Assert.AreEqual(saved.Value!.FilePath, listed.Dialogs.Revealed[1], "Reveal uses the saved finished picture's path (G9)");
    }

    [TestMethod]
    public async Task RevealInExplorerRevealsMovedPathAfterMoveSwitchesStoreWithoutIncrementingReplacements()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();
        var replacementsBefore = listed.Listing.Replacements;

        var destination = Directory.CreateDirectory(listed.Stash.Outside("moved stash")).FullName;
        var keeper = MovingStash.Keeper(listed.Stash, []);
        var moved = await listed.Stash.Store!.Move(keeper, destination);
        Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);

        var reopened = await StashStore.Open(destination, listed.Stash.RecycleBin, TestStash.ShortRetry, listed.Stash.Clock);
        Assert.IsNotNull(reopened.Store);
        using var movedStore = reopened.Store!;

        // Move… swaps Listing.Store without incrementing Replacements.
        await listed.Listing.StashMoved(movedStore);
        Assert.AreEqual(replacementsBefore, listed.Listing.Replacements);

        // Pass the stale pre-Move snapshot.
        var revealed = await listed.ItemMenu.RevealInExplorer(item);

        Assert.IsTrue(revealed.Succeeded, revealed.Failure?.Sentence);
        Assert.AreEqual(Path.Combine(destination, item.FileName), listed.Dialogs.Revealed.Single(), "Reveal follows Move… to the new stash folder (G9, G30)");
    }

    [TestMethod]
    public async Task RevealInExplorerRereadsFromSwitchedMoveStoreWhenStoreSwapsMidRead()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();

        // A second store at a moved folder holding the same item ID (as Move… leaves it).
        using var movedStash = new TestStash();
        await movedStash.OpenCleanly();
        var movedItem = await movedStash.ImportFixture("photo", "photo.jpg");
        Assert.AreEqual(item.Id, movedItem.Id);

        // Hold an exclusive SQLite lock on the original store so RevealInExplorer's async store.Item read is guaranteed
        // in flight when Listing.Store switches via StashMoved (Replacements unchanged).
        using var locked = LockStore(listed.Stash.Folder.StoreFile);
        var revealing = listed.ItemMenu.RevealInExplorer(item);
        Assert.IsFalse(revealing.IsCompleted, "store.Item must wait on the exclusive SQLite lock");
        await listed.Listing.StashMoved(movedStash.Store!);
        locked.Dispose();

        var revealed = await revealing;

        Assert.IsTrue(revealed.Succeeded, revealed.Failure?.Sentence);
        Assert.AreEqual(movedItem.FilePath, listed.Dialogs.Revealed.Single(), "Reveal retries on the switched Move… store instead of revealing the old folder (G9, G30)");
    }

    [TestMethod]
    public async Task RevealInExplorerRefusesWhenStashWasReplacedDuringRead()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();

        using var replacement = new TestStash();
        await replacement.OpenCleanly();
        await replacement.ImportFixture("other", "still.png");

        using var locked = LockStore(listed.Stash.Folder.StoreFile);
        var revealing = listed.ItemMenu.RevealInExplorer(item);
        Assert.IsFalse(revealing.IsCompleted, "store.Item must wait on the exclusive SQLite lock");
        listed.Listing.StashReplaced();
        await listed.Listing.StashOpened(replacement.Store!);
        locked.Dispose();

        var outcome = await revealing;

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsTrue(outcome.Failure!.Refused);
        Assert.AreEqual((ItemMenu.RevealAct, Listing.ReplacedSinceReason), (outcome.Failure.Action, outcome.Failure.Reason));
        Assert.IsEmpty(listed.Dialogs.Revealed, "must not reveal a file from a replaced stash (G36)");
        Assert.AreEqual(outcome.Failure.Sentence, listed.Notices.Shown.Single().Text);
    }

    [TestMethod]
    public async Task RevealInExplorerRefusesWhenItemWasDeletedBeforeReveal()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();

        var deleted = (await listed.Stash.Store!.Delete([item.Id])).Single();
        Assert.IsTrue(deleted.Succeeded, deleted.Failure?.Sentence);

        var outcome = await listed.ItemMenu.RevealInExplorer(item);

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsTrue(outcome.Failure!.Refused);
        Assert.AreEqual((ItemMenu.RevealAct, ItemFactChange.NotInStash), (outcome.Failure.Action, outcome.Failure.Reason));
        Assert.IsEmpty(listed.Dialogs.Revealed);
        Assert.AreEqual(outcome.Failure.Sentence, listed.Notices.Shown.Single().Text);
    }

    [TestMethod]
    public async Task RevealInExplorerNamesFailureWhenStoreCannotBeRead()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();
        listed.Stash.Store!.Dispose();

        var outcome = await listed.ItemMenu.RevealInExplorer(item);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(ItemMenu.RevealAct, outcome.Failure!.Action);
        Assert.IsEmpty(listed.Dialogs.Revealed);
        Assert.AreEqual(outcome.Failure.Sentence, listed.Notices.Shown.Single().Text);
    }

    [TestMethod]
    public async Task PreviewRevealRefusesByNameWhenItemIsDeletedDuringDraftWait()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();

        Outcome? outcome = null;
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            await host.OpenPreview(item);

            // Hold the item's file so the preview's rename draft commit waits on StoreThread, then delete the item
            // while Reveal is queued in Preview.OnItem behind that draft commit.
            using var held = TestStash.Hold(item.FilePath);
            host.FocusNameField();
            host.NameBox.Text = "renamed";
            var committed = host.Preview.CommitDraft();
            Assert.IsNotNull(committed);

            var revealing = host.Preview.FromMenu(ItemMenuAction.Reveal);
            var deleting = listed.Stash.Store!.Delete([item.Id]);
            held.Dispose();

            await committed;
            await deleting;
            await listed.Listing.Refresh();
            outcome = await revealing;
        }));

        Assert.IsNotNull(outcome);
        Assert.IsFalse(outcome.Succeeded, "Preview.OnItem must not swallow a missing-item refusal as Outcome.Done");
        Assert.IsTrue(outcome.Failure!.Refused);
        Assert.AreEqual((ItemMenu.RevealAct, ItemFactChange.NotInStash), (outcome.Failure.Action, outcome.Failure.Reason));
        Assert.IsEmpty(listed.Dialogs.Revealed);
    }

    [TestMethod]
    public async Task SaveACopyRefusesToOverwriteExistingFileWhenDialogDidNotConfirmAndOverwritesWhenConfirmed()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();
        var chosen = listed.Stash.Outside("existing.jpg");
        File.WriteAllBytes(chosen, [7, 8, 9]);

        // Dialog reports OverwriteConfirmed == false (e.g. file appeared externally after dialog acceptance).
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(chosen, OverwriteConfirmed: false));
        var refused = await listed.ItemMenu.SaveACopy(null!, item, _ => { });

        Assert.IsFalse(refused.Succeeded, "must not overwrite an existing file when dialog did not confirm (G9)");
        Assert.AreEqual((ItemMenu.SaveACopyAction, "existing.jpg"), (refused.Failure!.Action, refused.Failure.Subject));
        CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, File.ReadAllBytes(chosen), "existing file stays untouched");

        // Dialog reports OverwriteConfirmed == true: overwrites the file.
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(chosen, OverwriteConfirmed: true));
        var overwritten = await listed.ItemMenu.SaveACopy(null!, item, _ => { });

        Assert.IsTrue(overwritten.Succeeded, overwritten.Failure?.Sentence);
        CollectionAssert.AreEqual(File.ReadAllBytes(item.FilePath), File.ReadAllBytes(chosen));
    }

    [TestMethod]
    public async Task ExtendedPrefixPathsMatchConventionalStashPathsWhileKeepingTrailingDotFoldersDistinct()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("photo", "photo.jpg");
        await listed.Listing.Refresh();

        var root = listed.Stash.Folder.Root;
        var extendedRoot = @"\\?\" + root;
        var extendedInside = Path.Combine(extendedRoot, "copy.jpg");

        Assert.IsTrue(MoveFolders.Same(extendedRoot, root), "Same matches \\\\?\\ and conventional spellings");
        Assert.IsTrue(MoveFolders.Inside(extendedInside, root), "Inside matches \\\\?\\ child under conventional root");
        Assert.IsTrue(MoveFolders.Inside(Path.Combine(root, "copy.jpg"), extendedRoot), "Inside matches conventional child under \\\\?\\ root");
        Assert.IsTrue(MoveFolders.Same(@"\\?\UNC\server\share\stash", @"\\server\share\stash"), "Same matches \\\\?\\UNC\\ and conventional UNC spellings");
        Assert.IsTrue(MoveFolders.Inside(@"\\?\UNC\server\share\stash\a.png", @"\\server\share\stash"), "Inside matches \\\\?\\UNC\\ child under UNC root");
        Assert.IsFalse(MoveFolders.Same(@"\\?\C:\Copies.", @"C:\Copies"), "literal trailing-dot folder stays distinct from dotless folder");
        Assert.IsFalse(MoveFolders.Inside(@"\\?\C:\Copies.\cat.png", @"C:\Copies"), "file in trailing-dot folder is not inside dotless folder");

        // SaveACopy refuses a \\?\-prefixed path pointing inside the stash folder (G9, G29).
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(extendedInside, OverwriteConfirmed: false));
        var refused = await listed.ItemMenu.SaveACopy(null!, item, _ => { });

        Assert.IsFalse(refused.Succeeded, "SaveACopy must refuse \\\\?\\-prefixed path inside the stash folder");
        Assert.IsTrue(refused.Failure!.Refused);
        StringAssert.Contains(refused.Failure.Reason, "stash folder");
        Assert.IsFalse(File.Exists(Path.Combine(root, "copy.jpg")));
    }

    /// <summary>Holds an exclusive SQLite lock on <paramref name="storeFile"/> so a store read stays in flight deterministically.</summary>
    private static SqliteConnection LockStore(string storeFile)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = storeFile,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var begin = connection.CreateCommand();
        begin.CommandText = "BEGIN EXCLUSIVE;";
        begin.ExecuteNonQuery();
        return connection;
    }
}
