using System.Diagnostics;
using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Store;

/// <summary>
/// Cancellation of <see cref="StashExport"/>, <see cref="StashMove"/>, and <see cref="StashImport"/> on confirmed Quit
/// (G3, G28, G30, G35, G36, R2): pre-commit work aborts promptly across chunks, held-file retries, and pre-rename/pre-switch
/// boundaries while cleaning up temporary files and records; post-commit work exits promptly leaving its recovery marker
/// finishable at the next start.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class StashExportMoveImportCancellationTests
{
    private readonly List<Failure> failures = [];

    private SettingsKeeper Keeper(TestStash stash) => MovingStash.Keeper(stash, failures);

    [TestMethod]
    public async Task ExportCancelledMidCopyDeletesPartialPreservesExistingArchiveAndDisposesPromptly()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        await stash.ImportFixture("one", "still.png");
        await stash.ImportFixture("two", "transparent.png");
        var keeper = Keeper(stash);
        var archive = stash.Outside("existing.zip");
        var sentinel = "original-zip-bytes"u8.ToArray();
        File.WriteAllBytes(archive, sentinel);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<TransferProgress>(told =>
        {
            if (told.Phase == TransferPhase.Writing && told.Done == 1)
            {
                cts.Cancel();
            }
        });

        var outcome = await stash.Store!.Export(keeper, archive, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        CollectionAssert.AreEqual(sentinel, File.ReadAllBytes(archive), "cancelled export must never overwrite an existing destination archive");
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.partial"), "cancelled export must delete its .partial file");
        stash.Store.Dispose();
    }

    [TestMethod]
    public async Task ExportCancelledDuringHeldFileRetryStopsPromptlyWithoutWaitingFullRetryDuration()
    {
        using var stash = new TestStash { Retry = HeldFileRetry.Duration };
        // Use the real 5-second HeldFileRetry.Duration so cancelling during retry proves it aborts promptly.
        await stash.OpenCleanly();
        var item = await stash.ImportFixture("held", "still.png");
        var keeper = Keeper(stash);
        var archive = stash.Outside("held-export.zip");
        var sentinel = "keep-me"u8.ToArray();
        File.WriteAllBytes(archive, sentinel);

        using var hold = new FileStream(Path.Combine(stash.Folder.Root, item.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new SyncProgress<TransferProgress>(told =>
        {
            if (told.Phase == TransferPhase.Writing)
            {
                started.TrySetResult();
            }
        });

        var exporting = stash.Store!.Export(keeper, archive, progress, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var elapsed = Stopwatch.StartNew();
        cts.Cancel();

        var outcome = await exporting.WaitAsync(TimeSpan.FromSeconds(3));
        elapsed.Stop();

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        Assert.IsLessThan(TimeSpan.FromSeconds(3), elapsed.Elapsed, "held-file retry must abort promptly on cancel instead of waiting 5 s");
        CollectionAssert.AreEqual(sentinel, File.ReadAllBytes(archive));
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.partial"));
    }

    [TestMethod]
    public async Task ExportCancelledBeforeFinalRenameDoesNotPublishArchiveAndDeletesPartial()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        await stash.ImportFixture("one", "still.png");
        var keeper = Keeper(stash);
        var archive = stash.Outside("pre-rename.zip");
        var sentinel = "do-not-replace"u8.ToArray();
        File.WriteAllBytes(archive, sentinel);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<TransferProgress>(told =>
        {
            // Cancel right as the final entry finishes writing, strictly before File.Move(partial, archive, overwrite: true).
            if (told.Phase == TransferPhase.Writing && told.Done == told.Total && told.Total > 0)
            {
                cts.Cancel();
            }
        });

        var outcome = await stash.Store!.Export(keeper, archive, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        CollectionAssert.AreEqual(sentinel, File.ReadAllBytes(archive), "pre-rename cancel must not publish .partial over the destination");
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.partial"));
    }

    [TestMethod]
    public async Task MoveCancelledPreSwitchAbandonsPartialCopyClearsMoveCopyInProgressAndKeepsSourceIntact()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        await stash.ImportFixture("one", "still.png");
        await stash.ImportFixture("two", "transparent.png");
        var keeper = Keeper(stash);
        var destination = stash.Outside("move-cancelled");
        Directory.CreateDirectory(destination);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<MoveProgress>(told =>
        {
            // Cancel after stash.db has been copied into destination, before switching settings.
            if (told.Phase == MovePhase.Copying && told.Done == 1)
            {
                cts.Cancel();
            }
        });

        var originalFolder = keeper.Current.StashFolder;
        var outcome = await stash.Store!.Move(keeper, destination, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsNull(outcome.Value, "pre-switch cancel must not report a switched folder");
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        Assert.IsNull(keeper.Current.MoveCopyInProgress, "Abandon must clear MoveCopyInProgress");
        Assert.AreEqual(originalFolder, keeper.Current.StashFolder);
        Assert.IsEmpty(Directory.GetFileSystemEntries(destination), "Abandon must delete the partial copy");
        Assert.HasCount(2, await stash.All(), "source stash must remain intact and usable");
    }

    [TestMethod]
    public async Task MoveCancelledPostSwitchExitsPromptlyAndFinishAtStartRemovesOldFolder()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        await stash.ImportFixture("one", "still.png");
        var keeper = Keeper(stash);
        var oldFolder = stash.Folder.Root;
        var destination = stash.Outside("move-post-switch");
        Directory.CreateDirectory(destination);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<MoveProgress>(told =>
        {
            if (told.Phase == MovePhase.Removing && told.Done == 0)
            {
                cts.Cancel();
            }
        });

        var outcome = await stash.Store!.Move(keeper, destination, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(destination, outcome.Value, "post-switch cancel still carries the switched folder");
        Assert.AreEqual(destination, keeper.Current.StashFolder);
        Assert.AreEqual(oldFolder, keeper.Current.PreviousStashFolderPendingRemoval);
        stash.Store.Dispose();

        var finishFailures = await StashMove.FinishAtStart(keeper, destination, TestStash.ShortRetry);
        Assert.IsEmpty(finishFailures);
        Assert.IsNull(keeper.Current.PreviousStashFolderPendingRemoval);
        Assert.IsFalse(Directory.Exists(oldFolder), "next start finishes removing the old folder");
    }

    [TestMethod]
    public async Task ImportCancelledPreRecordDeletesStagingFolderAndLeavesCurrentStashUntouched()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("imported-one", "still.png");
        await source.ImportFixture("imported-two", "transparent.png");
        var archive = source.Outside("import-cancel.zip");
        Assert.IsTrue((await source.Store!.Export(Keeper(source), archive)).Succeeded);

        using var target = new TestStash();
        await target.OpenCleanly();
        await target.ImportFixture("original", "photo.jpg");
        var keeper = Keeper(target);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<TransferProgress>(told =>
        {
            if (told.Phase == TransferPhase.Extracting && told.Done == 1)
            {
                cts.Cancel();
            }
        });

        var outcome = await target.Store!.Import(keeper, archive, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsNull(outcome.Value);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        Assert.IsNull(keeper.Current.ImportPending, "pre-record cancel must not write ImportPending");
        var parent = Path.GetDirectoryName(target.Folder.Root)!;
        Assert.IsEmpty(Directory.GetDirectories(parent, Path.GetFileName(target.Folder.Root) + ".importing-*"), "pre-record cancel must delete staging folder");
        var remaining = await target.All();
        Assert.HasCount(1, remaining);
        Assert.AreEqual("original", remaining[0].Name);
    }

    [TestMethod]
    public async Task ImportCancelledPostRecordExitsPromptlyAndFinishAtStartCompletesReplacement()
    {
        using var source = new TestStash();
        await source.OpenCleanly();
        await source.ImportFixture("imported-one", "still.png");
        await source.ImportFixture("imported-two", "transparent.png");
        var archive = source.Outside("import-post-record.zip");
        Assert.IsTrue((await source.Store!.Export(Keeper(source), archive)).Succeeded);

        using var target = new TestStash();
        await target.OpenCleanly();
        await target.ImportFixture("original", "photo.jpg");
        var keeper = Keeper(target);

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<TransferProgress>(told =>
        {
            if (told.Phase == TransferPhase.Replacing && told.Done == 0)
            {
                cts.Cancel();
            }
        });

        var outcome = await target.Store!.Import(keeper, archive, progress, cts.Token);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(target.Folder.Root, outcome.Value, "post-record cancel still carries the replaced stash folder");
        Assert.IsNotNull(keeper.Current.ImportPending);
        target.Store.Dispose();

        var finishFailures = await StashImport.FinishAtStart(keeper, target.RecycleBin, target.Folder.Root, TestStash.ShortRetry);
        Assert.IsEmpty(finishFailures);
        Assert.IsNull(keeper.Current.ImportPending);

        await target.OpenCleanly();
        var items = await target.All();
        Assert.HasCount(2, items);
        CollectionAssert.AreEquivalent(new[] { "imported-one", "imported-two" }, items.Select(i => i.Name).ToArray());
    }

    /// <summary>Synchronous <see cref="IProgress{T}"/> so tests cancel on the exact store-thread callback without thread-pool lag.</summary>
    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
