using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Sticky <c>Quit anyway</c> revalidation (G3): clicking an older notice's <c>Quit anyway</c> after a new recording,
/// a second file-adding import, or a newly dirtied or <c>Save as new item</c>-retargeted edit started replaces the
/// notice naming all current unfinished work instead of quitting unwarned; <c>Import.Undo</c>, post-commit import
/// presentation, and post-save capture clipboard copy do not block Quit.
/// </summary>
[TestClass]
public sealed class QuitGuardRevalidationTests
{
    [TestMethod]
    public async Task StickyQuitAnywayRewarnsWhenANewRecordingOrSecondAddingImportStarts()
    {
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        using var walked = await StashWithTray.Open([], opener: null, clock);
        var item = await walked.Listed.Stash.ImportFixture("cat", "still.png");

        // 1. Open an unsaved edit and ask Quit -> sticky notice names "cat".
        Assert.IsTrue((await walked.Listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
        var session = walked.Listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));

        walked.ChooseQuit();
        Assert.AreEqual(0, walked.Quits);
        var firstNotice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(firstNotice.Text, "cat");

        // 2. Start a recording while the sticky notice stays open, then click the OLD notice's Quit anyway.
        MediaFrame[] pictures = [walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 1), walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 2)];
        walked.Listed.Screen.EachGrab = index => Outcome<MediaFrame>.Of(pictures[index % 2]);
        walked.Listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, ClipRecording.Region);
        var recording = walked.Listed.RecordClip.StartOrStop();
        await walked.Listed.RecordFromTheWait();
        walked.Listed.StepRecording(70);

        await NoticeButton.Press(walked.Listed.Notices, firstNotice);
        Assert.AreEqual(0, walked.Quits, "clicking stale Quit anyway must not terminate the newly started recording unwarned");
        var secondNotice = walked.Listed.Notices.Shown.Single();
        Assert.AreNotSame(firstNotice, secondNotice);
        StringAssert.Contains(secondNotice.Text, "cat");
        StringAssert.Contains(secondNotice.Text, "recording");

        // 3. Start a file-adding import too, then click the second notice's Quit anyway -> re-warns naming all three.
        var heldImport = new HeldBackFile(MediaFixtures.Path("transparent.png"), "extra.png");
        var importing = walked.Listed.Import.Drop(heldImport.Drop);
        await heldImport.Requested;

        await NoticeButton.Press(walked.Listed.Notices, secondNotice);
        Assert.AreEqual(0, walked.Quits, "clicking stale Quit anyway must not terminate the newly started import unwarned");
        var thirdNotice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(thirdNotice.Text, "cat");
        StringAssert.Contains(thirdNotice.Text, "recording");
        StringAssert.Contains(thirdNotice.Text, "import");

        // 4. Finish the first import and start a second import batch -> clicking third notice re-warns for the second batch.
        heldImport.Release();
        await importing;
        var heldSecond = new HeldBackFile(MediaFixtures.Path("photo.jpg"), "second.jpg");
        var secondImport = walked.Listed.Import.Drop(heldSecond.Drop);
        await heldSecond.Requested;

        await NoticeButton.Press(walked.Listed.Notices, thirdNotice);
        Assert.AreEqual(0, walked.Quits, "a second import batch started after the notice must be re-warned");
        var fourthNotice = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
        Assert.AreNotSame(thirdNotice, fourthNotice);

        // 5. Clicking the latest notice's Quit anyway with no newer work quits once.
        await NoticeButton.Press(walked.Listed.Notices, fourthNotice);
        Assert.AreEqual(1, walked.Quits);

        walked.Listed.Frame.PressCancel();
        await recording;
        heldSecond.Release();
        await secondImport;
    }

    [TestMethod]
    public async Task StickyQuitAnywayRewarnsAfterSaveAsNewItemRetargetsAndDirtiesTheSession()
    {
        using var walked = await StashWithTray.Open();
        var item = await walked.Listed.Stash.ImportFixture("cat", "still.png");
        Assert.IsTrue((await walked.Listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
        var session = walked.Listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));

        walked.ChooseQuit();
        var firstNotice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(firstNotice.Text, "cat");

        // Save as new item retargets the same EditorSession to "cat 2"; dirtying it creates new unsaved work.
        var savedAsNew = await walked.Listed.Editing.SaveAsNewItem();
        Assert.IsTrue(savedAsNew.Succeeded);
        Assert.AreSame(session, walked.Listed.Editing.Session);
        Assert.AreNotEqual(item.Id, session.Item.Id);
        session.Tool = session.Hide();
        session.DragThrough((2, 2), (5, 5));
        Assert.IsTrue(session.WouldLoseChanges);

        await NoticeButton.Press(walked.Listed.Notices, firstNotice);
        Assert.AreEqual(0, walked.Quits, "newly dirtied retargeted edit must be named before quitting");
        var updated = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
        Assert.AreNotSame(firstNotice, updated);
        StringAssert.Contains(updated.Text, session.Item.Name);

        await NoticeButton.Press(walked.Listed.Notices, updated);
        Assert.AreEqual(1, walked.Quits);
    }

    [TestMethod]
    public async Task StickyQuitAnywayRewarnsWhenSameEditBecomesCleanAndThenDirtyAgain()
    {
        using var walked = await StashWithTray.Open();
        var item = await walked.Listed.Stash.ImportFixture("cat", "still.png");
        Assert.IsTrue((await walked.Listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
        var session = walked.Listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));

        walked.ChooseQuit();
        var firstNotice = walked.Listed.Notices.Shown.Single();

        // Undo back to clean, then make a brand-new unsaved edit on the same item.
        session.Undo();
        Assert.IsFalse(session.WouldLoseChanges);
        session.DragThrough((2, 2), (6, 6));
        Assert.IsTrue(session.WouldLoseChanges);

        await NoticeButton.Press(walked.Listed.Notices, firstNotice);
        Assert.AreEqual(0, walked.Quits, "a new edit started after returning clean must be re-warned before quitting (G3)");
        var updated = walked.Listed.Notices.Shown.Last(n => n.Button?.Label == QuitGuard.QuitAnywayLabel);
        Assert.AreNotSame(firstNotice, updated);

        await NoticeButton.Press(walked.Listed.Notices, updated);
        Assert.AreEqual(1, walked.Quits);
    }

    [TestMethod]
    public async Task ImportUndoPostCommitPresentationAndPostSaveCaptureClipboardCopyDoNotBlockQuit()
    {
        // 1. Post-commit Import presentation (FinishPreview) does not block Quit.
        using (var walked = await StashWithTray.Open())
        {
            var presentationReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePresentation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            walked.Listed.Import.FinishPreview = async () =>
            {
                presentationReached.TrySetResult();
                await releasePresentation.Task;
            };
            var source = walked.Listed.Stash.Outside("extra.png");
            File.WriteAllBytes(source, MediaFixtures.Bytes("transparent.png"));
            var importing = walked.Listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
            await presentationReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.IsNull(walked.Listed.Import.AddingBatchId, "files are already added during post-commit presentation");
            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "post-commit import presentation must not block Quit (G3)");

            releasePresentation.SetResult();
            await importing;
        }

        // 2. Import.Undo does not block Quit.
        using (var walked = await StashWithTray.Open())
        {
            var source = walked.Listed.Stash.Outside("undo.png");
            File.WriteAllBytes(source, MediaFixtures.Bytes("still.png"));
            await walked.Listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
            var notice = walked.Listed.Notices.Shown.Single();

            var undoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseUndo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            walked.Listed.Stash.RecycleBin.BeforeEach = _ =>
            {
                undoStarted.TrySetResult();
                releaseUndo.Task.GetAwaiter().GetResult();
            };
            var undoing = walked.Listed.Notices.Undo(notice);
            await undoStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.IsTrue(walked.Listed.Import.Undoing);
            Assert.IsNull(walked.Listed.Import.AddingBatchId);
            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "Import.Undo must not block Quit (G3)");

            releaseUndo.SetResult();
            await undoing;
        }

        // 3. Post-save CaptureEnd clipboard copy does not block Quit.
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        using (var walked = await StashWithTray.Open([], opener: null, clock))
        {
            MediaFrame[] pictures = [walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 1), walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 2)];
            walked.Listed.Screen.EachGrab = index => Outcome<MediaFrame>.Of(pictures[index % 2]);
            walked.Listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, ClipRecording.Region);

            var releaseCopy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            walked.Listed.Clipboard.Hold = releaseCopy.Task;

            var recording = walked.Listed.RecordClip.StartOrStop();
            await walked.Listed.RecordFromTheWait();
            walked.Listed.StepRecording(140);
            walked.Listed.Frame.PressStop();

            await Handing.Eventually(() => walked.Listed.Clipboard.Begun == 1);
            Assert.IsFalse(walked.Listed.RecordClip.RecordingUnfinished, "clip is already saved in the stash during post-save clipboard copy");
            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "post-save clipboard copy must not block Quit (G3)");

            releaseCopy.SetResult();
            await recording.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
