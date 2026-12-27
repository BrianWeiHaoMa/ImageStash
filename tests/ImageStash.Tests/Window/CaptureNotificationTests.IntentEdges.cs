using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

public sealed partial class CaptureNotificationTests
{
    [TestMethod]
    public async Task OlderDelayedCaptureCardClickCannotSupersedeNewerCaptureCardClick()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        Assert.AreEqual(a.Id, listed.Listing.Focused);

        var olderClick = listed.Listing.NextInput();
        var newerClick = listed.Listing.NextInput();
        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true) { ClickInput = newerClick });
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
            // Older card A's delayed rename finishes while newer card B is still loading.
            listed.CaptureNotification.Open(new CaptureOpening(a, Edit: null, NotificationInFront: true) { ClickInput = olderClick });
        }

        await entered;
        await listed.Listing.Settle();

        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray(), "newer card B wins over older delayed card A (G16)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "Enter queued behind B hands off B, never older card A (G8, G16)");
    }

    [TestMethod]
    public async Task FirstDisplayVerificationRetiresClaimWhenOutsideAppWritesSynchronouslyBeforeAttach()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("shot", "still.png");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Handoff.CopyCapture(null!, shot)).Succeeded);

        // Simulate Notices.Raise synchronously firing Changed -> Notification attaching CaptureCard before Raise returns,
        // with an outside app overwriting the clipboard just before attach checks it (G16, G26, N9, R5).
        var checkedAtAttach = false;
        void OnChanged()
        {
            if (checkedAtAttach || listed.Notifications.Shown.Count == 0)
            {
                return;
            }

            checkedAtAttach = true;
            listed.Clipboard.AnotherProgramWrites(new ClipboardContent(["C:\\outside.png"], null, null, []));
            var notice = listed.Notifications.Shown[^1];
            ControlThread.Run(() =>
            {
                var card = (CaptureCard)notice.Card!(notice, listed.Notifications);
                card.Words.VerifyClipboardAtDisplay();
            });
        }

        listed.Notifications.Changed += OnChanged;
        try
        {
            listed.CaptureNotification.Raise(shot, CaptureKind.Screenshot, onClipboard: true, lengthMs: null);
        }
        finally
        {
            listed.Notifications.Changed -= OnChanged;
        }

        Assert.IsTrue(checkedAtAttach);
        var raised = listed.Notifications.Shown.Single();
        var words = listed.CaptureNotification.WordsOf(raised)!;
        Assert.IsFalse(words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal),
            "synchronous first-display check must retire stale claim before Raise finishes (G16, G26)");
        Assert.IsFalse(raised.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal),
            "notice text must also drop the stale claim after synchronous retirement");
    }

    [TestMethod]
    public async Task ReentrantNoticesChangedDuringNoticeStackShowDoesNotDuplicateMigratedCard()
    {
        using var listed = await ListedStash.Open();
        var secondary = new Display(new PixelRect(1920, 0, 1280, 720), new PixelRect(1920, 0, 1280, 720), 1.0, IsPrimary: false, "secondary");
        var first = await listed.Stash.ImportFixture("first", "still.png");
        var second = await listed.Stash.Import("second", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Handoff.CopyCapture(null!, first)).Succeeded);
        listed.CaptureNotification.Raise(first, CaptureKind.Screenshot, onClipboard: true, lengthMs: null, on: secondary);
        listed.CaptureNotification.Raise(second, CaptureKind.Screenshot, onClipboard: false, lengthMs: null, on: secondary);
        listed.Clipboard.AnotherProgramWrites(new ClipboardContent(["C:\\outside.png"], null, null, []));

        ControlThread.Run(() =>
        {
            NoticeStack? stack = null;
            stack = new NoticeStack(listed.Notifications, notice =>
            {
                var control = notice.Card!(notice, listed.Notifications);
                if (control is CaptureCard captureCard)
                {
                    captureCard.Words.VerifyClipboardAtDisplay();
                }

                return control;
            }, () => false, inWindow: false);
            listed.Notifications.Changed += stack.Show;
            try
            {
                listed.Stacks.Reconcile([RecordingScreen.Primary]);
            }
            finally
            {
                listed.Notifications.Changed -= stack.Show;
            }

            Assert.HasCount(2, listed.Notifications.Shown);
            Assert.HasCount(2, stack.View.Children, "reentrant claim retirement during migration must never draw a second card twice (G16)");
        });
    }

    [TestMethod]
    public async Task BodyClickDuringPendingCardRenameHoldsQueuedEnterUntilCaptureSettles()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        var chat = RecordingTarget.App("Chat");
        listed.Target.BeforeHeld = chat;
        listed.Target.InFront = new ForegroundReading(true, null);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            listed.CaptureNotification.Raise(b, CaptureKind.Screenshot, onClipboard: false, lengthMs: null);
            var notice = listed.Notifications.Shown.Single();
            var card = (CaptureCard)notice.Card!(notice, listed.Notifications);
            card.Field.Edit();
            var box = card.Field.GetLogicalDescendants().OfType<TextBox>().Single();
            box.Text = "renamed b";

            Task entered;
            using (listed.Stash.HoldStore())
            {
                card.RaiseEvent(CaptureCardPresses.Body(card));
                // Enter pressed while the card's pending rename is still waiting on the held store.
                entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
                listed.Keys.Released(Key.Enter);
            }

            await entered;
            await listed.Listing.Settle();
        }));

        var updatedB = (await listed.Stash.Store!.Item(b.Id)).Value!;
        Assert.AreEqual("renamed b", updatedB.Name);
        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray(), "capture B settled selected after rename (G16)");
        CollectionAssert.AreEqual(new[] { updatedB.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "Enter pressed during pending card rename must wait for renamed B, never hand off A (G8, G16)");
    }

    [TestMethod]
    public async Task FocusedPreviewButtonEnterWaitsForPendingCaptureCardSelection()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        listed.PreviewOpen = true;
        listed.PreviewItem = a;

        var chat = RecordingTarget.App("Chat");
        listed.Target.BeforeHeld = chat;
        listed.Target.InFront = new ForegroundReading(true, null);

        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.PreviewButton);
            listed.Keys.Released(Key.Enter);
        }

        await entered;
        await listed.Listing.Settle();

        Assert.IsFalse(listed.PreviewOpen);
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "Enter on a focused preview button must wait for pending capture B, never paste A (G8, G16)");
    }

    [TestMethod]
    public async Task FinishingDuplicateImportDoesNotDiscardEnterQueuedForCaptureCard()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var dupBytes = MediaFixtures.DistinctPng(20);
        var a = await listed.Stash.Import("item a", dupBytes);
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        using var scratch = new ScratchFolder();
        var dupFile = scratch.File("dup.png");
        File.WriteAllBytes(dupFile, dupBytes);

        var chat = RecordingTarget.App("Chat");
        listed.Target.BeforeHeld = chat;
        listed.Target.InFront = new ForegroundReading(true, null);

        // Hold duplicate import right at ShowNewItems's FinishView boundary so capture B opens and Enter queues while
        // the import is about to publish its selection; synchronous releaseImport runs Superseded() inside HoldStore (G8, G12, G16).
        var importAtPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseImport = new TaskCompletionSource();
        listed.Import.FinishPreview = () =>
        {
            importAtPublish.TrySetResult();
            return releaseImport.Task;
        };

        var imported = listed.Import.Drop(new DropContents([new DroppedItem("dup.png", dupFile, null, IsFolder: false)], false, false, []));
        await importAtPublish.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
            releaseImport.TrySetResult();
        }

        await Task.WhenAll(imported, entered);
        await listed.Listing.Settle();

        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray(), "capture B stays selected over earlier duplicate import (G12, G16)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "finishing duplicate import must not discard Enter queued for capture B (G8, G12, G16)");
    }

    [TestMethod]
    public async Task FailedCaptureCardReadDoesNotBlockFreshCopyAfterSuccessfulRefresh()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            await listed.Listing.Settle();
        }

        await listed.Listing.Refresh();
        await listed.Listing.Settle();
        Assert.IsTrue(listed.Listing.ShowsRequestedView);

        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        CollectionAssert.AreEqual(new[] { a.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "a successful refresh clears an earlier failed capture read so fresh Ctrl+C works (G7, G35)");
    }

    [TestMethod]
    public async Task QueuedDeleteOnGoneCaptureCardNamesRefusalWithoutDeletingPriorSelection()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        Assert.IsTrue((await listed.Stash.Store!.Remove([b.Id]))[0].Succeeded);

        Task deleted;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            deleted = listed.Press(Key.Delete, KeyModifiers.None, KeyPlace.Grid);
        }

        await deleted;
        await listed.Listing.Settle();

        CollectionAssert.DoesNotContain(listed.Stash.RecycleBin.Asked.ToArray(), a.FilePath, "prior selection A must not be deleted (G18, G35)");
        Assert.IsTrue(File.Exists(a.FilePath));
        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.NamesAProblem),
            "queued Delete for a gone capture card must name its refusal (G35)");
    }

    [TestMethod]
    public async Task RefreshAfterGoneCaptureCardDoesNotLetQueuedDeleteRecyclePriorItem()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        Assert.IsTrue((await listed.Stash.Store!.Remove([b.Id]))[0].Succeeded);

        Task deleted, refreshed;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            deleted = listed.Press(Key.Delete, KeyModifiers.None, KeyPlace.Grid);
            refreshed = listed.Listing.Refresh();
        }

        await Task.WhenAll(deleted, refreshed);
        await listed.Listing.Settle();

        CollectionAssert.DoesNotContain(listed.Stash.RecycleBin.Asked.ToArray(), a.FilePath, "concurrent refresh must not erase queued Delete refusal (G7, G18)");
        Assert.IsTrue(File.Exists(a.FilePath));
        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.NamesAProblem));
    }

    [TestMethod]
    public async Task OlderDelayedEditClickCannotOverrideNewerCaptureBodyClick()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        var olderEditClick = listed.Listing.NextInput();
        var newerBodyClick = listed.Listing.NextInput();
        listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true) { ClickInput = newerBodyClick });
        await listed.Listing.Settle();
        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray());

        listed.CaptureNotification.Open(new CaptureOpening(a, new CaptureEdit(a, Trim: false), NotificationInFront: true) { ClickInput = olderEditClick });
        await listed.Listing.Settle();

        Assert.IsFalse(listed.Editing.IsOpen, "older delayed Edit click must not open editor over newer body click (G16)");
        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray());
    }

    [TestMethod]
    public async Task ThrowingSummonCancelsPendingCaptureIntentSoLaterKeysStayUsable()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        var threw = false;
        listed.SummonedFromNotification += (_, _) =>
        {
            threw = true;
            throw new InvalidOperationException("injected summon failure");
        };

        try
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
        }
        catch (InvalidOperationException)
        {
        }

        Assert.IsTrue(threw);
        Assert.IsFalse(listed.Listing.SelectionIntentPending, "throwing summon must cancel pending intent (G35)");
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        CollectionAssert.AreEqual(new[] { a.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
    }

    [TestMethod]
    public async Task ThrowingBusySubscriberDuringClipboardRefreshStillReleasesWriteGate()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Handoff.CopyCapture(null!, a)).Succeeded);
        var edited = (await listed.Stash.SaveEdit(a, EditedItems.BlackBoxAndBox)).Value!;

        void ThrowOnIdle()
        {
            if (listed.Handoff.Busy is null)
            {
                throw new InvalidOperationException("injected subscriber failure");
            }
        }

        listed.Handoff.Changed += ThrowOnIdle;
        try
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => listed.Handoff.RefreshAfterSave(edited));
        }
        finally
        {
            listed.Handoff.Changed -= ThrowOnIdle;
        }

        Assert.IsFalse(listed.Handoff.WritingOrRefreshing);
        Assert.IsTrue((await listed.Handoff.Copy(null!, [edited]).WaitAsync(TimeSpan.FromSeconds(5))).Succeeded,
            "write gate must stay released after a throwing idle subscriber (G35)");
    }

    [TestMethod]
    public async Task FailedCardClickDoesNotBlockImportFromSelectingItsResultsAndDeleteOnBlockedViewNamesRefusal()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("alpha");
        await listed.Listing.Settle();

        using var scratch = new ScratchFolder();
        var incoming = scratch.File("new.png");
        File.WriteAllBytes(incoming, MediaFixtures.DistinctPng(31));

        // 1. A failed card click changed nothing, so an import started before it still selects its imported item (G12).
        var began = ImportBegan.In(listed.Listing);
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            await listed.Listing.Settle();
        }

        Assert.IsFalse(began.MovedOn(listed.Listing), "failed capture-card click did not move the person on (G12)");
        await listed.Import.Drop(new DropContents([new DroppedItem("new.png", incoming, null, IsFolder: false)], false, false, []));
        await listed.Listing.Settle();
        Assert.AreEqual("", listed.Listing.Query, "import cleared search and selected its item");

        // 2. Delete on a blocked view after a failed scope read names its refusal and deletes nothing (G18, G35).
        using (listed.Stash.HoldStore())
        {
            await listed.Listing.ShowScope(Scope.Favorites);
        }

        var countBefore = listed.Notices.Shown.Count;
        await listed.Press(Key.Delete, KeyModifiers.None, KeyPlace.Grid);
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked);
        Assert.IsTrue(listed.Notices.Shown.Skip(countBefore).Any(notice => notice.NamesAProblem),
            "Delete on blocked view names its refusal (G35)");
    }
}
