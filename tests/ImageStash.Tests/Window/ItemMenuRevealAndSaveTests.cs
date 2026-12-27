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

    [TestMethod]
    public async Task SaveACopyConfirmedOverAnotherItemsWatchedOpenWithCopyLeavesThatItemEditedLiveAndAcrossRestart()
    {
        using var listed = await ListedStash.Open();
        var itemA = await listed.Stash.ImportFixture("alpha", "still.png");
        var editedA = (await listed.Stash.SaveEdit(itemA, EditedItems.BlackBoxAndBox)).Value!;
        var itemB = await listed.Stash.ImportFixture("beta", "photo.jpg");
        await listed.Listing.Refresh();
        var originalAHash = OpenedWith.OriginalHash(listed.Stash, editedA.Id);
        var bytesB = File.ReadAllBytes(itemB.FilePath);

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, editedA, _ => { })).Succeeded);
        var watchedA = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);

        // Confirm Save a copy… of B over A's watched Open with… copy.
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(watchedA, OverwriteConfirmed: true));
        var savedCopy = await listed.ItemMenu.SaveACopy(null!, itemB, _ => { });
        Assert.IsTrue(savedCopy.Succeeded, savedCopy.Failure?.Sentence);
        CollectionAssert.AreEqual(bytesB, File.ReadAllBytes(watchedA), "Save a copy… wrote B's bytes to chosen path (G9)");

        // Wait for watcher + summon: A must stay edited with its original and layers untouched (G27).
        await listed.Summon();
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.Listing.Settled);
        var afterLive = (await listed.Stash.Store!.ForEdit(editedA.Id)).Value!;
        Assert.IsTrue(afterLive.Item.Edited, "A stays edited live after Save a copy… over its watched copy (G27)");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterLive.Layers);
        Assert.AreEqual(originalAHash, OpenedWith.OriginalHash(listed.Stash, editedA.Id));
        Assert.IsEmpty(listed.Notifications.Shown, "no adoption notification raised for ImageStash's own Save a copy…");

        // Restart: A must still stay edited and unadopted across restart (G27, G28).
        using var restarted = await listed.Restart();
        await Handing.Eventually(() => !restarted.OpenWith.Running && restarted.Listing.Settled);
        var afterRestart = (await restarted.Stash.Store!.ForEdit(editedA.Id)).Value!;
        Assert.IsTrue(afterRestart.Item.Edited, "A stays edited across restart");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterRestart.Layers);
        Assert.AreEqual(originalAHash, OpenedWith.OriginalHash(restarted.Stash, editedA.Id));
        Assert.IsEmpty(restarted.Notifications.Shown);

        // A subsequent genuine outside rewrite of A's watched copy must still adopt into A (G27).
        var outsideRewrite = MediaFixtures.DistinctPng(61, 10, 8);
        await OpenedWith.RewriteWhenFree(watchedA, outsideRewrite);
        await OpenedWith.Eventually(restarted, () => restarted.Notifications.Shown.Any(n => n.Text.StartsWith("Replaced ")));
        Assert.AreEqual(EditedItems.Hash(outsideRewrite), OpenedWith.OriginalHash(restarted.Stash, editedA.Id));
        Assert.IsFalse((await restarted.Stash.Store!.ForEdit(editedA.Id)).Value!.Item.Edited);
    }

    [TestMethod]
    public async Task FailedSaveACopyOverWatchedOpenWithCopySuppressesNothingForSubsequentOutsideRewrite()
    {
        using var listed = await ListedStash.Open();
        var itemA = await listed.Stash.ImportFixture("alpha", "still.png");
        var editedA = (await listed.Stash.SaveEdit(itemA, EditedItems.BlackBoxAndBox)).Value!;
        var itemB = await listed.Stash.ImportFixture("beta", "photo.jpg");
        await listed.Listing.Refresh();
        var bytesB = File.ReadAllBytes(itemB.FilePath);

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, editedA, _ => { })).Succeeded);
        var watchedA = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);

        // Unconfirmed overwrite fails without touching watchedA; also test a held-file failure with OverwriteConfirmed = true.
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(watchedA, OverwriteConfirmed: false));
        Assert.IsFalse((await listed.ItemMenu.SaveACopy(null!, itemB, _ => { })).Succeeded);

        using (new FileStream(watchedA, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(watchedA, OverwriteConfirmed: true));
            Assert.IsFalse((await listed.ItemMenu.SaveACopy(null!, itemB, _ => { })).Succeeded);
        }

        // Now an outside program writes the exact bytes of B to watchedA: must still be adopted into A!
        await OpenedWith.RewriteWhenFree(watchedA, bytesB);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Any(n => n.Text.StartsWith("Replaced ")));
        Assert.AreEqual(EditedItems.Hash(bytesB), OpenedWith.OriginalHash(listed.Stash, editedA.Id), "failed Save a copy… must never suppress a subsequent outside rewrite");
    }

    [TestMethod]
    public async Task SelfWriteCrashAfterMoveReconcilesAsUnchangedWhileCrashBeforeMoveAdoptsMatchingOutsideRewrite()
    {
        using var listed = await ListedStash.Open();
        var itemA = await listed.Stash.ImportFixture("alpha", "still.png");
        var editedA = (await listed.Stash.SaveEdit(itemA, EditedItems.BlackBoxAndBox)).Value!;
        var itemB = await listed.Stash.ImportFixture("beta", "photo.jpg");
        await listed.Listing.Refresh();
        var originalAHash = OpenedWith.OriginalHash(listed.Stash, editedA.Id);
        var bytesB = File.ReadAllBytes(itemB.FilePath);
        var shaB = EditedItems.Hash(bytesB);

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, editedA, _ => { })).Succeeded);
        var watchedA = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);

        // Case 1: Crash AFTER File.Move replaced watchedA with B, BEFORE Phase 2 updated SQLite (TempFile absent on disk).
        var beforeCrash = OpenedWith.Record(listed.Stash, editedA.Id)!;
        var afterMoveRecord = beforeCrash with { SelfWrite = new OpenWithSelfWriteRecord(shaB, ".imagestash-save-after.tmp") };
        listed.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", afterMoveRecord.Encode()), ("$id", editedA.Id));
        File.WriteAllBytes(watchedA, bytesB);

        using var afterMoveRestart = await listed.Restart();
        await Handing.Eventually(() => !afterMoveRestart.OpenWith.Running && afterMoveRestart.Listing.Settled);
        var afterMoveEdit = (await afterMoveRestart.Stash.Store!.ForEdit(editedA.Id)).Value!;
        Assert.IsTrue(afterMoveEdit.Item.Edited, "crash after File.Move keeps A edited (G27, G28)");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterMoveEdit.Layers);
        Assert.AreEqual(originalAHash, OpenedWith.OriginalHash(afterMoveRestart.Stash, editedA.Id));
        Assert.IsNull(OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)!.SelfWrite);
        Assert.IsEmpty(afterMoveRestart.Notifications.Shown);

        // Stop live background watching while exercising store-level classification/adoption states deterministically
        // (Dispose prevents Listing.Refresh() in Case 4 from re-arming the watcher before Case 6 restarts cleanly).
        afterMoveRestart.OpenWith.Dispose();

        // Case 2: Live Classify (without restart) with pre-Move SelfWrite + TempFile STILL on disk while an outside
        // rewrite writes matching bytes: must treat as outside rewrite, clear SelfWrite, delete TempFile, and adopt!
        var liveOutside = MediaFixtures.DistinctPng(72, 11, 8);
        var shaLiveOutside = EditedItems.Hash(liveOutside);
        var liveTempFile = ".imagestash-save-live.tmp";
        var liveTempPath = Path.Combine(Path.GetDirectoryName(watchedA)!, liveTempFile);
        File.WriteAllBytes(liveTempPath, liveOutside);
        var livePreMove = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)! with
        {
            SelfWrite = new OpenWithSelfWriteRecord(shaLiveOutside, liveTempFile),
        };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", livePreMove.Encode()), ("$id", editedA.Id));
        File.WriteAllBytes(watchedA, liveOutside);

        var liveClassified = await afterMoveRestart.Stash.Store!.ClassifyOpenWith(editedA.Id);
        Assert.IsTrue(liveClassified.Succeeded, liveClassified.Failure?.Sentence);
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, liveClassified.Value, "live pre-Move SelfWrite with TempFile on disk must not suppress matching outside rewrite");
        Assert.IsFalse(File.Exists(liveTempPath), "live classification cleans abandoned pre-Move staging file");
        Assert.IsNull(OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)!.SelfWrite);

        // Case 3: AdoptRewrite while Awaiting == true AND post-Move SelfWrite is still pending (Phase 2 DB update
        // refused): AdoptRewrite must reconcile SelfWrite as Unchanged instead of adopting B into A!
        var awaitingWithSelfWrite = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)! with
        {
            Awaiting = true,
            SelfWrite = new OpenWithSelfWriteRecord(shaB, ".imagestash-save-awaiting.tmp"),
        };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", awaitingWithSelfWrite.Encode()), ("$id", editedA.Id));
        File.WriteAllBytes(watchedA, bytesB);
        var adoptSelfWrite = await afterMoveRestart.Stash.Store.AdoptRewrite(editedA.Id);
        Assert.IsFalse(adoptSelfWrite.Succeeded, "AdoptRewrite must refuse adopting ImageStash's own post-Move self-write");
        Assert.AreEqual(ItemAdoption.NoRewrite, adoptSelfWrite.Failure!.Reason);
        Assert.IsTrue((await afterMoveRestart.Stash.Store.ForEdit(editedA.Id)).Value!.Item.Edited, "A stays edited");
        Assert.IsNull(OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)!.SelfWrite);
        Assert.IsFalse(OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)!.Awaiting);

        // Case 4: Save a copy… over A's watched copy while A's Delete is undoable, then Undo Delete: A stays edited!
        var deletedA = (await afterMoveRestart.Stash.Store.Delete([editedA.Id])).Single();
        Assert.IsTrue(deletedA.Succeeded);
        var bytesB2 = MediaFixtures.DistinctPng(74, 9, 9);
        var itemC = await afterMoveRestart.Stash.ImportPicture("gamma", "gamma.png", bytesB2);
        await afterMoveRestart.Listing.Refresh();
        afterMoveRestart.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(watchedA, OverwriteConfirmed: true));
        Assert.IsTrue((await afterMoveRestart.ItemMenu.SaveACopy(null!, itemC, _ => { })).Succeeded);
        Assert.IsTrue((await afterMoveRestart.Stash.Store.UndoDelete([deletedA.Value!])).Single().Succeeded);
        Assert.AreEqual(OpenWithCopy.Unchanged, (await afterMoveRestart.Stash.Store.ClassifyOpenWith(editedA.Id)).Value, "Save a copy… while Delete was undoable must coordinate with A's session");

        // Case 5: Post-Move crash where external editor rewrote watchedA BACK to its pre-save bytes before restart!
        var preSaveRecord = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)!;
        var postMoveBackToOld = preSaveRecord with { SelfWrite = new OpenWithSelfWriteRecord(shaB, ".imagestash-save-back.tmp") };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", postMoveBackToOld.Encode()), ("$id", editedA.Id));
        // watchedA still holds bytesB2 (which equals preSaveRecord.Sha256, differing from SelfWrite.Sha256 == shaB).
        Assert.AreEqual(OpenWithCopy.AwaitingAdoption, (await afterMoveRestart.Stash.Store.ClassifyOpenWith(editedA.Id)).Value, "external rewrite back to pre-save bytes after landed self-write must adopt (G27)");
        // Reset awaiting back to unchanged before testing restart Case 6.
        var cleanRecord = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)! with { Awaiting = false };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", cleanRecord.Encode()), ("$id", editedA.Id));

        // Case 5b: Second Save a copy… overwriting an unreconciled post-Move SelfWrite (from an earlier refused Phase 2
        // update) must fold the earlier landed hash before staging the new intent so a failed second move keeps A edited!
        var earlierLanded = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)! with
        {
            Sha256 = shaB,
            SelfWrite = new OpenWithSelfWriteRecord(EditedItems.Hash(bytesB2), ".imagestash-save-landed-prior.tmp"),
        };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", earlierLanded.Encode()), ("$id", editedA.Id));
        File.WriteAllBytes(watchedA, bytesB2);
        using (new FileStream(watchedA, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            afterMoveRestart.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(watchedA, OverwriteConfirmed: true));
            Assert.IsFalse((await afterMoveRestart.ItemMenu.SaveACopy(null!, itemB, _ => { })).Succeeded);
        }

        Assert.AreEqual(OpenWithCopy.Unchanged, (await afterMoveRestart.Stash.Store.ClassifyOpenWith(editedA.Id)).Value, "failed second Save a copy… preserves earlier landed SelfWrite hash as Unchanged");

        // Case 6: Crash BEFORE File.Move (TempFile STILL exists on disk) across restart while an outside program writes matching bytes!
        var outsideBytes = MediaFixtures.DistinctPng(73, 12, 9);
        var shaOutside = EditedItems.Hash(outsideBytes);
        var tempFile = ".imagestash-save-before.tmp";
        var tempPath = Path.Combine(Path.GetDirectoryName(watchedA)!, tempFile);
        File.WriteAllBytes(tempPath, outsideBytes);
        var beforeMoveRecord = OpenedWith.Record(afterMoveRestart.Stash, editedA.Id)! with
        {
            SelfWrite = new OpenWithSelfWriteRecord(shaOutside, tempFile),
        };
        afterMoveRestart.Stash.SqlWhileOpen("UPDATE items SET open_with_session = $s WHERE id = $id", ("$s", beforeMoveRecord.Encode()), ("$id", editedA.Id));
        File.WriteAllBytes(watchedA, outsideBytes);

        using var beforeMoveRestart = await afterMoveRestart.Restart();
        await Handing.Eventually(() => !beforeMoveRestart.OpenWith.Running && beforeMoveRestart.Listing.Settled);
        Assert.IsFalse(File.Exists(tempPath), "abandoned staging temp file is cleaned at restart");
        Assert.IsNull(OpenedWith.Record(beforeMoveRestart.Stash, editedA.Id)!.SelfWrite);
        Assert.AreEqual(EditedItems.Hash(outsideBytes), OpenedWith.OriginalHash(beforeMoveRestart.Stash, editedA.Id), "outside rewrite matching pre-Move SelfWrite must still adopt (G27)");
        Assert.IsFalse((await beforeMoveRestart.Stash.Store!.ForEdit(editedA.Id)).Value!.Item.Edited);
    }

    [TestMethod]
    public async Task SaveACopyConfirmedOverHardLinkToWatchedOpenWithCopyLeavesWatchedCopyAndItemUntouched()
    {
        using var listed = await ListedStash.Open();
        var itemA = await listed.Stash.ImportFixture("alpha", "still.png");
        var editedA = (await listed.Stash.SaveEdit(itemA, EditedItems.BlackBoxAndBox)).Value!;
        var itemB = await listed.Stash.ImportFixture("beta", "photo.jpg");
        await listed.Listing.Refresh();
        var originalAHash = OpenedWith.OriginalHash(listed.Stash, editedA.Id);
        var bytesB = File.ReadAllBytes(itemB.FilePath);

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, editedA, _ => { })).Succeeded);
        var watchedA = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);
        var watchedABytes = File.ReadAllBytes(watchedA);

        var outsideLink = listed.Stash.Outside("watched-hardlink.png");
        await CreateHardLink(outsideLink, watchedA);
        Assert.IsNull(new FileInfo(outsideLink).LinkTarget, "NTFS hard link has no LinkTarget");

        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(outsideLink, OverwriteConfirmed: true));
        var savedCopy = await listed.ItemMenu.SaveACopy(null!, itemB, _ => { });
        Assert.IsTrue(savedCopy.Succeeded, savedCopy.Failure?.Sentence);
        CollectionAssert.AreEqual(bytesB, File.ReadAllBytes(outsideLink), "Save a copy… writes B's bytes at chosen hard link path (G9)");
        CollectionAssert.AreEqual(watchedABytes, File.ReadAllBytes(watchedA), "watched Open with… copy is untouched after atomic unlink (G27)");
        Assert.IsEmpty(Directory.EnumerateFiles(Path.GetDirectoryName(outsideLink)!, ".imagestash-save-*"), "no staging temp files remain");

        await listed.Summon();
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.Listing.Settled);
        var afterLive = (await listed.Stash.Store!.ForEdit(editedA.Id)).Value!;
        Assert.IsTrue(afterLive.Item.Edited, "A stays edited live after Save a copy… onto hard link (G27)");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterLive.Layers);
        Assert.AreEqual(originalAHash, OpenedWith.OriginalHash(listed.Stash, editedA.Id));
        Assert.IsEmpty(listed.Notifications.Shown, "no false adoption notification raised");

        using var restarted = await listed.Restart();
        await Handing.Eventually(() => !restarted.OpenWith.Running && restarted.Listing.Settled);
        var afterRestart = (await restarted.Stash.Store!.ForEdit(editedA.Id)).Value!;
        Assert.IsTrue(afterRestart.Item.Edited, "A stays edited across restart");
        Assert.AreEqual(EditedItems.BlackBoxAndBox, afterRestart.Layers);
        Assert.AreEqual(originalAHash, OpenedWith.OriginalHash(restarted.Stash, editedA.Id));
        Assert.IsEmpty(restarted.Notifications.Shown);

        // A subsequent genuine outside rewrite of watchedA must still adopt into A (G27).
        var outsideRewrite = MediaFixtures.DistinctPng(62, 10, 8);
        await OpenedWith.RewriteWhenFree(watchedA, outsideRewrite);
        await OpenedWith.Eventually(restarted, () => restarted.Notifications.Shown.Any(n => n.Text.StartsWith("Replaced ")));
        Assert.AreEqual(EditedItems.Hash(outsideRewrite), OpenedWith.OriginalHash(restarted.Stash, editedA.Id));
        Assert.IsFalse((await restarted.Stash.Store!.ForEdit(editedA.Id)).Value!.Item.Edited);
    }

    [TestMethod]
    public async Task SaveACopyOverHardLinkToStashOriginalsNeverMutatesOriginals()
    {
        using var listed = await ListedStash.Open();
        var unedited = await listed.Stash.ImportFixture("unedited", "still.png");
        var toEdit = await listed.Stash.ImportFixture("edited", "still.webp");
        var edited = (await listed.Stash.SaveEdit(toEdit, EditedItems.BlackBoxAndBox)).Value!;
        var source = await listed.Stash.ImportFixture("source", "photo.jpg");
        await listed.Listing.Refresh();

        var uneditedBytes = File.ReadAllBytes(unedited.FilePath);
        var editedOriginalPath = Directory.EnumerateFiles(listed.Stash.Folder.Originals).Single();
        var editedOriginalBytes = File.ReadAllBytes(editedOriginalPath);
        var sourceBytes = File.ReadAllBytes(source.FilePath);

        // 1. Confirmed overwrite onto hard link to unedited stash original.
        var linkUnedited = listed.Stash.Outside("hl-unedited.png");
        await CreateHardLink(linkUnedited, unedited.FilePath);
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(linkUnedited, OverwriteConfirmed: true));
        var saved1 = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
        Assert.IsTrue(saved1.Succeeded, saved1.Failure?.Sentence);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(linkUnedited));
        CollectionAssert.AreEqual(uneditedBytes, File.ReadAllBytes(unedited.FilePath), "unedited stash original must stay untouched (G29, R3)");

        // 2. Confirmed overwrite onto hard link to edited item's file in originals\.
        var linkEditedOriginal = listed.Stash.Outside("hl-edited-orig.webp");
        await CreateHardLink(linkEditedOriginal, editedOriginalPath);
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(linkEditedOriginal, OverwriteConfirmed: true));
        var saved2 = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
        Assert.IsTrue(saved2.Succeeded, saved2.Failure?.Sentence);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(linkEditedOriginal));
        CollectionAssert.AreEqual(editedOriginalBytes, File.ReadAllBytes(editedOriginalPath), "edited item's original must stay untouched (G29, R3)");

        // 3. Confirmed overwrite onto hard link to source's own stash file (self-copy through hard link).
        var linkSelf = listed.Stash.Outside("hl-self.jpg");
        await CreateHardLink(linkSelf, source.FilePath);
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(linkSelf, OverwriteConfirmed: true));
        var saved3 = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
        Assert.IsTrue(saved3.Succeeded, saved3.Failure?.Sentence);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(linkSelf));
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(source.FilePath), "source's own stash original must stay untouched (G29, R3)");

        // 4. Confirmed overwrite via \\?\-prefixed path onto hard link to unedited stash original.
        var linkExtended = listed.Stash.Outside("hl-extended.png");
        await CreateHardLink(linkExtended, unedited.FilePath);
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(@"\\?\" + linkExtended, OverwriteConfirmed: true));
        var saved4 = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
        Assert.IsTrue(saved4.Succeeded, saved4.Failure?.Sentence);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(linkExtended));
        CollectionAssert.AreEqual(uneditedBytes, File.ReadAllBytes(unedited.FilePath), "stash original stays untouched under \\\\?\\ path (G29, R3)");

        // 5. Unconfirmed overwrite onto hard link refuses without touching either link or original.
        var linkUnconfirmed = listed.Stash.Outside("hl-unconfirmed.png");
        await CreateHardLink(linkUnconfirmed, unedited.FilePath);
        listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(linkUnconfirmed, OverwriteConfirmed: false));
        var refused = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
        Assert.IsFalse(refused.Succeeded, "unconfirmed overwrite onto hard link must fail (G9)");
        CollectionAssert.AreEqual(uneditedBytes, File.ReadAllBytes(linkUnconfirmed));
        CollectionAssert.AreEqual(uneditedBytes, File.ReadAllBytes(unedited.FilePath));

        // 6. Held destination fails by name and removes its staging file cleanly; a held temp file reports its cleanup failure.
        var heldTarget = listed.Stash.Outside("hl-held.png");
        File.WriteAllBytes(heldTarget, [4, 5, 6]);
        using (new FileStream(heldTarget, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            listed.Dialogs.SaveChoiceAnswer = () => Task.FromResult<SavedFileChoice?>(new SavedFileChoice(heldTarget, OverwriteConfirmed: true));
            var heldFailure = await listed.ItemMenu.SaveACopy(null!, source, _ => { });
            Assert.IsFalse(heldFailure.Succeeded);
            Assert.AreEqual(ImageStash.Files.HeldFileRetry.HeldReason, heldFailure.Failure!.Reason);
            Assert.IsFalse(SaveACopyFile.DiscardTemp(heldTarget, TestStash.ShortRetry).Succeeded, "held staging cleanup reports failure instead of succeeding silently");
        }

        Assert.IsEmpty(Directory.EnumerateFiles(Path.GetDirectoryName(linkUnedited)!, ".imagestash-save-*"), "no staging temp files remain");
        Assert.IsTrue((await listed.Stash.Store!.ForEdit(edited.Id)).Succeeded);
    }

    private static async Task CreateHardLink(string linkPath, string targetPath)
    {
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        })!;
        await mklink.WaitForExitAsync();
        Assert.AreEqual(0, mklink.ExitCode, $"mklink /H failed: {await mklink.StandardError.ReadToEndAsync()}");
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
