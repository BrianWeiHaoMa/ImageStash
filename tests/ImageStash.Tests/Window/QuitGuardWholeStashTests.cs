using System.Runtime.Versioning;
using ImageStash.Files;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Whole-stash transfers under <see cref="QuitGuard"/> (G3, G8, G30, G35, G36): an unconfirmed <see cref="ImportOffer"/>
/// or a waiting Move…/Export stash…/Import stash… allows immediate clean Quit and aborts the wait without copying; once
/// copying begins (including past the settings switch or import record), Quit warns with <c>Quit anyway</c>, revalidates
/// sticky notices when a new transfer begins copying, and on confirmed Quit closes new admission and cancels in-flight
/// transfers cleanly.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class QuitGuardWholeStashTests
{
    [TestMethod]
    public async Task UnconfirmedImportOfferAllowsImmediateCleanQuit()
    {
        using var walked = await StashWithTray.Open();
        await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var archive = walked.Listed.Stash.Outside("export.zip");
        Assert.IsTrue((await walked.Listed.Stash.Store!.Export(walked.Listed.Settings, archive)).Succeeded);

        walked.Listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await walked.Listed.Transferring.ChooseArchive(null!)).Succeeded);
        Assert.IsNotNull(walked.Listed.Transferring.Offer);
        Assert.IsFalse(walked.Listed.Transferring.Asked);

        walked.ChooseQuit();

        Assert.AreEqual(1, walked.Quits, "an unconfirmed Import stash… offer must not block Quit (G3)");
        Assert.AreEqual(0, walked.Summons);
        Assert.IsEmpty(walked.Listed.Notices.Shown);
    }

    [TestMethod]
    public async Task WaitingExportMoveAndImportAllowImmediateCleanQuitAndCancelTheirWaitsWithoutCopying()
    {
        // 1. Waiting Export stash…
        using (var walked = await StashWithTray.Open())
        {
            await HoldWaitWithImportUndoNotice(walked);
            var archive = walked.Listed.Stash.Outside("waiting-export.zip");
            walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
            var exporting = walked.Page().Export(null!);
            await Handing.Eventually(() => walked.Listed.Transferring.Asked && walked.Listed.Transferring.Busy?.Contains("Waiting", StringComparison.Ordinal) == true);

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "a waiting Export stash… must not block Quit (G3)");
            Assert.AreEqual(0, walked.Summons);

            var outcome = await exporting.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(outcome.Succeeded);
            Assert.IsFalse(File.Exists(archive), "cancelled waiting export must never begin writing the archive");
            Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Exported", StringComparison.Ordinal)));
        }

        // 2. Waiting Move…
        using (var walked = await StashWithTray.Open())
        {
            await HoldWaitWithImportUndoNotice(walked);
            var destination = walked.Listed.Stash.Outside("waiting-move");
            Directory.CreateDirectory(destination);
            walked.Listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(destination);
            var moving = walked.Page().Move(null!);
            await Handing.Eventually(() => walked.Listed.Moving.Asked && walked.Listed.Moving.Busy?.Contains("Waiting", StringComparison.Ordinal) == true);

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "a waiting Move… must not block Quit (G3)");
            Assert.AreEqual(0, walked.Summons);

            var outcome = await moving.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(outcome.Succeeded);
            Assert.IsEmpty(Directory.GetFileSystemEntries(destination), "cancelled waiting Move must never begin copying");
            Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Moved your stash", StringComparison.Ordinal)));
        }

        // 3. Waiting Import stash…
        using (var walked = await StashWithTray.Open())
        {
            await walked.Listed.Stash.ImportFixture("seed", "photo.jpg");
            var archive = walked.Listed.Stash.Outside("waiting-import.zip");
            Assert.IsTrue((await walked.Listed.Stash.Store!.Export(walked.Listed.Settings, archive)).Succeeded);

            await HoldWaitWithImportUndoNotice(walked);
            walked.Listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
            Assert.IsTrue((await walked.Listed.Transferring.ChooseArchive(null!)).Succeeded);
            var importing = walked.Listed.Transferring.ConfirmImport();
            await Handing.Eventually(() => walked.Listed.Transferring.Asked && walked.Listed.Transferring.Busy?.Contains("Waiting", StringComparison.Ordinal) == true);

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "a waiting Import stash… must not block Quit (G3)");
            Assert.AreEqual(0, walked.Summons);

            var outcome = await importing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(outcome.Succeeded);
            Assert.IsNull(walked.Listed.Settings.Current.ImportPending);
            Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Imported", StringComparison.Ordinal)));
        }
    }

    [TestMethod]
    public async Task CopyingExportWarnsWithQuitAnywayAndCancelsCleanlyWithoutPublishingOrRaisingExported()
    {
        using var walked = await StashWithTray.Open();
        var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var catPath = Path.Combine(walked.Listed.Stash.Folder.Root, cat.FileName);
        var archive = walked.Listed.Stash.Outside("existing.zip");
        var sentinel = "keep-existing-archive"u8.ToArray();
        File.WriteAllBytes(archive, sentinel);

        using var hold = new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var exporting = walked.Page().Export(null!);
        await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

        walked.Listed.WindowShowing.Seen(visible: false, minimised: false);
        walked.ChooseQuit();

        Assert.AreEqual(0, walked.Quits);
        Assert.AreEqual(1, walked.Summons);
        var notice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(notice.Text, "exporting");
        Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);

        await NoticeButton.Press(walked.Listed.Notices, notice);
        await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, walked.Quits);

        var outcome = await exporting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        walked.Listed.Stash.Store!.Dispose();

        CollectionAssert.AreEqual(sentinel, File.ReadAllBytes(archive), "existing destination archive must stay untouched");
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.partial"), "cancelled export must delete .partial");
        Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Exported", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task CopyingMoveWarnsWithQuitAnywayAndCancelsPreSwitchCopyViaAbandon()
    {
        using var walked = await StashWithTray.Open();
        var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var catPath = Path.Combine(walked.Listed.Stash.Folder.Root, cat.FileName);
        var destination = walked.Listed.Stash.Outside("move-dest");
        Directory.CreateDirectory(destination);
        var originalFolder = walked.Listed.Settings.Current.StashFolder;

        using var hold = new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        walked.Listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(destination);
        var moving = walked.Page().Move(null!);
        await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

        walked.ChooseQuit();

        Assert.AreEqual(0, walked.Quits);
        Assert.AreEqual(1, walked.Summons);
        var notice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(notice.Text, "moving");
        Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);

        await NoticeButton.Press(walked.Listed.Notices, notice);
        await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, walked.Quits);

        var outcome = await moving.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(HeldFileRetry.CancelledReason, outcome.Failure.Reason);
        walked.Listed.Stash.Store!.Dispose();

        Assert.AreEqual(originalFolder, walked.Listed.Settings.Current.StashFolder);
        Assert.IsNull(walked.Listed.Settings.Current.MoveCopyInProgress, "Abandon must clear MoveCopyInProgress");
        Assert.IsEmpty(Directory.GetFileSystemEntries(destination), "Abandon must remove the partial copy");
        Assert.IsTrue(File.Exists(catPath), "source stash must stay intact");
        Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Moved your stash", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ActiveImportWarnsWithQuitAnywayEvenPastItsRecordAndExitsOnQuitAnyway()
    {
        using var walked = await StashWithTray.Open();
        await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var archive = walked.Listed.Stash.Outside("active-import.zip");
        Assert.IsTrue((await walked.Listed.Stash.Store!.Export(walked.Listed.Settings, archive)).Succeeded);

        var recycleReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRecycle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        walked.Listed.Stash.RecycleBin.BeforeEach = _ =>
        {
            recycleReached.TrySetResult();
            releaseRecycle.Task.GetAwaiter().GetResult();
        };

        walked.Listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await walked.Listed.Transferring.ChooseArchive(null!)).Succeeded);
        var importing = walked.Listed.Transferring.ConfirmImport();
        await recycleReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            walked.ChooseQuit();
            Assert.AreEqual(0, walked.Quits, "Import stash… past its record but not yet ended must still warn (G3)");
            Assert.AreEqual(1, walked.Summons);
            var notice = walked.Listed.Notices.Shown.Single();
            StringAssert.Contains(notice.Text, "importing");
            Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);

            await NoticeButton.Press(walked.Listed.Notices, notice);
            await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, walked.Quits);
        }
        finally
        {
            releaseRecycle.TrySetResult();
        }

        await importing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(walked.Listed.Notices.Shown.Any(n => n.Text.Contains("Imported", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task StickyQuitAnywayRevalidatesWhenExportOrMoveBeginsCopyingAfterEarlierNotice()
    {
        // 1. Export begins copying after an earlier sticky Quit anyway notice from an unsaved edit.
        using (var walked = await StashWithTray.Open())
        {
            var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
            Assert.IsTrue((await walked.Listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
            var session = walked.Listed.Editing.Session!;
            session.Tool = session.Hide();
            session.DragThrough((1, 1), (4, 3));

            walked.ChooseQuit();
            Assert.AreEqual(0, walked.Quits);
            var firstNotice = walked.Listed.Notices.Shown.Single();
            StringAssert.Contains(firstNotice.Text, "cat");

            Assert.IsTrue((await walked.Listed.Editing.Save()).Succeeded);
            var catPath = Path.Combine(walked.Listed.Stash.Folder.Root, (await walked.Listed.Stash.All()).Single().FileName);
            var archive = walked.Listed.Stash.Outside("revalidated-export.zip");
            using var hold = new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
            var exporting = walked.Page().Export(null!);
            await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

            await NoticeButton.Press(walked.Listed.Notices, firstNotice);
            Assert.AreEqual(0, walked.Quits, "stale Quit anyway must not cancel a newly started Export unwarned (G3)");
            var updated = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
            Assert.AreNotSame(firstNotice, updated);
            StringAssert.Contains(updated.Text, "exporting");

            await NoticeButton.Press(walked.Listed.Notices, updated);
            await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, walked.Quits);
            await exporting.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // 2. Move begins copying after an earlier sticky Quit anyway notice from an unsaved edit.
        using (var walked = await StashWithTray.Open())
        {
            var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
            Assert.IsTrue((await walked.Listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
            var session = walked.Listed.Editing.Session!;
            session.Tool = session.Hide();
            session.DragThrough((1, 1), (4, 3));

            walked.ChooseQuit();
            var firstNotice = walked.Listed.Notices.Shown.Single();

            Assert.IsTrue((await walked.Listed.Editing.Save()).Succeeded);
            var catPath = Path.Combine(walked.Listed.Stash.Folder.Root, (await walked.Listed.Stash.All()).Single().FileName);
            var destination = walked.Listed.Stash.Outside("revalidated-move");
            Directory.CreateDirectory(destination);
            using var hold = new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            walked.Listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(destination);
            var moving = walked.Page().Move(null!);
            await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

            await NoticeButton.Press(walked.Listed.Notices, firstNotice);
            Assert.AreEqual(0, walked.Quits, "stale Quit anyway must not cancel a newly started Move unwarned (G3)");
            var updated = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
            Assert.AreNotSame(firstNotice, updated);
            StringAssert.Contains(updated.Text, "moving");

            await NoticeButton.Press(walked.Listed.Notices, updated);
            await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, walked.Quits);
            await moving.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // 3. Export B begins copying after an earlier sticky Quit anyway notice raised for Export A (same transfer kind).
        using (var walked = await StashWithTray.Open())
        {
            var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
            var catPath = Path.Combine(walked.Listed.Stash.Folder.Root, cat.FileName);
            var firstArchive = walked.Listed.Stash.Outside("first-export.zip");
            var secondArchive = walked.Listed.Stash.Outside("second-export.zip");

            Notice firstNotice;
            Task<Outcome> firstExport;
            using (new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(firstArchive);
                firstExport = walked.Page().Export(null!);
                await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

                walked.ChooseQuit();
                Assert.AreEqual(0, walked.Quits);
                firstNotice = walked.Listed.Notices.Shown.Single();
                StringAssert.Contains(firstNotice.Text, "exporting");
            }

            Assert.IsTrue((await firstExport.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);

            using var secondHold = new FileStream(catPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(secondArchive);
            var secondExport = walked.Page().Export(null!);
            await Handing.Eventually(() => walked.Listed.Listing.WholeStashActBegun);

            await NoticeButton.Press(walked.Listed.Notices, firstNotice);
            Assert.AreEqual(0, walked.Quits, "a second Export started after Export A's notice must be re-warned by monotonic ID (G3)");
            var updated = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
            Assert.AreNotSame(firstNotice, updated);
            StringAssert.Contains(updated.Text, "exporting");

            await NoticeButton.Press(walked.Listed.Notices, updated);
            await walked.QuitGuard.Flushing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, walked.Quits);
            await secondExport.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task ConfirmedQuitClosesNewWholeStashTransferAdmission()
    {
        using var walked = await StashWithTray.Open();
        await walked.Listed.Stash.ImportFixture("cat", "still.png");

        walked.ChooseQuit();
        Assert.AreEqual(1, walked.Quits);

        var moveRefused = await walked.Page().Move(null!);
        Assert.IsFalse(moveRefused.Succeeded);
        Assert.AreEqual(QuitGuard.QuittingReason, moveRefused.Failure.Reason);

        var exportRefused = await walked.Page().Export(null!);
        Assert.IsFalse(exportRefused.Succeeded);
        Assert.AreEqual(QuitGuard.QuittingReason, exportRefused.Failure.Reason);

        var importRefused = await walked.Listed.Transferring.ChooseArchive(null!);
        Assert.IsFalse(importRefused.Succeeded);
        Assert.AreEqual(QuitGuard.QuittingReason, importRefused.Failure.Reason);
    }

    [TestMethod]
    public async Task ExportRefusesExtendedPathSpellingOfStandingImportOffer()
    {
        using var walked = await StashWithTray.Open();
        await walked.Listed.Stash.ImportFixture("cat", "still.png");
        var archive = walked.Listed.Stash.Outside("offered.zip");
        Assert.IsTrue((await walked.Listed.Stash.Store!.Export(walked.Listed.Settings, archive)).Succeeded);

        walked.Listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await walked.Listed.Transferring.ChooseArchive(null!)).Succeeded);
        Assert.IsNotNull(walked.Listed.Transferring.Offer);

        var extended = @"\\?\" + Path.GetFullPath(archive);
        walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(extended);
        var refused = await walked.Page().Export(null!);

        Assert.IsFalse(refused.Succeeded);
        Assert.IsTrue(refused.Failure.Refused);
        Assert.AreEqual(Transferring.OfferedFileReason, refused.Failure.Reason);
    }

    private static async Task HoldWaitWithImportUndoNotice(StashWithTray walked)
    {
        var source = walked.Listed.Stash.Outside($"hold-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(source, MediaFixtures.Bytes("still.png"));
        await walked.Listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
        Assert.IsNotEmpty(walked.Listed.Notices.Shown, "import Undo notice holds whole-stash transfers in their wait phase");
    }
}
