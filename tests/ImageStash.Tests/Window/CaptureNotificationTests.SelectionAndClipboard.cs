using Avalonia;
using Avalonia.Input;
using ImageStash.Capture;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

public sealed partial class CaptureNotificationTests
{
    [TestMethod]
    public async Task ClickingCaptureCardBodyAndPressingEnterImmediatelyWaitsAndPastesCaptureBOnce()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(10));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        Assert.AreEqual(a.Id, listed.Listing.Focused);

        var chat = RecordingTarget.App("Chat");
        listed.Target.Before = null;
        listed.Target.BeforeHeld = chat;
        listed.Target.InFront = new ForegroundReading(true, null);

        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
        }

        await entered;
        await listed.Listing.Settle();

        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { b.Id }, listed.Listing.Selection.ToArray(), "capture B settled selected (G16)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "Enter must wait for B and paste B once, never previously selected A (G1, G8, G16)");
        CollectionAssert.AreEqual(new[] { "Chat" }, listed.Target.Pasted.Select(pasted => pasted.Target.AppName).ToArray());
    }

    [TestMethod]
    public async Task ClickingCaptureCardBodyDuringStoreHoldPreservesNewerTypedSearchQuery()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(10));
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        Task typed, entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            typed = listed.Listing.SetQuery("alpha");
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
        }

        await Task.WhenAll(typed, entered);
        await listed.Listing.Settle();

        Assert.AreEqual("alpha", listed.Listing.Query, "newer typed query must survive delayed card click (G5, G16)");
        CollectionAssert.AreEqual(new[] { a.Id }, listed.Listing.Selection.ToArray());
        CollectionAssert.AreEqual(new[] { a.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClickingCaptureCardBodyAndPressingEnterWhenReadFailsOrItemGoneRefusesWithoutDispatchingA(bool itemGone)
    {
        using var listed = await ListedStash.Open(storeRetry: itemGone ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);
        if (itemGone)
        {
            Assert.IsTrue((await listed.Stash.Store!.Remove([b.Id]))[0].Succeeded);
        }

        listed.Target.BeforeHeld = RecordingTarget.App("Chat");
        listed.Target.InFront = new ForegroundReading(true, null);

        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
            if (!itemGone)
            {
                await entered;
            }
        }

        await entered;
        await listed.Listing.Settle();

        Assert.IsEmpty(listed.Clipboard.Written, "a failed or missing card click must never silently dispatch previously selected A (G8, G16, G35)");
        Assert.IsEmpty(listed.Target.Pasted);
        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.NamesAProblem), "queued Enter names its refusal (G35)");
    }

    [TestMethod]
    public async Task ClickingCaptureCardBodyWithOpenWithRecoveryRefreshStillSettlesOnCaptureBForEnter()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromMilliseconds(400));
        var a = await listed.Stash.ImportFixture("item a", "still.png");
        var b = await listed.Stash.Import("item b", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(a.Id);

        // Prepare a stopped Open with… adoption on a separate item so CheckOnSummon recovers and triggers OwnRefresh
        // concurrently with capture-card body click + Enter.
        var watched = await listed.Stash.ImportPicture("watched", "watched.png", MediaFixtures.DistinctPng(15));
        await listed.Listing.Refresh();
        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, watched, _ => { })).Succeeded);
        var copyPath = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);
        var replacement = MediaFixtures.DistinctPng(42, 11, 9);
        List<FileStream> holds = [];
        var previous = listed.Stash.Reader;
        try
        {
            listed.Stash.Reader = OpenedWith.Holding(holds);
            await OpenedWith.RewriteWhenFree(copyPath, replacement);
            await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Count == 1 && !listed.OpenWith.Running);
        }
        finally
        {
            listed.Stash.Reader = previous;
            holds.ForEach(hold => hold.Dispose());
        }

        Assert.IsFalse(listed.Listing.Items.Any(item => item.Id == watched.Id), "stopped adoption is unlisted before summon");
        listed.Listing.Focus(a.Id);
        listed.Target.BeforeHeld = RecordingTarget.App("Chat");
        listed.Target.InFront = new ForegroundReading(true, null);

        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
        }

        await entered;
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.Listing.Settled);

        Assert.IsTrue(listed.Listing.Items.Any(item => item.Id == watched.Id), "summon recovery still lists the repaired Open-with item (G1, G27)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "summon recovery refresh must not overtake capture B for queued Enter (G1, G8, G16)");
        CollectionAssert.AreEqual(new[] { "Chat" }, listed.Target.Pasted.Select(pasted => pasted.Target.AppName).ToArray());
    }

    [TestMethod]
    public async Task ClickingCaptureCardBodyWhilePreviewIsOpenQueuesPreviewEnterOntoCaptureB()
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
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.Preview);
            listed.Keys.Released(Key.Enter);
        }

        await entered;
        await listed.Listing.Settle();

        Assert.IsFalse(listed.PreviewOpen, "card click closed preview before settling on B (G16)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "preview Enter waits for capture-card intent and pastes B, never previewed A (G8, G16)");
        CollectionAssert.AreEqual(new[] { "Chat" }, listed.Target.Pasted.Select(pasted => pasted.Target.AppName).ToArray());
    }

    [TestMethod]
    public async Task RepeatingClickOnAlreadySelectedTileDuringCaptureCardLoadSupersedesCardAndPreservesSearch()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("alpha");
        await listed.Listing.Settle();
        Assert.AreEqual(a.Id, listed.Listing.Focused);

        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            // Click already-selected tile A: supersedes B's card click even though selection set did not change.
            listed.Listing.Focus(a.Id);
        }

        await listed.Listing.Settle();

        Assert.AreEqual("alpha", listed.Listing.Query, "repeated explicit tile click supersedes pending card click");
        CollectionAssert.AreEqual(new[] { a.Id }, listed.Listing.Selection.ToArray());
    }

    [TestMethod]
    public async Task DelayedCaptureCardClickTimestampedBeforeNewerSearchTypingDoesNotClearSearch()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);

        var clickedAt = listed.Listing.NextInput();
        await listed.Listing.SetQuery("alpha");
        await listed.Listing.Settle();

        listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true) { ClickInput = clickedAt });
        await listed.Listing.Settle();

        Assert.AreEqual("alpha", listed.Listing.Query, "delayed card click stamped before typing must not clear newer search (G5, G16)");
        CollectionAssert.AreEqual(new[] { a.Id }, listed.Listing.Selection.ToArray());
    }

    [TestMethod]
    public async Task FailedCaptureCardReadRefusesQueuedEnterWithoutDroppingFollowingEscape()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var a = await listed.Stash.ImportFixture("alpha", "still.png");
        var b = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("alpha");
        await listed.Listing.Settle();

        var escaped = false;
        Task entered;
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(b, Edit: null, NotificationInFront: true));
            entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
            listed.SelectionKeys.Then(() => escaped = true);
            await entered;
        }

        await listed.Listing.Settle();
        Assert.IsEmpty(listed.Clipboard.Written, "failed card read must not paste A");
        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.NamesAProblem), "queued Enter named its refusal");
        Assert.IsTrue(escaped, "non-selection command queued after failed capture read still runs (G7, G35)");
    }

    [TestMethod]
    public async Task CaptureCardMovedFromRetiredDisplayToTrayStillRetiresClipboardClaimOnWriteAndFailedRenameRefresh()
    {
        using var listed = await ListedStash.Open();
        var secondary = new Display(new PixelRect(1920, 0, 1280, 720), new PixelRect(1920, 0, 1280, 720), 1.0, IsPrimary: false, "secondary");
        var clip = await listed.Stash.ImportFixture("clip", "animated.gif");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Handoff.CopyCapture(null!, clip)).Succeeded);

        // 1. Raise card on a secondary display, retire that display so the notice moves to Tray, then copy search text.
        listed.CaptureNotification.Raise(clip, CaptureKind.Recording, onClipboard: true, lengthMs: 1200, on: secondary);
        var movedNotice = listed.Stacks.On(secondary).Shown.Single();
        var movedWords = listed.CaptureNotification.WordsOf(movedNotice)!;
        StringAssert.Contains(movedWords.Line, CaptureNotification.PastesIt);

        listed.Stacks.Reconcile([RecordingScreen.Primary]);
        Assert.IsTrue(listed.Notifications.Shown.Contains(movedNotice), "notice migrated to Tray stack");
        Assert.IsTrue((await listed.Handoff.CopyText(null!, "Copy", "search")).Succeeded);
        Assert.IsFalse(movedWords.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal),
            "migrated tray card still retires its clipboard claim (G16, G26)");
        Assert.IsFalse(movedNotice.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        // 2. Failed rename clipboard refresh (clipboard held open past retry) retires the card's claim even when old sequence stays.
        Assert.IsTrue((await listed.Handoff.CopyCapture(null!, clip)).Succeeded);
        listed.CaptureNotification.Raise(clip, CaptureKind.Recording, onClipboard: true, lengthMs: 1200);
        var renameNotice = listed.Notifications.Shown[^1];
        var renameWords = listed.CaptureNotification.WordsOf(renameNotice)!;
        StringAssert.Contains(renameWords.Line, CaptureNotification.PastesIt);

        listed.Clipboard.WritesAgain = Outcome<bool>.Fail(RecordingClipboard.Held);
        Assert.IsTrue((await listed.CaptureNotification.Renaming.Rename(clip, "renamed clip")).Succeeded);
        Assert.IsFalse(renameWords.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal),
            "failed rename refresh retires stale paste claim whose path moved (G16, G26)");
        Assert.IsFalse(renameNotice.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CaptureCardClipboardClaimRetiresAcrossSecondCaptureUndoSearchTextCopySaveRefreshAndOutsideSequenceChange()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        listed.Settings.Change(settings => settings with { AlsoCopyCapture = true });
        var region = new SelectedRegion(RecordingScreen.Primary, new PixelRect(0, 0, 8, 8));
        listed.Selection.Answer = region;

        // 1. Capture A then Capture B: B retires A's claim in both Words.Line and Notice.Text; only B shows it.
        await listed.Screenshot.Take();
        var noticeA = listed.Notifications.Shown.Single();
        var wordsA = listed.CaptureNotification.WordsOf(noticeA)!;
        StringAssert.Contains(wordsA.Line, CaptureNotification.PastesIt);
        StringAssert.Contains(noticeA.Text, CaptureNotification.PastesIt);

        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Screenshot.Take();
        var noticeB = listed.Notifications.Shown[^1];
        var wordsB = listed.CaptureNotification.WordsOf(noticeB)!;
        Assert.IsFalse(wordsA.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "second capture retires A's card line (G16, G26)");
        Assert.IsFalse(noticeA.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "second capture retires A's notice text");
        StringAssert.Contains(wordsB.Line, CaptureNotification.PastesIt);
        StringAssert.Contains(noticeB.Text, CaptureNotification.PastesIt);

        // 2. Undo on B empties the clipboard and never revives A's claim.
        await listed.Notifications.Undo(noticeB);
        Assert.IsNull(listed.Clipboard.Holds);
        Assert.IsFalse(wordsA.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "Undo on B leaves A retired");
        Assert.IsFalse(noticeA.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        // 3. Copying search text while a card is shown retires its claim; copying search text during capture refresh omits it on arrival.
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Screenshot.Take();
        var noticeC = listed.Notifications.Shown[^1];
        var wordsC = listed.CaptureNotification.WordsOf(noticeC)!;
        StringAssert.Contains(wordsC.Line, CaptureNotification.PastesIt);
        Assert.IsTrue((await listed.Handoff.CopyText(null!, "Copy", "search text")).Succeeded);
        Assert.IsFalse(wordsC.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "search-text copy retires active card claim");
        Assert.IsFalse(noticeC.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        var copyCountBeforeD = listed.Clipboard.Written.Count;
        var holdAfterCopyD = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? storeHoldForD = null;
        listed.Clipboard.AtWrite = () =>
        {
            if (listed.Clipboard.Written.Count == copyCountBeforeD + 1)
            {
                storeHoldForD = listed.Stash.HoldStore();
                holdAfterCopyD.TrySetResult();
            }

            return Task.CompletedTask;
        };
        var takingD = listed.Screenshot.Take();
        try
        {
            await holdAfterCopyD.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue((await listed.Handoff.CopyText(null!, "Copy", "typed query")).Succeeded);
        }
        finally
        {
            listed.Clipboard.AtWrite = null;
            storeHoldForD?.Dispose();
        }

        await takingD;
        var noticeD = listed.Notifications.Shown[^1];
        var wordsD = listed.CaptureNotification.WordsOf(noticeD)!;
        Assert.IsFalse(wordsD.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "search-text copy during refresh omits claim at display");
        Assert.IsFalse(noticeD.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        // 4. Outside program changing the clipboard before display omits the claim at display.
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        var copyCountBeforeE = listed.Clipboard.Written.Count;
        var holdAfterCopyE = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? storeHoldForE = null;
        listed.Clipboard.AtWrite = () =>
        {
            if (listed.Clipboard.Written.Count == copyCountBeforeE + 1)
            {
                storeHoldForE = listed.Stash.HoldStore();
                holdAfterCopyE.TrySetResult();
            }

            return Task.CompletedTask;
        };
        var takingE = listed.Screenshot.Take();
        try
        {
            await holdAfterCopyE.Task.WaitAsync(TimeSpan.FromSeconds(5));
            listed.Clipboard.AnotherProgramWrites(new ClipboardContent(["C:\\outside.png"], null, null, []));
        }
        finally
        {
            listed.Clipboard.AtWrite = null;
            storeHoldForE?.Dispose();
        }

        await takingE;
        var noticeE = listed.Notifications.Shown[^1];
        var wordsE = listed.CaptureNotification.WordsOf(noticeE)!;
        Assert.IsFalse(wordsE.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "outside clipboard advance before display omits claim (G16, G26)");
        Assert.IsFalse(noticeE.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        // 5. Save refresh: saving the same capture keeps its claim; copying and refreshing another item retires it.
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Screenshot.Take();
        var noticeF = listed.Notifications.Shown[^1];
        var wordsF = listed.CaptureNotification.WordsOf(noticeF)!;
        var itemF = (await listed.Stash.All()).OrderByDescending(item => item.Id).First();
        var other = (await listed.Stash.All()).First(item => item.Id != itemF.Id);
        StringAssert.Contains(wordsF.Line, CaptureNotification.PastesIt);

        var editedF = (await listed.Stash.SaveEdit(itemF, EditedItems.BlackBoxAndBox)).Value!;
        await listed.Handoff.RefreshAfterSave(editedF);
        StringAssert.Contains(wordsF.Line, CaptureNotification.PastesIt, "Save refresh of the same capture keeps its clipboard claim (G26)");

        Assert.IsTrue((await listed.Handoff.Copy(null!, [other])).Succeeded);
        var editedOther = (await listed.Stash.SaveEdit(other, EditedItems.BlackBoxAndBox)).Value!;
        await listed.Handoff.RefreshAfterSave(editedOther);
        Assert.IsFalse(wordsF.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "copy/Save refresh of another item retires F's claim");
        Assert.IsFalse(noticeF.Text.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal));

        // Zero clipboard data reads throughout (N9, R5).
        Assert.AreEqual(0, listed.Clipboard.Reads, "no clipboard read (N9, R5)");
        Assert.AreEqual(0, listed.Clipboard.ImageReads, "no clipboard image read (N9, R5)");
    }
}
