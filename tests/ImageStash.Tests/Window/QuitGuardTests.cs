using System.Drawing;
using ImageStash.Capture;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Quit ImageStash in the tray menu (G3, G15, G16, G20, F4): quits at once when nothing unfinished is open (including an
/// untouched or undone edit, a blank new text draft, a region only waiting to be recorded, a finished import, or a
/// running Move/Export/Import); names an unsaved edit by its picture's name (typed text counted without losing it), a
/// recording from Record until its clip is saved, and a running import, all in one notice when several are active;
/// summons the hidden window; stays as a refusal does; and exits once on "Quit anyway".
/// </summary>
[TestClass]
public sealed class QuitGuardTests
{
    [TestMethod]
    public async Task CleanQuitQuitsAtOnceWithoutAskingWhenNothingUnfinishedIsActive()
    {
        // Idle stash.
        using (var walked = await StashWithTray.Open())
        {
            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits);
            Assert.AreEqual(0, walked.Summons);
            Assert.IsEmpty(walked.Listed.Notices.Shown);
        }

        // Open edit untouched, changed and undone back, or holding only a blank new text draft.
        using (var walked = await StashWithTray.Open())
        {
            var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
            Assert.IsTrue((await walked.Listed.Editing.Open(cat, EditOrigin.Grid)).Succeeded);
            var session = walked.Listed.Editing.Session!;

            // Changed then undone back.
            session.Tool = session.Hide();
            session.DragThrough((1, 1), (4, 3));
            session.Undo();
            Assert.IsFalse(session.WouldLoseChanges);

            // Blank new text draft nobody typed in.
            session.Tool = session.Text();
            session.Click(4, 4);
            Assert.IsTrue(session.Typing);
            Assert.IsFalse(session.WouldLoseChanges);

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits);
            Assert.AreEqual(0, walked.Summons);
            Assert.IsEmpty(walked.Listed.Notices.Shown);
        }

        // Region only waiting to be recorded (not started yet).
        using (var walked = await StashWithTray.Open())
        {
            walked.Listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, new Avalonia.PixelRect(0, 0, 16, 16));
            var recording = walked.Listed.RecordClip.StartOrStop();
            await walked.Listed.WhileWaiting();

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits);
            Assert.AreEqual(0, walked.Summons);
            Assert.IsEmpty(walked.Listed.Notices.Shown);

            walked.Listed.Frame.PressCancel();
            await recording;
        }

        // Finished import and a running Export stash… (whole-stash acts are not named by Quit).
        using (var walked = await StashWithTray.Open())
        {
            var source = walked.Listed.Stash.Outside("cat.png");
            File.WriteAllBytes(source, MediaFixtures.Bytes("still.png"));
            await walked.Listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
            Assert.IsNull(walked.Listed.Import.Busy);

            // Hold an Export stash… in its wait phase (the import's Undo notice stands).
            var archive = walked.Listed.Stash.Outside("out.zip");
            walked.Listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
            var exporting = walked.Page().Export(null!);
            await Handing.Eventually(() => walked.Listed.Transferring.Asked);

            walked.ChooseQuit();
            Assert.AreEqual(1, walked.Quits, "Quit does not block on a finished import or a running Export stash…");
            Assert.AreEqual(0, walked.Summons);

            walked.Listed.Notices.Close(walked.Listed.Notices.Shown.Single());
            await exporting.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    [TestMethod]
    public async Task QuitNamesUnsavedEditWithWordsStillBeingTypedSummonsHiddenWindowKeepsTypingAndQuitsOnceSaved()
    {
        using var walked = await StashWithTray.Open();
        var item = await walked.Listed.Stash.ImportFixture("the audacity", "still.png");
        Assert.IsTrue((await walked.Listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
        var session = walked.Listed.Editing.Session!;
        session.Tool = session.Text();
        session.Click(4, 4);
        session.SetTypedText("still typing");
        Assert.IsTrue(session.Typing);
        Assert.IsTrue(session.WouldLoseChanges);

        // Hide the window so Quit must summon it.
        walked.Listed.WindowShowing.Seen(visible: false, minimised: false);

        walked.ChooseQuit();

        Assert.AreEqual(0, walked.Quits);
        Assert.AreEqual(1, walked.Summons, "Quit summons the hidden stash window as from the tray");
        Assert.AreEqual(1, walked.QuitKeepForwards, "after the tray menu closes, Quit keeps the summoned window in front");
        var notice = walked.Listed.Notices.Shown.Single();
        Assert.IsTrue(notice.NamesAProblem, "stays past its time as a refusal does (G16)");
        StringAssert.Contains(notice.Text, "the audacity");
        Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);
        Assert.IsTrue(session.Typing, "asking Quit does not close the text field or lose typed words");
        Assert.AreEqual("STILL TYPING", ((TextLayer)session.SelectedLayer!).Text);

        // Past its reading time, the notice stays.
        walked.Listed.Stash.Clock.Now += Notices.LastingAtMost + TimeSpan.FromSeconds(5);
        walked.Listed.Notices.Sweep();
        Assert.HasCount(1, walked.Listed.Notices.Shown);

        // Choosing Quit a second time replaces the earlier notice, leaving one.
        walked.ChooseQuit();
        Assert.AreEqual(0, walked.Quits);
        Assert.HasCount(1, walked.Listed.Notices.Shown);

        // Closing the notice by its × quits nothing.
        walked.Listed.Notices.Close(walked.Listed.Notices.Shown.Single());
        Assert.AreEqual(0, walked.Quits);
        Assert.IsEmpty(walked.Listed.Notices.Shown);

        // After saving the edit, Quit quits at once.
        Assert.IsTrue((await walked.Listed.Editing.Save()).Succeeded);
        var keepForwardsBefore = walked.QuitKeepForwards;
        walked.ChooseQuit();
        Assert.AreEqual(1, walked.Quits);
        Assert.AreEqual(keepForwardsBefore, walked.QuitKeepForwards, "a clean Quit does not try to keep the window forward");
    }

    [TestMethod]
    public async Task QuitNamesARecordingWhileSamplingAndWhileSavingAfterStopAndQuitsOnceSaved()
    {
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var savingReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var realOpener = GifEncoder.Opener(TestStash.ShortRetry);
        ClipOpener gatedOpener = (path, width, height, name) =>
        {
            var opened = realOpener(path, width, height, name);
            return opened.Succeeded
                ? Outcome<IClipEncoder>.Of(new GatedClipEncoder(opened.Value!, savingReached, releaseSave))
                : opened;
        };

        using var walked = await StashWithTray.Open([], gatedOpener, clock);
        MediaFrame[] pictures = [walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 1), walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 2)];
        walked.Listed.Screen.EachGrab = index => Outcome<MediaFrame>.Of(pictures[index % 2]);
        walked.Listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, ClipRecording.Region);

        var recording = walked.Listed.RecordClip.StartOrStop();
        await walked.Listed.RecordFromTheWait();
        walked.Listed.StepRecording(140);

        // While sampling, Quit names the recording.
        walked.ChooseQuit();
        Assert.AreEqual(0, walked.Quits);
        Assert.AreEqual(1, walked.Summons);
        var notice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(notice.Text, "recording");
        Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);
        walked.Listed.Notices.Close(notice);

        // Press Stop: sampling stops, clip is still being written/saved — Quit still names the recording.
        walked.Listed.Frame.PressStop();
        Assert.IsFalse(walked.Listed.Capture.RecordingSampling);
        try
        {
            await savingReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

            walked.ChooseQuit();
            Assert.AreEqual(0, walked.Quits);
            StringAssert.Contains(walked.Listed.Notices.Shown.Single().Text, "recording");
            walked.Listed.Notices.Close(walked.Listed.Notices.Shown.Single());
        }
        finally
        {
            releaseSave.TrySetResult();
        }

        // Once the clip finishes saving into the stash, Quit quits at once.
        await recording.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(walked.Listed.RecordClip.RecordingUnfinished);
        walked.ChooseQuit();
        Assert.AreEqual(1, walked.Quits);
    }

    [TestMethod]
    public async Task QuitNamesEveryUnfinishedActTogetherIncludingARunningImportAndQuitAnywayQuitsOnce()
    {
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        using var walked = await StashWithTray.Open([], opener: null, clock);
        var item = await walked.Listed.Stash.ImportFixture("the audacity", "still.png");

        // 1. Open an unsaved edit.
        Assert.IsTrue((await walked.Listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
        var session = walked.Listed.Editing.Session!;
        session.Tool = session.Hide();
        session.DragThrough((1, 1), (4, 3));

        // 2. Start a recording over it.
        MediaFrame[] pictures = [walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 1), walked.Listed.Screen.Paint(RecordingScreen.Primary, seed: 2)];
        walked.Listed.Screen.EachGrab = index => Outcome<MediaFrame>.Of(pictures[index % 2]);
        walked.Listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, ClipRecording.Region);
        var recording = walked.Listed.RecordClip.StartOrStop();
        await walked.Listed.RecordFromTheWait();
        walked.Listed.StepRecording(70);

        // 3. Hold an import mid-batch too.
        var importReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseImport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        walked.Listed.Import.FinishPreview = async () =>
        {
            importReached.TrySetResult();
            await releaseImport.Task;
        };
        var source = walked.Listed.Stash.Outside("extra.png");
        File.WriteAllBytes(source, MediaFixtures.Bytes("transparent.png"));
        var importing = walked.Listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
        await importReached.Task;

        walked.ChooseQuit();

        Assert.AreEqual(0, walked.Quits);
        var notice = walked.Listed.Notices.Shown.Single();
        StringAssert.Contains(notice.Text, "the audacity", "names the unsaved edit by its picture's name");
        StringAssert.Contains(notice.Text, "recording", "names the recording");
        StringAssert.Contains(notice.Text, "import", "names the running import");
        Assert.AreEqual(QuitGuard.QuitAnywayLabel, notice.Button?.Label);

        // Pressing "Quit anyway" runs the app's one quit once even while unfinished work remains.
        await NoticeButton.Press(walked.Listed.Notices, notice);
        await NoticeButton.Press(walked.Listed.Notices, notice);
        Assert.AreEqual(1, walked.Quits);

        // Clean up background tasks before disposal.
        walked.Listed.Frame.PressCancel();
        await recording;
        releaseImport.SetResult();
        await importing;
    }

    [TestMethod]
    public async Task DirtyQuitBlocksReEntryAndNewProtectedActsWhileFlushingAndDeliversFailureSynchronouslyBeforeShutdown()
    {
        using var walked = await StashWithTray.Open();
        var cat = await walked.Listed.Stash.ImportFixture("cat", "still.png");
        await walked.Listed.Listing.Refresh();
        var settingsPath = MovingStash.SettingsPath(walked.Listed.Stash);

        var events = new List<string>();
        var guard = new QuitGuard(
            walked.Listed.Notices,
            walked.Listed.Editing,
            walked.Listed.Import,
            walked.Listed.RecordClip,
            () => { },
            () => events.Add("shutdown"),
            keeper: walked.Listed.Settings,
            onFlushFailure: failure =>
            {
                App.SettingsWriteFailed(failure, walked.Listed.Notices, openPage: null);
                events.Add("failure:" + failure.Action);
            },
            listing: walked.Listed.Listing);

        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            walked.Listed.Settings.Change(s => s with { Theme = Theme.Dark });
            Assert.IsTrue(walked.Listed.Settings.HasPendingWrite);

            guard.Request();
            // Re-entry while flushing must do nothing.
            guard.Request();

            Assert.IsTrue(guard.Quitting);
            Assert.IsEmpty(events, "shutdown waits for dirty settings flush");

            // New protected acts must be refused while flushing.
            var refusedDelete = await walked.Listed.Deletion.Delete([cat]);
            Assert.AreEqual(Failure.Refusal(Deletion.Action, Notices.Describe([cat]), QuitGuard.QuittingReason), refusedDelete.Failure);

            await guard.Flushing.WaitAsync(TimeSpan.FromSeconds(10));
        }

        CollectionAssert.AreEqual(new[] { "failure:Save settings", "shutdown" }, events, "failure is delivered synchronously before shutdown");
        Assert.IsTrue(walked.Listed.Notices.Shown.Any(notice => notice.Text.Contains("Save settings", StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class GatedClipEncoder(IClipEncoder inner, TaskCompletionSource reached, TaskCompletionSource release) : IClipEncoder
    {
        public long BytesWritten => inner.BytesWritten;

        public Outcome Append(MediaFrame frame, long atMs) => inner.Append(frame, atMs);

        public Outcome<GifClip?> Stop(long atMs)
        {
            reached.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            return inner.Stop(atMs);
        }

        public void Cancel() => inner.Cancel();
    }
}
