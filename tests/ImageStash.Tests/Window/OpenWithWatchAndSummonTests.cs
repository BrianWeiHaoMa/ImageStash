using System.IO.MemoryMappedFiles;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Live Open with… retry and summon polling (G1, G27, G35): a <see cref="HeldFileRetry.HeldReason"/> on the
/// <c>.work\</c> snapshot in <c>ClassifyOpenWith</c> names the failure once and retries every second until adopted, and
/// a watcher-silent memory-mapped rewrite is coalesced into <see cref="OpenWith"/>'s background check on summon while
/// honoring edit, transfer, and store-replacement gates.
/// </summary>
[TestClass]
public sealed class OpenWithWatchAndSummonTests
{
    [TestMethod]
    public async Task HeldReasonOnWorkSnapshotNamesOnceAndRetriesEverySecondUntilAdopted()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.Refresh();

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, cat, _ => { })).Succeeded);
        var copy = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);

        var failReads = true;
        var previous = listed.Stash.Reader;
        listed.Stash.Reader = (path, name, retry) =>
            failReads
                ? new Failure(OpenWithCopies.ClassifyAction, name, HeldFileRetry.HeldReason)
                : previous(path, name, retry);

        var rewrite = MediaFixtures.DistinctPng(5, 12, 10);
        var expectedFailure = new Failure(OpenWithCopies.ClassifyAction, "cat.png", HeldFileRetry.HeldReason).Sentence;
        await OpenedWith.RewriteWhenFree(copy, rewrite);
        await OpenedWith.Eventually(listed, () => listed.Notifications.Shown.Any(n => n.Text == expectedFailure));
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.OpenWithClock.NextDue == OpenWith.AskedEvery);

        // Step 1 second while still failing: must not duplicate the named failure.
        listed.OpenWithClock.Advance(OpenWith.AskedEvery);
        await Handing.Eventually(() => !listed.OpenWith.Running && listed.OpenWithClock.NextDue == TimeSpan.FromSeconds(2));
        Assert.HasCount(1, listed.Notifications.Shown.Where(n => n.Text == expectedFailure));

        // Release the .work\ snapshot failure and step 1 second: must retry and adopt cleanly.
        failReads = false;
        listed.OpenWithClock.Advance(OpenWith.AskedEvery);
        await OpenedWith.Eventually(listed, () => !listed.OpenWith.Running && File.ReadAllBytes(listed.Stash.Folder.InRoot("cat.png")).SequenceEqual(rewrite));
        Assert.IsTrue(listed.Notifications.Shown.Any(n => n.UndoLabel is not null), "adoption notification raised once adopted");
    }

    [TestMethod]
    public async Task WatcherSilentMemoryMappedRewriteIsPickedUpOnSummonAndHonorsEditAndTransferGates()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.gif");
        await listed.Listing.Refresh();

        listed.Dialogs.OpenWithAnswer = () => Task.FromResult(Outcome.Done);
        Assert.IsTrue((await listed.OpenWith.Begin(null!, cat, _ => { })).Succeeded);
        var copy = listed.Dialogs.OpenedWith.Single();
        await Handing.Eventually(() => !listed.OpenWith.Running);

        // Flip a palette byte in-place via a memory-mapped file without touching LastWriteTime (watcher-silent on Windows).
        var expected = File.ReadAllBytes(copy);
        expected[13] ^= 0xFF;
        using (var mmf = MemoryMappedFile.CreateFromFile(copy, FileMode.Open, null, 0, MemoryMappedFileAccess.ReadWrite))
        using (var accessor = mmf.CreateViewAccessor(0, expected.Length, MemoryMappedFileAccess.ReadWrite))
        {
            accessor.Write(13, expected[13]);
            accessor.Flush();
        }

        // Confirm the watcher stayed silent before Summon is called.
        await Task.Delay(200);
        Assert.IsFalse(OpenedWith.Record(listed.Stash, cat.Id)!.Awaiting, "watcher should not have seen the memory-mapped rewrite");

        // Gate 1: while an edit is open on cat, Summon classifies in background but defers adoption until edit closes.
        Assert.IsTrue((await listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
        await listed.Summon();
        await OpenedWith.Eventually(listed, () => OpenedWith.Record(listed.Stash, cat.Id)?.Awaiting == true && !listed.OpenWith.Running);
        Assert.AreNotEqual(EditedItems.Hash(expected), EditedItems.Hash(listed.Stash.Folder.InRoot("cat.gif")), "edit gate defers adoption");

        // Close the edit: deferred adoption completes.
        Assert.IsTrue(listed.Editing.Cancel());
        await OpenedWith.Eventually(listed, () => !listed.OpenWith.Running && File.ReadAllBytes(listed.Stash.Folder.InRoot("cat.gif")).SequenceEqual(expected));

        // Gate 2: while a whole-stash transfer is asked, Summon defers without raising a failure.
        var expected2 = (byte[])expected.Clone();
        expected2[13] ^= 0x0F;
        using (var mmf = MemoryMappedFile.CreateFromFile(copy, FileMode.Open, null, 0, MemoryMappedFileAccess.ReadWrite))
        using (var accessor = mmf.CreateViewAccessor(0, expected2.Length, MemoryMappedFileAccess.ReadWrite))
        {
            accessor.Write(13, expected2[13]);
            accessor.Flush();
        }

        listed.Listing.WholeStashActAsked = "Move";
        var notificationsBefore = listed.Notifications.Shown.Count;
        await listed.Summon();
        await Handing.Eventually(() => !listed.OpenWith.Running);
        Assert.HasCount(notificationsBefore, listed.Notifications.Shown, "transfer gate raises no failure");

        // Gate 3: ForgetReplacedStash clears sessions so Summon does not touch a replaced stash.
        listed.Listing.WholeStashActAsked = null;
        listed.OpenWith.ForgetReplacedStash();
        Assert.IsEmpty(listed.OpenWith.Watching);
        await listed.Summon();
        Assert.IsFalse(listed.OpenWith.Running);
    }
}
