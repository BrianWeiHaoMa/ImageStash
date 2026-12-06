using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Serialization of active <see cref="Handoff.Paste"/> (<c>ActivateAndPaste</c> held open) against same-item
/// <see cref="CaptureNotification"/> Undo and <see cref="Renaming.Rename"/> in both arrival orders (G8, G10, G16):
/// never pastes a deleted or moved file path, records no use on a deleted file, and never deadlocks clipboard clearing
/// or clipboard refresh.
/// </summary>
[TestClass]
public sealed class HandoffPasteMutationTests
{
    [TestMethod]
    public async Task CaptureUndoArrivingDuringActivePasteWaitsUntilPasteFinishesAndEmptiesClipboardWithoutDeadlock()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        listed.CaptureNotification.Raise(cat, CaptureKind.Screenshot, onClipboard: true, lengthMs: null);
        var notice = listed.Notifications.Shown.Single();

        var holdPaste = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Target.HoldPaste = holdPaste.Task;

        var pasting = listed.Handoff.Paste(null!, [cat], RecordingTarget.Relay, new PasteHide(() => true));
        await Handing.Eventually(() => listed.Target.Steps.Contains("activate and paste Relay"));

        // Start CaptureNotification.Undo while ActivateAndPaste is still held open.
        var undoing = listed.Notifications.Undo(notice);
        await Task.Delay(80);
        Assert.IsTrue(File.Exists(cat.FilePath), "file must remain on disk while ActivateAndPaste is in progress (G8)");
        Assert.IsFalse(undoing.IsCompleted, "CaptureNotification.Undo must wait for active paste to finish");

        // Release ActivateAndPaste: paste completes, then Undo removes the file and empties the clipboard without deadlock.
        holdPaste.SetResult();
        var pasteOutcome = await pasting.WaitAsync(TimeSpan.FromSeconds(5));
        await undoing.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(pasteOutcome.Succeeded, pasteOutcome.Failure?.Sentence);
        Assert.IsFalse(File.Exists(cat.FilePath), "Undo removed the file after paste completed");
        Assert.IsNull((await listed.Stash.Store!.Item(cat.Id)).Value);
        Assert.IsNull(listed.Clipboard.Holds, "EmptyClipboardOf completed without deadlock");
    }

    [TestMethod]
    public async Task PasteArrivingDuringCaptureUndoWaitsForRemovalRefusesWithoutPastingAndNeverDeadlocks()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        listed.CaptureNotification.Raise(cat, CaptureKind.Screenshot, onClipboard: true, lengthMs: null);
        var notice = listed.Notifications.Shown.Single();

        // Hold cat.FilePath briefly so CaptureNotification.Undo's store.Remove is actively running on StoreThread.
        Task undoing;
        Task<Outcome> pasting;
        using (TestStash.Hold(cat.FilePath))
        {
            undoing = listed.Notifications.Undo(notice);
            await Task.Delay(120);
            pasting = listed.Handoff.Paste(null!, [cat], RecordingTarget.Relay, new PasteHide(() => true));
            await Task.Delay(80);
        }

        await undoing.WaitAsync(TimeSpan.FromSeconds(5));
        var pasteOutcome = await pasting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsFalse(pasteOutcome.Succeeded, "paste must be refused once Undo removed the item (G8, G16)");
        Assert.IsEmpty(listed.Target.Pasted, "ActivateAndPaste must never run for a removed item");
        Assert.AreEqual(0, (await listed.Stash.Store!.UseHistory(cat.Id)).Value!.Count, "no use recorded on a removed item (G10)");
    }

    [TestMethod]
    public async Task SameItemRenameArrivingDuringActivePasteWaitsUntilPasteFinishesAndRefreshesClipboardWithoutDeadlock()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var oldPath = cat.FilePath;

        var holdPaste = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Target.HoldPaste = holdPaste.Task;

        var pasting = listed.Handoff.Paste(null!, [cat], RecordingTarget.Relay, new PasteHide(() => true));
        await Handing.Eventually(() => listed.Target.Steps.Contains("activate and paste Relay"));

        var renaming = listed.Renaming.Rename(cat, "tiger");
        await Task.Delay(80);
        Assert.IsTrue(File.Exists(oldPath), "file must stay at its handed-over path while ActivateAndPaste is in progress (G8)");
        Assert.IsFalse(renaming.IsCompleted, "same-item Rename must wait for active paste to finish");

        holdPaste.SetResult();
        var pasteOutcome = await pasting.WaitAsync(TimeSpan.FromSeconds(5));
        var renameOutcome = await renaming.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(pasteOutcome.Succeeded, pasteOutcome.Failure?.Sentence);
        Assert.IsTrue(renameOutcome.Succeeded, renameOutcome.Failure?.Sentence);
        var renamedPath = listed.Stash.Folder.InRoot("tiger.png");
        Assert.IsTrue(File.Exists(renamedPath));
        CollectionAssert.AreEqual(new[] { renamedPath }, listed.Clipboard.Holds!.FilePaths.ToList(), "RefreshAfterRename updated clipboard without deadlock");
    }

    [TestMethod]
    public async Task PasteArrivingDuringSameItemRenameWaitsForRenameAndPastesTheNewPathWithoutDeadlock()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");

        Task<Outcome> renaming;
        Task<Outcome> pasting;
        using (TestStash.Hold(cat.FilePath))
        {
            renaming = listed.Renaming.Rename(cat, "tiger");
            await Task.Delay(120);
            pasting = listed.Handoff.Paste(null!, [cat], RecordingTarget.Relay, new PasteHide(() => true));
            await Task.Delay(80);
        }

        var renameOutcome = await renaming.WaitAsync(TimeSpan.FromSeconds(5));
        var pasteOutcome = await pasting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(renameOutcome.Succeeded, renameOutcome.Failure?.Sentence);
        Assert.IsTrue(pasteOutcome.Succeeded, pasteOutcome.Failure?.Sentence);
        var newPath = listed.Stash.Folder.InRoot("tiger.png");
        Assert.HasCount(1, listed.Target.Pasted);
        CollectionAssert.AreEqual(new[] { newPath }, listed.Clipboard.Holds!.FilePaths.ToList(), "paste must carry the renamed file path, never the moved-away old path (G8)");
    }
}
