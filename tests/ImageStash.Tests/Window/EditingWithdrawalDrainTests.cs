using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// G35, G36: <see cref="Editing.LetGo"/> wired into <see cref="Listing.LetGoWhenWithdrawn"/> drains active, retiring
/// (cancelled), and unpublished opening editor sessions so background decoders and size estimates never keep stash
/// files open across an import folder rename.
/// </summary>
[TestClass]
public sealed class EditingWithdrawalDrainTests
{
    [TestMethod]
    public async Task WithdrawAfterEditingCancelAwaitsRetiringDecodersAndSizeEstimateBeforeReturning()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var item = await stash.ImportPicture("long", "long.gif", SyntheticClips.Long(1000, 16, 12));
        await listed.Listing.Refresh();

        var estimateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEstimate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handleClosed = false;

        SizeEstimator blockingEstimator = (path, _, _, _, _, _, cancel) =>
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            estimateEntered.TrySetResult();
            releaseEstimate.Task.Wait();
            handleClosed = true;
            return Outcome<long>.Of(held.Length);
        };

        var opened = await listed.Editing.Open(item, EditOrigin.Grid);
        Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
        Assert.IsNotNull(listed.Editing.Session);

        // Cancel sets Session = null immediately while FramePlayer and ClipTimeline are still tearing down.
        Assert.IsTrue(listed.Editing.Cancel());
        Assert.IsNull(listed.Editing.Session);

        // Listing.Withdraw must await the retiring session's FramePlayer and ClipTimeline handles.
        await listed.Listing.Withdraw();

        using (var exclusive = new FileStream(item.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsGreaterThan(0, exclusive.Length);
        }

        // Also verify EditorSession.Idle() / SizeEstimate.Idle() waits for a slow in-flight estimator to release its handle.
        var forEdit = (await stash.Store!.ForEdit(item.Id)).Value!;
        var sessionOutcome = await EditorSession.Open(stash.Store, forEdit, FinishedPicture.Render, new ColorChoices(), TestStash.ShortRetry, estimator: blockingEstimator);
        Assert.IsTrue(sessionOutcome.Succeeded);
        var session = sessionOutcome.Value!;
        await estimateEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.Dispose();
        var idle = session.Idle();
        Assert.IsFalse(idle.IsCompleted, "Idle must wait while SizeEstimate still holds the file open");

        releaseEstimate.TrySetResult();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(handleClosed);
    }

    [TestMethod]
    public async Task WithdrawDuringActiveOrUnpublishedEditClosesSessionAndReleasesFileHandles()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportPicture("long", "long.gif", SyntheticClips.Long(1000, 16, 12));
        await listed.Listing.Refresh();

        // Start opening an edit and withdraw concurrently before or right as it publishes.
        var openTask = listed.Editing.Open(item, EditOrigin.Grid);
        var withdrawTask = listed.Listing.Withdraw();
        await Task.WhenAll(openTask, withdrawTask);

        Assert.IsNull(listed.Editing.Session);
        using var exclusive = new FileStream(item.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsGreaterThan(0, exclusive.Length);
    }
}
