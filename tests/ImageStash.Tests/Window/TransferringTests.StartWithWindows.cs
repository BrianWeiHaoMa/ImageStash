using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

public sealed partial class TransferringTests
{
    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ExportWaitsForInFlightStartWithWindowsToggleSoArchiveCarriesSettledChoice()
    {
        using var source = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        await source.Stash.ImportFixture("cat", "still.png");
        var archive = source.Stash.Outside("settled-startup.zip");
        source.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var page = source.Page();
        var settingsPath = MovingStash.SettingsPath(source.Stash);

        Task<Outcome> toggling;
        Task<Outcome> exporting;
        using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            toggling = page.SetStartWithWindows(false);
            exporting = page.Export(null!);
            await Handing.Eventually(() => source.Transferring.Asked && source.Transferring.ExportLine?.Contains("Start with Windows", StringComparison.Ordinal) == true);
            Assert.IsFalse(exporting.IsCompleted, "Export must wait for in-flight Start with Windows persistence (G36)");
        }

        Assert.IsTrue((await toggling.WaitAsync(TimeSpan.FromSeconds(10))).Succeeded);
        var exported = await exporting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);
        Assert.IsFalse(MovingStash.Saved(source.Stash).StartWithWindows);

        // Import the archive into a second stash whose default StartWithWindows is true.
        using var target = await ListedStash.Open();
        Assert.IsTrue(target.Settings.Current.StartWithWindows);
        var imported = await target.ImportStash(archive);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        Assert.IsFalse(target.Settings.Current.StartWithWindows, "settled Off choice must travel in the exported archive (G36)");
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ExportWaitsThroughRefusedStartWithWindowsToggleExplainingRefusalAndArchivingSettledState()
    {
        using var source = await ListedStash.Open();
        await source.Stash.ImportFixture("cat", "still.png");
        var archive = source.Stash.Outside("refused-startup.zip");
        source.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var page = source.Page();
        var settingsPath = MovingStash.SettingsPath(source.Stash);

        Outcome toggleOutcome;
        Outcome exportOutcome;
        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var toggling = page.SetStartWithWindows(false);
            var exporting = page.Export(null!);
            toggleOutcome = await toggling.WaitAsync(TimeSpan.FromSeconds(10));
            exportOutcome = await exporting.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.IsFalse(toggleOutcome.Succeeded, "held settings file refuses Start with Windows change");
        Assert.AreEqual(toggleOutcome.Failure!.Sentence, page.WarningOf(SettingsPage.StartWithWindowsTitle), "toggle refusal stays explained on its row (G35)");
        Assert.IsTrue(exportOutcome.Succeeded, exportOutcome.Failure?.Sentence);
        Assert.IsTrue(source.Settings.Current.StartWithWindows);

        using var target = await ListedStash.Open();
        Assert.IsTrue((await target.Settings.ChangeNow(s => s with { StartWithWindows = false })).Succeeded);
        Assert.IsTrue((await target.ImportStash(archive)).Succeeded);
        Assert.IsTrue(target.Settings.Current.StartWithWindows, "archive carries the settled On state after the refused toggle");
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ExportWaitingOnInFlightStartWithWindowsEndsPromptlyOnQuitCancellation()
    {
        using var walked = await StashWithTray.Open();
        await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var archive = walked.Listed.Stash.Outside("cancelled-startup.zip");
        walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var settingsPath = MovingStash.SettingsPath(walked.Listed.Stash);

        var releaseToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var toggleEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldToggle = walked.Listed.Settings.RunStartWithWindows(async () =>
        {
            toggleEntered.TrySetResult();
            await releaseToggle.Task;
            return Outcome.Done;
        });
        await toggleEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<Outcome> exporting;
        try
        {
            exporting = walked.Page().Export(null!);
            await Handing.Eventually(() => walked.Listed.Transferring.Asked && walked.Listed.Transferring.ExportLine?.Contains("Start with Windows", StringComparison.Ordinal) == true);

            // Quit cancels Export's wait immediately even while the Start with Windows task is still blocked.
            walked.ChooseQuit();
            var outcome = await exporting.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(outcome.Succeeded);
            Assert.AreEqual(QuitGuard.QuittingReason, outcome.Failure.Reason);
            Assert.IsFalse(File.Exists(archive), "cancelled export must write no archive");
            Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Exported", StringComparison.Ordinal)));
        }
        finally
        {
            releaseToggle.TrySetResult();
            await heldToggle.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, walked.Quits);
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task DirectStoreExportWaitsForInFlightStartWithWindowsAndHonorsCancellation()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        await stash.ImportFixture("cat", "still.png");
        var failures = new List<Failure>();
        var keeper = MovingStash.Keeper(stash, failures);
        var archive = stash.Outside("direct-store.zip");

        var toggleEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = keeper.RunStartWithWindows(async () =>
        {
            toggleEntered.TrySetResult();
            await releaseToggle.Task;
            return await keeper.ChangeNow(s => s with { StartWithWindows = false });
        });
        await toggleEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // 1. Cancellation aborts direct Store export while waiting on Start with Windows.
            using (var cancel = new CancellationTokenSource())
            {
                var cancelledArchive = stash.Outside("direct-cancelled.zip");
                var cancelledExport = store.Export(keeper, cancelledArchive, cancel: cancel.Token);
                // StoreThread answers reads only once Export enters WaitAnsweringReads for StartWithWindowsInFlight.
                Assert.IsTrue((await store.All()).Succeeded);
                Assert.IsFalse(cancelledExport.IsCompleted);
                cancel.Cancel();
                var outcome = await cancelledExport.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsFalse(outcome.Succeeded);
                Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
                Assert.IsFalse(File.Exists(cancelledArchive));
            }

            // 2. Normal export waits until Start with Windows finishes and snapshots Off.
            var exporting = store.Export(keeper, archive);
            Assert.IsTrue((await store.All()).Succeeded);
            Assert.IsFalse(exporting.IsCompleted);
            releaseToggle.TrySetResult();
            Assert.IsTrue((await inFlight.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
            Assert.IsTrue((await exporting.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        }
        finally
        {
            releaseToggle.TrySetResult();
            await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
        }

        using var target = await ListedStash.Open();
        Assert.IsTrue((await target.ImportStash(archive)).Succeeded);
        Assert.IsFalse(target.Settings.Current.StartWithWindows);
    }
}
