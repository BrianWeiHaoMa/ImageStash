using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

public sealed partial class CaptureNotificationTests
{
    [TestMethod]
    [DataRow(Scope.All, Key.Enter, false)]
    [DataRow(Scope.All, Key.C, false)]
    [DataRow(Scope.All, Key.D, false)]
    [DataRow(Scope.All, Key.Delete, false)]
    [DataRow(Scope.Favorites, Key.Enter, false)]
    [DataRow(Scope.Favorites, Key.D, true)]
    public async Task FailedCaptureCardReadDoesNotBlockLaterSummonKeyboardActions(Scope scope, Key key, bool pinned)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        if (scope == Scope.Favorites)
        {
            Assert.IsTrue((await listed.Stash.Store!.SetFavorite([alpha], true)).All(outcome => outcome.Succeeded));
        }

        await listed.Listing.ShowScope(scope);
        listed.Listing.Focus(alpha.Id);
        await FailCaptureCardRead(listed, beta);

        var noticesBefore = listed.Notices.Shown.Count;
        await listed.Summon(pinned: pinned);
        await listed.Listing.Settle();

        var modifiers = key is Key.C or Key.D ? KeyModifiers.Control : KeyModifiers.None;
        var place = key == Key.Enter ? KeyPlace.SearchBox : KeyPlace.Grid;
        var acted = listed.Press(key, modifiers, place);
        if (key == Key.Enter)
        {
            listed.Keys.Released(Key.Enter);
        }

        await acted;

        Assert.IsFalse(listed.Notices.Shown.Skip(noticesBefore).Any(notice => notice.NamesAProblem),
            "later summon must clear stale failed capture-card refusal (G1, G7, G8, G35)");
        if (key is Key.Enter or Key.C)
        {
            CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
        }
        else if (key == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Stash.RecycleBin.Asked.ToArray());
        }
        else
        {
            var expected = scope == Scope.Favorites ? Array.Empty<long>() : new[] { alpha.Id };
            CollectionAssert.AreEqual(expected, (await listed.Stash.Store!.Favorites()).Value!.Select(item => item.Id).ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedCaptureCardReadDoesNotBlockKeyboardActionsAfterSubsequentImport(bool duplicate)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(alpha.Id);
        await FailCaptureCardRead(listed, beta);

        using var scratch = new ScratchFolder();
        var incoming = scratch.File(duplicate ? "alpha-copy.png" : "fresh.png");
        File.WriteAllBytes(incoming, duplicate ? File.ReadAllBytes(alpha.FilePath) : MediaFixtures.DistinctPng(31));
        await listed.Import.Drop(new DropContents([new DroppedItem(Path.GetFileName(incoming), incoming, null, IsFolder: false)], false, false, []));
        await listed.Listing.Settle();

        var selected = listed.Listing.SelectedItems.Single();
        var noticesBefore = listed.Notices.Shown.Count;
        var entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
        listed.Keys.Released(Key.Enter);
        await entered;

        Assert.IsFalse(listed.Notices.Shown.Skip(noticesBefore).Any(notice => notice.NamesAProblem),
            "import selecting its result must clear stale failed capture-card refusal (G8, G12, G35)");
        CollectionAssert.AreEqual(new[] { selected.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
        if (duplicate)
        {
            Assert.AreEqual(alpha.Id, selected.Id);
        }
        else
        {
            Assert.AreEqual("fresh", selected.Name);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FailedCaptureCardReadRecoversOnKeyboardSelectionInSingleItemView(bool selectAll)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        Assert.IsTrue((await listed.Stash.Store!.SetFavorite([alpha], true)).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.Favorites);
        listed.Listing.Focus(alpha.Id);
        await FailCaptureCardRead(listed, beta);

        if (selectAll)
        {
            await listed.SelectionKeys.WithCurrentView(input => listed.Listing.SelectAll(input));
        }
        else
        {
            await listed.Press(Key.Right, KeyModifiers.None, KeyPlace.Grid);
        }

        var noticesBefore = listed.Notices.Shown.Count;
        var entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
        listed.Keys.Released(Key.Enter);
        await entered;

        Assert.IsFalse(listed.Notices.Shown.Skip(noticesBefore).Any(notice => notice.NamesAProblem),
            "keyboard selection in a single-item view must clear stale failed capture-card refusal (G7, G8, G35)");
        CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
    }

    [TestMethod]
    [DataRow(Key.Delete)]
    [DataRow(Key.C)]
    public async Task LaterSummonDoesNotReleaseEarlierQueuedActionAfterFailedCaptureCardRead(Key key)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(alpha.Id);

        var modifiers = key == Key.C ? KeyModifiers.Control : KeyModifiers.None;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? earlier = null;
        Task? summoned = null;
        var noticesBefore = 0;

        void QueueBeforeCardReadStarts(bool _, Display? __)
        {
            listed.SummonedFromNotification -= QueueBeforeCardReadStarts;
            Assert.IsTrue(listed.Listing.SelectionIntentPending, "notification summon runs while card intent is active");
            listed.SelectionKeys.Then(() =>
            {
                // Beta just failed and Drain() is still active: enqueue an action before a later pinned summon runs.
                noticesBefore = listed.Notices.Shown.Count;
                earlier = listed.Press(key, modifiers, KeyPlace.Grid);
                Assert.IsFalse(earlier.IsCompleted, "earlier action must wait behind Drain before summon runs");
                summoned = listed.Summon(pinned: true);
                drained.TrySetResult();
            });
        }

        listed.SummonedFromNotification += QueueBeforeCardReadStarts;
        try
        {
            using (listed.Stash.HoldStore())
            {
                listed.CaptureNotification.Open(new CaptureOpening(beta, Edit: null, NotificationInFront: true));
                await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            listed.SummonedFromNotification -= QueueBeforeCardReadStarts;
        }

        await Task.WhenAll(earlier!, summoned!);
        await listed.Listing.Settle();

        Assert.IsEmpty(listed.Clipboard.Written, "pre-summon queued action must not copy alpha (G8, G16, G35)");
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked, "pre-summon queued action must not delete alpha (G8, G16, G35)");
        var refusal = listed.Notices.Shown.Skip(noticesBefore).Single(notice => notice.NamesAProblem);
        var expectedAction = key == Key.C ? "Can't copy" : "Can't delete";
        StringAssert.Contains(refusal.Text, expectedAction, "refusal must name the action (G35)");
        StringAssert.Contains(refusal.Text, "beta", "refusal must name the failed capture item (G35)");
        StringAssert.Contains(refusal.Text, "held open by another program", "refusal must name the held-store reason (G35)");

        // A fresh action pressed after the summon acts cleanly on alpha.
        listed.Keys.Released(key);
        var noticesAfterSummon = listed.Notices.Shown.Count;
        await listed.Press(key, modifiers, KeyPlace.Grid);
        Assert.IsFalse(listed.Notices.Shown.Skip(noticesAfterSummon).Any(notice => notice.NamesAProblem));
        if (key == Key.C)
        {
            CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
        }
        else
        {
            CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Stash.RecycleBin.Asked.ToArray());
        }
    }

    [TestMethod]
    public async Task QueuedTagChipAfterFailedCaptureCardReadSupersedesRefusalForFollowingCopy()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromMilliseconds(150));
        var alpha = await listed.Stash.ImportFixture("cat alpha", "still.png");
        var blue = await listed.Stash.Import("cat blue", MediaFixtures.DistinctPng(1));
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        Assert.IsTrue((await listed.Stash.Store!.AddTag([blue], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("cat ");
        listed.Listing.Focus(alpha.Id);
        await FailCaptureCardRead(listed, beta);

        Task refreshed, tag, copied;
        using (listed.Stash.HoldStore())
        {
            refreshed = listed.Listing.Refresh();
            tag = listed.Listing.ChooseTag("blue");
            Assert.IsTrue(listed.Listing.TagChoicePending);
            copied = listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
            Assert.IsFalse(copied.IsCompleted);
        }

        await Task.WhenAll(refreshed, tag, copied);
        await listed.Listing.Settle();

        Assert.AreEqual("cat blue", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { blue.Id }, listed.Listing.Selection.ToArray());
        CollectionAssert.AreEqual(new[] { blue.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "accepted tag chip must dislodge an obsolete snapshotted capture-card refusal (G5, G7, G8, G35)");
    }

    [TestMethod]
    [DataRow(Key.Enter, KeyPlace.Grid, false)]
    [DataRow(Key.Enter, KeyPlace.SearchBox, false)]
    [DataRow(Key.C, KeyPlace.Grid, false)]
    [DataRow(Key.C, KeyPlace.SearchBox, false)]
    [DataRow(Key.Enter, KeyPlace.Grid, true)]
    [DataRow(Key.C, KeyPlace.Grid, true)]
    public async Task EnterOrCopyAfterFailedSearchAndFailedCaptureCardReadRefusesWithoutHandingOffStalePriorItem(
        Key key, KeyPlace place, bool failedScopeInsteadOfSearch)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(alpha.Id);

        using (listed.Stash.HoldStore())
        {
            if (failedScopeInsteadOfSearch)
            {
                await listed.Listing.ShowScope(Scope.Favorites);
            }
            else
            {
                await listed.Listing.SetQuery("zz");
            }

            await listed.Listing.Settle();
        }

        Assert.IsTrue(listed.Listing.ShowsPriorViewAfterFailure, "prior failed view stays displayed");

        await FailCaptureCardRead(listed, beta);
        Assert.IsTrue(listed.Listing.ShowsPriorViewAfterFailure, "prior failed view flag persists across failed card read");
        Assert.IsNotNull(listed.Listing.CurrentFailedIntentRead, "failed capture-card read stays recorded");

        var noticesBefore = listed.Notices.Shown.Count;
        var modifiers = key == Key.C ? KeyModifiers.Control : KeyModifiers.None;
        var acted = listed.Press(key, modifiers, place);
        if (key == Key.Enter)
        {
            listed.Keys.Released(Key.Enter);
        }

        await acted;

        Assert.IsEmpty(listed.Clipboard.Written,
            "Enter or Ctrl+C after failed search/scope and failed capture-card read must never hand off stale alpha (G8, G16, G35)");
        var refusal = listed.Notices.Shown.Skip(noticesBefore).Single(notice => notice.NamesAProblem);
        StringAssert.Contains(refusal.Text, "beta", "refusal notice must name the failed capture item (G16, G35)");
        StringAssert.Contains(refusal.Text, "held open by another program", "refusal notice must name the held-store reason (E3, G35)");

        // Explicitly clicking alpha clears the failed capture-card refusal so a fresh action copies alpha.
        listed.Keys.Released(key);
        listed.Listing.Focus(alpha.Id);
        var noticesAfterClick = listed.Notices.Shown.Count;
        var retried = listed.Press(key, modifiers, place);
        if (key == Key.Enter)
        {
            listed.Keys.Released(Key.Enter);
        }

        await retried;

        Assert.IsFalse(listed.Notices.Shown.Skip(noticesAfterClick).Any(notice => notice.NamesAProblem));
        CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
    }

    private static async Task FailCaptureCardRead(ListedStash listed, StashItem cardItem)
    {
        using (listed.Stash.HoldStore())
        {
            listed.CaptureNotification.Open(new CaptureOpening(cardItem, Edit: null, NotificationInFront: true));
            await listed.Listing.Settle();
        }
    }
}
