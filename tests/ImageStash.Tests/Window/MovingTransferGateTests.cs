using Avalonia;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Whole-stash transfer wait-gates and post-await guards (G2, G3, G8, G10, G12, G13, G16, G27, G29, G30, G35, G36):
/// in-flight notice/import/adoption Undos and primary/secondary notification Finishing callbacks hold
/// <see cref="Moving.WaitUntilNothingIsInTheWay"/> after their notices leave <see cref="Notices.Shown"/>;
/// <see cref="Transferring.ConfirmImport"/> recounts after in-flight Undos settle; <see cref="Handoff.DragOut"/>
/// clears <c>ownDrag</c> before hiding the flyout while keeping the transfer wait-gate active through <c>Recorded</c>
/// and guarding against replacement; and <see cref="Import"/> / <see cref="ClipboardPaste"/> recheck refusal and
/// issuing <c>(store, replacements)</c> after async waits without triggering <see cref="QuitGuard"/> during Undo.
/// </summary>
[TestClass]
public sealed class MovingTransferGateTests
{
    private static readonly Display SecondaryDisplay = new(new PixelRect(1920, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1040), 1.0, IsPrimary: false);

    [TestMethod]
    public async Task MovingWaitsForInFlightImportUndoWithoutTriggeringQuitGuard()
    {
        using var listed = await ListedStash.Open();
        var file = listed.Stash.Source("dropped.png", MediaFixtures.Bytes("still.png"));
        var results = await listed.Import.Drop(ListedStash.Contents([file]));
        Assert.HasCount(1, results);
        Assert.AreEqual(ImportResultKind.Added, results[0].Result);
        var notice = listed.Notices.Shown.Single();
        Assert.IsTrue(listed.Notices.OffersUndo(notice));

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        listed.Stash.RecycleBin.BeforeEach = _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        };

        var quitCalled = false;
        var quitGuard = new QuitGuard(listed.Notices, listed.Editing, listed.Import, listed.RecordClip, () => { }, () => quitCalled = true);

        var undoing = listed.Turns.Act(() => listed.Notices.Undo(notice));
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "Import.Undo reached RecycleBin");
            Assert.IsFalse(listed.Notices.OffersUndo(notice), "the notice left Shown before UndoAction completed");
            Assert.IsTrue(listed.Notices.RunningUndo, "Notices tracks the in-flight Undo callback");
            Assert.IsTrue(listed.Import.Undoing, "Import tracks its Undo separately for transfer wait-gates");
            Assert.IsNull(listed.Import.Busy, "Import.Undo must not mark Import as adding files (G3)");

            quitGuard.Request();
            Assert.IsTrue(quitCalled, "QuitGuard must not warn during Import.Undo (G3)");

            var waitingWords = new List<string>();
            var waiting = listed.Moving.WaitUntilNothingIsInTheWay(waitingWords.Add);
            await Handing.Eventually(() => waitingWords.Count > 0);
            Assert.IsFalse(waiting.IsCompleted, "Moving must wait until in-flight Import.Undo finishes");

            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.IsFalse(listed.Notices.RunningUndo);
        Assert.IsFalse(listed.Import.Undoing);
        Assert.IsEmpty(await listed.Stash.All());
    }

    [TestMethod]
    public async Task ImportUndoSerializesUnderOneBatchAtATimeAndQueuedDropRefusesAcrossTransferAndReplacement()
    {
        using var listed = await ListedStash.Open();
        var first = listed.Stash.Source("first.png", MediaFixtures.Bytes("still.png"));
        await listed.Import.Drop(ListedStash.Contents([first]));
        var notice = listed.Notices.Shown.Single();

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        listed.Stash.RecycleBin.BeforeEach = _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        };

        var second = listed.Stash.Source("second.png", MediaFixtures.Bytes("transparent.png"));

        var undoing = listed.Turns.Act(() => listed.Notices.Undo(notice));
        Task<IReadOnlyList<ImportedFile>> queuedTransferDrop;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
            queuedTransferDrop = listed.Import.Drop(ListedStash.Contents([second]));

            // While the drop waits on oneBatchAtATime behind Import.Undo, a transfer is asked.
            listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
            var transferResult = await queuedTransferDrop.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsEmpty(transferResult, "queued drop refused once a transfer started");
            Assert.IsTrue(listed.Notices.Shown.Any(n => n.Text == Failure.Refusal(Import.Action, "second.png", MoveReasons.InProgress).Sentence));
        }
        finally
        {
            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
        }

        listed.Listing.WholeStashActAsked = null;
        Assert.IsEmpty(await listed.Stash.All(), "queued drop did not add to the stash");

        // Now verify a queued drop behind a running Undo/batch is refused when stash replacement completes.
        var fourth = listed.Stash.Source("fourth.png", MediaFixtures.Bytes("still.png"));
        await listed.Import.Drop(ListedStash.Contents([fourth]));
        var notice2 = listed.Notices.Shown.Last(listed.Notices.OffersUndo);
        entered.Reset();
        release.Reset();

        var undoing2 = listed.Turns.Act(() => listed.Notices.Undo(notice2));
        Task<IReadOnlyList<ImportedFile>> dropAcrossReplacement;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
            dropAcrossReplacement = listed.Import.Drop(ListedStash.Contents([listed.Stash.Source("fifth.png", MediaFixtures.Bytes("transparent.png"))]));
            listed.Listing.StashReplaced();
            release.Set();
            await undoing2.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            await undoing2.WaitAsync(TimeSpan.FromSeconds(10));
        }

        var afterReplacement = await dropAcrossReplacement.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsEmpty(afterReplacement, "queued drop across replacement must not add to the new stash");
        Assert.IsTrue(listed.Notices.Shown.Any(n => n.Text == Failure.Refusal(Import.Action, "fifth.png", Listing.ReplacedSinceReason).Sentence));
    }

    [TestMethod]
    public async Task MovingWaitsForInFlightAdoptionUndoAndSecondaryStackFinishing()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("cat", "still.png");
        var adopted = await AdoptPicture(listed, item, MediaFixtures.Bytes("transparent.png"));

        var adoptionNotice = listed.Notifications.Shown.Single(listed.Notifications.OffersUndo);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        listed.Stash.RecycleBin.BeforeEach = _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        };

        var undoing = listed.Turns.Act(() => listed.Notifications.Undo(adoptionNotice));
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "AdoptionNotifications.Undo reached RecycleBin");
            Assert.IsFalse(listed.Notifications.OffersUndo(adoptionNotice), "notification left Shown before Undo completed");
            Assert.IsTrue(listed.Stacks.RunningUndo, "NotificationStacks tracks in-flight Undo");
            Assert.IsTrue(listed.OpenWith.Running, "OpenWith.Running covers AdoptionNotifications.Undo");

            var waitingWords = new List<string>();
            var waiting = listed.Moving.WaitUntilNothingIsInTheWay(waitingWords.Add);
            await Handing.Eventually(() => waitingWords.Count > 0);
            Assert.IsFalse(waiting.IsCompleted, "Moving must wait until AdoptionNotifications.Undo completes");

            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.IsFalse(listed.Stacks.RunningUndo);
        Assert.IsFalse(listed.OpenWith.Running);
        Assert.AreEqual(item.Id, adopted.Id);

        // Secondary display stack Finishing callback must also hold Moving.WaitUntilNothingIsInTheWay.
        var secondary = listed.Stacks.On(SecondaryDisplay);
        var finishGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondaryNotice = secondary.Raise("Secondary notice", left: () => finishGate.Task);
        secondary.Close(secondaryNotice);

        Assert.IsEmpty(secondary.Shown);
        Assert.IsTrue(listed.Stacks.Finishing, "NotificationStacks aggregates Finishing across secondary stacks");

        var secondaryWaitingWords = new List<string>();
        var secondaryWaiting = listed.Moving.WaitUntilNothingIsInTheWay(secondaryWaitingWords.Add);
        await Handing.Eventually(() => secondaryWaitingWords.Count > 0);
        Assert.IsFalse(secondaryWaiting.IsCompleted, "Moving must wait for secondary stack Finishing");

        finishGate.SetResult();
        await secondaryWaiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(listed.Stacks.Finishing);
    }

    [TestMethod]
    public async Task AdoptionExpireAcrossStashReplacementDoesNotTouchReplacedStoreOrRaiseSpuriousFailure()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("cat", "still.png");
        await AdoptPicture(listed, item, MediaFixtures.Bytes("transparent.png"));
        var adoptionNotice = listed.Notifications.Shown.Single(listed.Notifications.OffersUndo);

        var archive = await ExportedStash.Of(listed.Stash.Outside("replacement.zip"), null, "brand-new");
        // Replace the stash directly (simulating a stale notification expiring after replacement).
        var recycledBefore = listed.Stash.RecycleBin.Asked.Count;
        listed.Listing.StashReplaced();
        listed.Notifications.Close(adoptionNotice);
        await Handing.Eventually(() => !listed.Stacks.Finishing && !listed.OpenWith.Running);

        Assert.IsFalse(listed.Notifications.Shown.Any(n => n.NamesAProblem), "stale expiry after replacement raises no spurious failure");
        Assert.HasCount(recycledBefore, listed.Stash.RecycleBin.Asked, "stale expiry after replacement must not call ExpireAdoption");
        Assert.IsTrue(File.Exists(archive));
    }

    [TestMethod]
    public async Task ConfirmImportRefusesInvalidArchiveBeforeExpiringHiddenDeleteUndo()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var archive = await ExportedStash.Of(listed.Stash.Outside("export.zip"), null, "imported-one");
        var page = await listed.Offered(archive);

        Assert.IsTrue((await listed.Deletion.Delete([cat])).Succeeded);
        var deleteNotice = listed.Notices.Shown.Single(listed.Notices.OffersUndo);
        listed.WindowShowing.Seen(visible: false, minimised: false);
        File.WriteAllText(archive, "not a valid zip");

        var refused = await page.ConfirmImport();

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "export.zip", TransferReasons.NotAnExport), refused.Failure);
        Assert.IsTrue(listed.Notices.OffersUndo(deleteNotice), "invalid archive must be refused without expiring hidden Delete Undo (G16, G36)");
        Assert.IsFalse(deleteNotice.TimeEnded);
    }

    [TestMethod]
    public async Task ConfirmImportRecountsAfterInFlightImportUndoSettlesAndPreservesExpectation()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("existing", "still.png");
        var dropped = listed.Stash.Source("dropped.png", MediaFixtures.Bytes("transparent.png"));
        await listed.Import.Drop(ListedStash.Contents([dropped]));
        var undoNotice = listed.Notices.Shown.Single(listed.Notices.OffersUndo);

        var archive = await ExportedStash.Of(listed.Stash.Outside("export.zip"), null, "imported-one");
        var page = await listed.Offered(archive);
        Assert.IsNotNull(listed.Transferring.Offer);
        var originalFingerprint = listed.Transferring.Offer!.Fingerprint;
        Assert.AreEqual(2, listed.Transferring.Offer.CurrentItems);

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        listed.Stash.RecycleBin.BeforeEach = _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        };

        var undoing = listed.Turns.Act(() => listed.Notices.Undo(undoNotice));
        Task<Outcome> confirming;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "Import.Undo paused in RecycleBin");
            confirming = listed.Turns.Act(page.ConfirmImport);
            await Handing.Eventually(() => listed.Turns.Act(() => page.ImportLine?.StartsWith("Waiting for ") == true));
            Assert.IsFalse(confirming.IsCompleted, "ConfirmImport must wait for in-flight Import.Undo before recounting");
            Assert.IsFalse(listed.Listing.WholeStashActBegun, "handoffs remain runnable while waiting");

            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            await undoing.WaitAsync(TimeSpan.FromSeconds(10));
        }

        var turnedAway = await confirming.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.IsTrue(turnedAway.Succeeded, turnedAway.Failure?.Sentence);
        Assert.IsNotNull(listed.Transferring.Offer, "ConfirmImport re-offers when in-flight Undo changed the item count");
        Assert.AreEqual(1, listed.Transferring.Offer!.CurrentItems, "recounted after Undo settled");
        Assert.AreEqual(originalFingerprint, listed.Transferring.Offer.Fingerprint, "archive fingerprint expectation preserved");
        CollectionAssert.AreEqual(new[] { "existing" }, (await listed.Stash.All()).Select(i => i.Name).ToList(), "stash was not replaced under stale count");

        // Confirming again with the updated count now replaces the stash.
        listed.Stash.RecycleBin.BeforeEach = null;
        var replaced = await listed.Turns.Act(page.ConfirmImport);
        Assert.IsTrue(replaced.Succeeded, replaced.Failure?.Sentence);
        CollectionAssert.AreEqual(new[] { "imported-one" }, (await listed.Stash.All()).Select(i => i.Name).ToList());
    }

    [TestMethod]
    public async Task DragOutHidesFlyoutBeforeRecordedCompletesWhileHoldingTransferWaitGateAndGuardingReplacement()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        var ownDrag = false;
        bool? ownDragAtHide = null;
        var flyoutHidden = false;
        var dragGate = new TaskCompletionSource<Outcome<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hide = new PasteHide(() =>
        {
            ownDragAtHide = ownDrag;
            // Mirrors Summon.FlyoutHides: hides only once ownDrag is cleared (G2).
            if (!ownDrag)
            {
                flyoutHidden = true;
            }

            return flyoutHidden;
        });

        var dragging = listed.Handoff.DragOut([cat], _ => dragGate.Task, active => ownDrag = active, () => { }, hide);
        Assert.IsTrue(ownDrag);
        Assert.IsTrue(listed.Handoff.Dragging);

        // Hold the store so RecordUses pauses after the drag lands and hide.Hide() runs.
        using (listed.Stash.HoldStore())
        {
            dragGate.SetResult(Outcome<bool>.Of(true));
            await Handing.Eventually(() => ownDragAtHide is not null);
            Assert.IsFalse(ownDragAtHide!.Value, "ownDrag must be cleared before hide.Hide() so the flyout hides (G2)");
            Assert.IsTrue(flyoutHidden, "flyout hid as soon as the drag landed (G2)");
            Assert.IsTrue(listed.Handoff.Dragging, "transfer wait-gate stays active while Recorded runs (G10, G30, G36)");

            var waitingWords = new List<string>();
            var waiting = listed.Moving.WaitUntilNothingIsInTheWay(waitingWords.Add);
            await Handing.Eventually(() => waitingWords.Count > 0);
            Assert.IsFalse(waiting.IsCompleted, "Moving waits until DragOut's Recorded finishes");
        }

        var outcome = await dragging.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.IsFalse(listed.Handoff.Dragging);
        Assert.AreEqual(1, listed.Uses(), "use was recorded");

        // Now verify that if the stash is withdrawn/replaced before Recorded runs, neither RecordUses nor StartClean touches the new store.
        using var freshStash = new TestStash();
        await freshStash.OpenCleanly();
        var freshItem = await freshStash.ImportFixture("fresh", "transparent.png");
        Assert.AreEqual(cat.Id, freshItem.Id, "reused ID in replaced stash");
        await listed.Listing.ShowScope(Scope.All);

        var dragGate2 = new TaskCompletionSource<Outcome<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hideReplacing = new PasteHide(() =>
        {
            listed.Listing.StashReplaced();
            _ = listed.Listing.StashOpened(freshStash.Store!);
            return true;
        });
        var drag2 = listed.Handoff.DragOut([cat], _ => dragGate2.Task, _ => { }, () => { }, hideReplacing);
        dragGate2.SetResult(Outcome<bool>.Of(true));
        var outcome2 = await drag2.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(outcome2.Succeeded, outcome2.Failure?.Sentence);
        Assert.IsFalse(listed.Handoff.Dragging);
        Assert.AreEqual(0, (await freshStash.Store!.UseHistory(freshItem.Id)).Value!.Count, "no spurious use recorded on replaced stash's reused ID");
        Assert.AreEqual(Scope.All, listed.Listing.Scope, "StartClean did not reset the replaced stash's scope");
    }

    [TestMethod]
    public async Task ClipboardPasteRechecksTransferAndReplacementAfterReadOnceWhilePreservingTextPaste()
    {
        using var listed = await ListedStash.Open();
        var png = MediaFixtures.Bytes("transparent.png");

        // 1. Transfer starts while ClipboardPaste awaits ReadOnce() for an image.
        var readGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Clipboard.HoldRead = readGate.Task;
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], png, null, false));

        var pastingImage = listed.Paste.Paste();
        Assert.IsNotNull(listed.Paste.Busy);
        listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
        readGate.SetResult();
        await pastingImage.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsEmpty(await listed.Stash.All(), "image paste refused when transfer started during ReadOnce()");
        Assert.IsTrue(listed.Notices.Shown.Any(n => n.Text == Failure.Refusal(Import.Action, "the clipboard", MoveReasons.InProgress).Sentence));
        listed.Listing.WholeStashActAsked = null;

        // 2. Stash replacement completes while ClipboardPaste awaits ReadOnce() for files.
        var sourceFile = listed.Stash.Source("pasted.png", MediaFixtures.Bytes("still.png"));
        var readGate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Clipboard.HoldRead = readGate2.Task;
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([new DroppedItem("pasted.png", sourceFile, null, IsFolder: false)], null, null, false));

        var pastingFiles = listed.Paste.Paste();
        listed.Listing.StashReplaced();
        readGate2.SetResult();
        await pastingFiles.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsEmpty(await listed.Stash.All(), "file paste refused when stash was replaced during ReadOnce()");
        Assert.IsTrue(listed.Notices.Shown.Any(n => n.Text == Failure.Refusal(Import.Action, "the clipboard", Listing.ReplacedSinceReason).Sentence));

        // 3. Text paste into a field still works even when a transfer starts during ReadOnce() (G13).
        var readGate3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Clipboard.HoldRead = readGate3.Task;
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], null, null, false, Text: "funny cat"));

        string? pastedText = null;
        var pastingText = listed.Paste.Paste(words => pastedText = words);
        listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
        readGate3.SetResult();
        await pastingText.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual("funny cat", pastedText, "text paste into a field still succeeds during a transfer (G13)");
        listed.Listing.WholeStashActAsked = null;
    }

    private static async Task<StashItem> AdoptPicture(ListedStash listed, StashItem item, byte[] replacementBytes)
    {
        listed.Dialogs.OpenWithAnswer = () =>
        {
            var copy = listed.Dialogs.OpenedWith.Last();
            File.WriteAllBytes(copy, replacementBytes);
            return Task.FromResult(Outcome.Done);
        };

        var opened = await listed.OpenWith.Begin(null!, item, _ => { });
        Assert.IsTrue(opened.Succeeded, opened.Failure?.Sentence);
        await OpenedWith.Eventually(listed, () => listed.Turns.Act(() => listed.Notifications.Shown.Any(listed.Notifications.OffersUndo)));
        var updated = (await listed.Stash.Store!.Item(item.Id)).Value!;
        return updated;
    }
}
