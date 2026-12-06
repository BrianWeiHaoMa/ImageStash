using Avalonia;
using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Capture;

/// <summary>
/// Recording failure and cancel teardown in <see cref="CaptureSession"/> (G15, G34, G35, R2):
/// failed start clears <see cref="CaptureSession.RecordingWaiting"/> and <see cref="CaptureSession.RecordingUnfinished"/>
/// and closes the frame/bar before awaiting <c>Ended</c>/<c>DiscardClip</c>; cancelling or failing mid-clip closes the
/// frame/bar before teardown so no dead buttons stay clickable; throwing <see cref="ClipOpener"/> aborts cleanly and
/// discards any work file; and <see cref="IScreen.ExcludeFromCapture"/> refusal aborts before recording starts.
/// </summary>
[TestClass]
public sealed class RecordingSessionTeardownTests
{
    private static readonly PixelRect Region = new(100, 50, 32, 24);

    private static readonly RecordingOptions ThirtySeconds = new(TimeSpan.FromSeconds(30), Pointer: true);

    [TestMethod]
    public async Task FailedFrameRecordingClearsWaitingAndUnfinishedAndClosesFrameBeforeTeardownAwaits()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var screen = new RecordingScreen();
        screen.Paint(RecordingScreen.Primary, seed: 1);
        var selection = new PresetRegionSelection { Answer = new SelectedRegion(RecordingScreen.Primary, Region) };
        var frame = new PresetRecordingFrame
        {
            RecordingAnswer = new Failure(Recorder.Action, RecordingFrame.Title, "Windows would not show the frame around the region"),
        };
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var cancelStarted = new ManualResetEventSlim();
        var allowCancelFinish = new ManualResetEventSlim();
        var encoder = new BlockingCancelEncoder(cancelStarted, allowCancelFinish);
        var session = new CaptureSession(screen, selection, frame, (_, _, _, _) => Outcome<IClipEncoder>.Of(encoder), clock, _ => { });

        var recordTask = session.Record(store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await Eventually(() => session.RecordingWaiting);
        frame.PressRecord();

        // While running.Ended is still blocked inside encoder.Cancel(), Waiting and RecordingUnfinished must ALREADY be cleared and the frame closed.
        Assert.IsTrue(cancelStarted.Wait(TimeSpan.FromSeconds(5)), "encoder.Cancel was entered");
        Assert.AreEqual(RecordingStage.None, session.Stage, "Stage must be None during failed-start cleanup");
        Assert.IsFalse(session.RecordingWaiting, "RecordingWaiting must be cleared before awaiting Ended/DiscardClip");
        Assert.IsFalse(session.RecordingUnfinished, "RecordingUnfinished must be false during failed-start cleanup");
        CollectionAssert.Contains(frame.Calls.ToList(), "close", "frame/bar must be closed before awaiting teardown");

        allowCancelFinish.Set();
        var outcome = await recordTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(1, frame.Calls.Count(c => c == "close"), "frame.Close is called once");
        Assert.IsEmpty(stash.WorkFiles());
        Assert.IsFalse(session.AnyInProgress);
    }

    [TestMethod]
    public async Task CancelWhileSamplingClosesFrameBeforeTeardownAwaits()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var screen = new RecordingScreen();
        screen.Paint(RecordingScreen.Primary, seed: 1);
        var selection = new PresetRegionSelection { Answer = new SelectedRegion(RecordingScreen.Primary, Region) };
        var frame = new PresetRecordingFrame();
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var cancelStarted = new ManualResetEventSlim();
        var allowCancelFinish = new ManualResetEventSlim();
        var encoder = new BlockingCancelEncoder(cancelStarted, allowCancelFinish);
        var session = new CaptureSession(screen, selection, frame, (_, _, _, _) => Outcome<IClipEncoder>.Of(encoder), clock, _ => { });

        var recordTask = session.Record(store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await Eventually(() => session.RecordingWaiting);
        frame.PressRecord();
        await Eventually(() => session.RecordingSampling);

        frame.PressCancel();

        Assert.IsTrue(cancelStarted.Wait(TimeSpan.FromSeconds(5)), "encoder.Cancel was entered");
        Assert.AreEqual(RecordingStage.None, session.Stage);
        Assert.IsFalse(session.RecordingUnfinished);
        CollectionAssert.Contains(frame.Calls.ToList(), "close", "bar must close immediately on Cancel so Stop/Cancel cannot be clicked during teardown");

        allowCancelFinish.Set();
        var outcome = await recordTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(outcome.Succeeded && outcome.Value is null);
        Assert.AreEqual(1, frame.Calls.Count(c => c == "close"), "frame.Close is called once");
    }

    [TestMethod]
    public async Task MidClipGrabFailureClearsUnfinishedAndClosesFrameBeforeTeardownAwaits()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var screen = new RecordingScreen();
        var picture = screen.Paint(RecordingScreen.Primary, seed: 1);
        var refused = new Failure("Grab the screen", "the display", "access is denied");
        screen.EachGrab = index => index <= 1 ? Outcome<MediaFrame>.Of(picture) : refused;
        var selection = new PresetRegionSelection { Answer = new SelectedRegion(RecordingScreen.Primary, Region) };
        var frame = new PresetRecordingFrame();
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var cancelStarted = new ManualResetEventSlim();
        var allowCancelFinish = new ManualResetEventSlim();
        var encoder = new BlockingCancelEncoder(cancelStarted, allowCancelFinish);
        var session = new CaptureSession(screen, selection, frame, (_, _, _, _) => Outcome<IClipEncoder>.Of(encoder), clock, _ => { });

        var recordTask = session.Record(store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await Eventually(() => session.RecordingWaiting);
        frame.PressRecord();
        await Eventually(() => session.RecordingSampling);

        // First grab succeeds, second grab fails and triggers encoder.Cancel().
        SteppedRecorder.StepKeepingUp(clock, (Recorder)frame.Readings!, 70);

        Assert.IsTrue(cancelStarted.Wait(TimeSpan.FromSeconds(5)), "encoder.Cancel was entered");
        await Eventually(() => !session.RecordingUnfinished && frame.Calls.Contains("close"));
        Assert.AreEqual(RecordingStage.None, session.Stage);
        Assert.IsFalse(session.RecordingUnfinished, "RecordingUnfinished must be cleared before awaiting teardown on mid-clip failure");
        CollectionAssert.Contains(frame.Calls.ToList(), "close", "frame/bar must close before teardown on mid-clip failure");

        allowCancelFinish.Set();
        var outcome = await recordTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(refused, outcome.Failure);
        Assert.AreEqual(1, frame.Calls.Count(c => c == "close"));
    }

    [TestMethod]
    public async Task ThrowingOpenClipReturnsFailureClearsWaitingAndDiscardsWorkFile()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var screen = new RecordingScreen();
        screen.Paint(RecordingScreen.Primary, seed: 1);
        var selection = new PresetRegionSelection { Answer = new SelectedRegion(RecordingScreen.Primary, Region) };
        var frame = new PresetRecordingFrame();
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var session = new CaptureSession(screen, selection, frame, (workPath, _, _, _) =>
        {
            File.WriteAllBytes(workPath, [1, 2, 3]);
            throw new OutOfMemoryException("simulated open failure");
        }, clock, _ => { });

        var recordTask = session.Record(store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await Eventually(() => session.RecordingWaiting);
        frame.PressRecord();

        var outcome = await recordTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(outcome.Succeeded, "throwing openClip must return a Failure rather than fault the task (G35)");
        Assert.AreEqual(Recorder.Action, outcome.Failure.Action);
        Assert.AreEqual(RecordingStage.None, session.Stage);
        Assert.IsFalse(session.AnyInProgress);
        Assert.IsEmpty(stash.WorkFiles(), "partial work file left by throwing openClip is discarded");
        CollectionAssert.AreEqual(new[] { "show", "close" }, frame.Calls.ToList());
    }

    [TestMethod]
    public async Task ExcludeFromCaptureRefusalOnFrameShowAbortsCleanly()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var screen = new RecordingScreen();
        screen.Paint(RecordingScreen.Primary, seed: 1);
        var selection = new PresetRegionSelection { Answer = new SelectedRegion(RecordingScreen.Primary, Region) };
        var frame = new PresetRecordingFrame
        {
            ShowAnswer = new Failure(Recorder.Action, RecordingFrame.Title, "access is denied"),
        };
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var session = new CaptureSession(screen, selection, frame, GifEncoder.Opener(TestStash.ShortRetry), clock, _ => { });

        var outcome = await session.Record(store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(new Failure(Recorder.Action, "the screen", "access is denied"), outcome.Failure);
        Assert.AreEqual(RecordingStage.None, session.Stage);
        Assert.IsFalse(session.AnyInProgress);
        Assert.IsEmpty(stash.WorkFiles());
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.IsLessThan(deadline, DateTime.UtcNow, "condition did not become true in time");
            await Task.Delay(5);
        }
    }

    private sealed class BlockingCancelEncoder(ManualResetEventSlim cancelStarted, ManualResetEventSlim allowFinish) : IClipEncoder
    {
        public long BytesWritten => 0;

        public Outcome Append(MediaFrame frame, long atMs) => Outcome.Done;

        public Outcome<GifClip?> Stop(long atMs) => Outcome<GifClip?>.Of(null);

        public void Cancel()
        {
            cancelStarted.Set();
            allowFinish.Wait(TimeSpan.FromSeconds(10));
        }
    }
}
