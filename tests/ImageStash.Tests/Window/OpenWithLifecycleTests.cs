using System.Reflection;
using Avalonia.Controls;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Store close and replacement guards in <see cref="Preview.Refresh"/> and <see cref="OpenWith"/> (<c>Settle</c>,
/// <c>Say</c>, <c>ForgetReplacedStash</c>; G19, G27, G30, G35, G36).
/// </summary>
[TestClass]
public sealed class OpenWithLifecycleTests
{
    [TestMethod]
    public async Task PreviewRefreshStopsCleanlyWhenTheStoreIsReplacedAndDisposedMidAwait()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.Refresh();
        Preview preview = null!;
        ControlThread.Run(() =>
        {
            preview = new Preview(
                listed.Listing, listed.Handoff, listed.Organising, listed.Deletion, listed.Renaming, listed.Editing,
                listed.ItemMenu, listed.Notices, listed.Stash.Clock, new PasteTargetHolder(), _ => { }, new Button());
            preview.Open(cat);
        });

        var oldStore = listed.Listing.Store!;
        var context = ContextOf(oldStore);
        using var inRead = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        // Block StoreThread so Preview.Refresh suspends at its first await (ItemWithTagCounts).
        var blocker = context.Thread.Run(() =>
        {
            inRead.Set();
            release.Wait();
            return true;
        });
        inRead.Wait();

        Task refreshing = null!;
        ControlThread.Run(() => refreshing = preview.Refresh());
        // Withdraw the old store (as Import/Move does) and let the queued ItemWithTagCounts finish, then dispose oldStore.
        await listed.Listing.Withdraw();
        release.Set();
        await blocker;
        oldStore.Dispose();

        // Must complete without throwing InvalidOperationException from calling UseHistory/EditedLayers on disposed oldStore.
        await refreshing;
    }

    [TestMethod]
    public async Task ForgetReplacedStashClearsSessionsAndSuspendedSettleInstallsNoOldWatchers()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var begun = await listed.Listing.Store!.BeginOpenWith(cat);
        Assert.IsTrue(begun.Succeeded, begun.Failure?.Sentence);

        var oldStore = listed.Listing.Store!;
        var context = ContextOf(oldStore);
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocker = context.Thread.Run(() =>
        {
            blocked.Set();
            release.Wait();
            return true;
        });
        blocked.Wait();

        // Start Settle(oldStore) while StoreThread is blocked so it suspends at await store.OpenWithSessions().
        var settleMethod = typeof(OpenWith).GetMethod("Settle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var settling = (Task<bool>)settleMethod.Invoke(listed.OpenWith, [oldStore])!;

        // Simulate stash replacement followed by a failed reopen (listing.Store stays null).
        try
        {
            await listed.Listing.Withdraw();
            listed.OpenWith.ForgetReplacedStash();
            Assert.IsEmpty(listed.OpenWith.Watching, "ForgetReplacedStash must clear and dispose all existing sessions");
        }
        finally
        {
            release.Set();
            await blocker;
            oldStore.Dispose();
        }

        Assert.IsTrue(await settling);
        Assert.IsEmpty(listed.OpenWith.Watching, "suspended Settle(oldStore) must not reinstall old watchers after ForgetReplacedStash");
        Assert.IsEmpty(listed.Notifications.Shown, "must not raise closed-store failures for a replaced store");
    }

    [TestMethod]
    public async Task SettleResumingAfterPreRecordImportWithdrawPreservesStartupAdoptionsAndRewatchesOnReopen()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var begun = await listed.Listing.Store!.BeginOpenWith(cat);
        Assert.IsTrue(begun.Succeeded, begun.Failure?.Sentence);

        var store = listed.Listing.Store!;
        var context = ContextOf(store);
        await context.Thread.Run(() => { context.AdoptedAtStart.Add(new AdoptedAtStart(cat.Id, 2)); return true; });

        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocker = context.Thread.Run(() =>
        {
            blocked.Set();
            release.Wait();
            return true;
        });
        blocked.Wait();

        var settleMethod = typeof(OpenWith).GetMethod("Settle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var settling = (Task<bool>)settleMethod.Invoke(listed.OpenWith, [store])!;
        try
        {
            // Withdraw as a pre-record Import does (without ForgetReplacedStash), then let OpenWithSessions complete.
            await listed.Listing.Withdraw();
        }
        finally
        {
            release.Set();
            await blocker;
        }

        Assert.IsTrue(await settling);
        Assert.IsEmpty(listed.Notifications.Shown);

        // Relist the same store (as a pre-record failed Import does): startup adoption notice and session watch must both recover.
        await listed.Listing.StashOpened(store);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Count == 1 && listed.OpenWith.Watching.Contains(cat.Id));
        Assert.HasCount(1, listed.Notifications.Shown, "startup adoption popped by Settle must survive pre-record Withdraw");
        Assert.Contains(cat.Id, listed.OpenWith.Watching, "session must be watched once the store is relisted");
    }

    [TestMethod]
    public async Task OpenWithSayBreaksOnStoreReplacementWithoutCallingDisposedStoreAndPreservesUnsaidAcrossMove()
    {
        using var listed = await ListedStash.Open();
        var first = await listed.Stash.ImportFixture("first", "still.png");
        var second = await listed.Stash.ImportFixture("second", "still.webp");
        var oldStore = listed.Listing.Store!;
        var context = ContextOf(oldStore);

        var sayMethod = typeof(OpenWith).GetMethod("Say", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // 1. Store withdrawn with SAME Replacements (Move… or pre-record failed import): unsaid must survive and not call disposed store.
        using (var blocked = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var blocker = context.Thread.Run(() =>
            {
                blocked.Set();
                release.Wait();
                return true;
            });
            blocked.Wait();

            var saying = (Task)sayMethod.Invoke(listed.OpenWith, [oldStore, new AdoptedAtStart[] { new(first.Id, 2), new(second.Id, 2) }])!;
            await listed.Listing.Withdraw();
            release.Set();
            await blocker;
            oldStore.Dispose();

            // Must complete cleanly without calling oldStore.Item(second.Id) on the disposed store.
            await saying;
        }

        // Reopen the same stash (same Replacements, as after Move… or pre-record failed import): both unsaid notices must still be raised.
        var reopened = await listed.Stash.OpenCleanly();
        await listed.Listing.StashMoved(reopened);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Count == 2);
        Assert.HasCount(2, listed.Notifications.Shown, "unsaid startup adoptions must survive Move or pre-record failed import");

        // 2. Store replaced (Replacements incremented, as after Import stash…): Say breaks cleanly and does NOT keep unsaid.
        var currentStore = listed.Listing.Store!;
        var currentContext = ContextOf(currentStore);
        using (var blocked = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var blocker = currentContext.Thread.Run(() =>
            {
                blocked.Set();
                release.Wait();
                return true;
            });
            blocked.Wait();

            var saying = (Task)sayMethod.Invoke(listed.OpenWith, [currentStore, new AdoptedAtStart[] { new(first.Id, 3), new(second.Id, 3) }])!;
            await listed.Listing.Withdraw();
            using var replacement = new TestStash();
            var fresh = await replacement.OpenCleanly();
            await listed.Listing.StashOpened(fresh);
            listed.OpenWith.ForgetReplacedStash();
            release.Set();
            await blocker;
            currentStore.Dispose();

            await saying;
            fresh.Dispose();
        }
    }

    private static StoreContext ContextOf(StashStore store) =>
        (StoreContext)typeof(StashStore).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(store)!;
}
