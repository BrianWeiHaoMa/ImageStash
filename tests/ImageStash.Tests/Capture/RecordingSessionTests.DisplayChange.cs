using Avalonia;
using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Capture;

/// <summary>
/// The display a recording's region was selected on gone, or at other bounds (G15, G35, R2): reported while the region
/// waits, it ends the wait at once without a press; unreported, at Record; before the wait began or after Record was
/// accepted too; and while the recording samples. Each is one failure, the frame and bar gone and no clip left, and the
/// next recording runs.
/// </summary>
public sealed partial class RecordingSessionTests
{
    private const string DisplayGone = "the display its region was on is gone, or changed size or position";

    /// <summary>The region's display moved right, another now primary where it was, so the region's place is still on a display.</summary>
    private static readonly IReadOnlyList<Display> Swapped =
    [
        RecordingScreen.Primary with { IsPrimary = false },
        RecordingScreen.Primary with { Bounds = new PixelRect(1280, 0, 1280, 800) },
    ];

    [TestMethod]
    public async Task AReportedDisplayChangeEndsTheWaitAtOnceWithoutAPressAndTheNextRecordingRuns()
    {
        using var recording = await Recording.Open();
        var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await recording.WhileWaiting();

        recording.Screen.Shown = Swapped;
        recording.Session.DisplaysChanged();

        CollectionAssert.AreEqual(new[] { "show", "close" }, recording.Frame.Calls.ToList(), "the frame and the bar gone with the report");
        var ended = await outcome.WaitAsync(TimeSpan.FromSeconds(10));
        recording.Session.DisplaysChanged();
        recording.Frame.PressRecord();
        Assert.AreEqual(new Failure("Record a clip", "the screen", DisplayGone), ended.Failure);
        Assert.IsEmpty(recording.Stash.WorkFiles(), "nothing written");
        CollectionAssert.AreEqual(new[] { false }, recording.Screen.PointerAsked, "nothing sampled");
        CollectionAssert.AreEqual(new[] { RecordingStage.Waiting, RecordingStage.None }, recording.Changes);
        CollectionAssert.AreEqual(new[] { "show", "close" }, recording.Frame.Calls.ToList(), "nothing after the end");
        Assert.IsFalse(recording.Session.AnyInProgress);
        Assert.IsEmpty(recording.Named, "named once, as the outcome");

        var now = recording.Screen.Shown[1];
        recording.Selection.Answer = new SelectedRegion(now, new PixelRect(1380, 50, 32, 24));
        var next = recording.Session.Record(recording.Store, ThirtySeconds, _ => Task.CompletedTask);
        await recording.WhileWaiting();
        recording.Frame.PressRecord();
        await recording.WhileSampling();
        recording.FirstFrame();
        recording.Clock.Pass(TimeSpan.FromMilliseconds(70));
        recording.Frame.PressStop();
        var saved = await next.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(saved.Succeeded && saved.Value is not null, $"a region on the display where it now is records: {saved.Failure?.Sentence}");
    }

    [TestMethod]
    public async Task AnUnreportedDisplayChangeEndsTheWaitAtRecordWithNothingWritten()
    {
        var opened = 0;
        using var recording = await Recording.Open((_, _, _, name) =>
        {
            opened++;
            return new Failure("Record a clip", name, "never asked");
        });
        var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await recording.WhileWaiting();

        recording.Screen.Shown = [];
        recording.Frame.PressRecord();

        CollectionAssert.AreEqual(new[] { "show", "close" }, recording.Frame.Calls.ToList());
        Assert.IsFalse(recording.Session.RecordingUnfinished, "Record was not accepted");
        var ended = await outcome.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(new Failure("Record a clip", "the screen", DisplayGone), ended.Failure);
        Assert.AreEqual(0, opened, "no clip opened");
        Assert.HasCount(1, recording.Screen.Grabs, "nothing sampled");
    }

    [TestMethod]
    public async Task ADisplayGoneWhileTheOverlayWasUpNeverWaits()
    {
        using var recording = await Recording.Open();
        recording.Selection.AtTheRelease = () => recording.Screen.Shown = Swapped;

        var ended = await recording.Session.Record(recording.Store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit")).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(new Failure("Record a clip", "the screen", DisplayGone), ended.Failure, "its report came before there was a wait to end");
        Assert.IsEmpty(recording.Frame.Calls, "no frame shown over another display");
        Assert.IsFalse(recording.Session.AnyInProgress);
    }

    [TestMethod]
    public async Task ADisplayChangeReportedAfterRecordWasAcceptedButBeforeItStartsWritesNothing()
    {
        var previous = SynchronizationContext.Current;
        var ui = new QueuedContext();
        using var recording = await Recording.Open();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
            DrainUntil(ui, () => recording.Session.RecordingWaiting);

            // The start stays queued behind the report.
            recording.Frame.PressRecord();
            Assert.IsTrue(recording.Session.RecordingUnfinished);
            recording.Screen.Shown = Swapped;
            recording.Session.DisplaysChanged();

            CollectionAssert.AreEqual(new[] { "show", "close" }, recording.Frame.Calls.ToList(), "closed with the report");
            Assert.IsFalse(recording.Session.RecordingUnfinished);
            DrainUntil(ui, () => outcome.IsCompleted);
            Assert.AreEqual(new Failure("Record a clip", "the screen", DisplayGone), outcome.GetAwaiter().GetResult().Failure);
            Assert.IsEmpty(recording.Stash.WorkFiles());
            Assert.HasCount(1, recording.Screen.Grabs);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public async Task AReportedDisplayChangeWhileSamplingEndsItNamedAndLeavesNoClip()
    {
        using var recording = await Recording.Open();
        var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ => throw new AssertFailedException("nothing to commit"));
        await recording.Started();
        recording.StepKeepingUp(140);
        Assert.HasCount(1, recording.Stash.WorkFiles(), "the clip being written");

        recording.Screen.Shown = Swapped;
        recording.Session.DisplaysChanged();
        var ended = await outcome.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(new Failure("Record a clip", "Recording 2026-10-20 17.30.00", DisplayGone), ended.Failure);
        CollectionAssert.AreEqual(new[] { "show", "record", "close" }, recording.Frame.Calls.ToList(), "no saving named");
        Assert.IsEmpty(recording.Stash.WorkFiles(), "discarded as Cancel discards it");
        CollectionAssert.AreEqual(new[] { RecordingStage.Waiting, RecordingStage.Sampling, RecordingStage.None }, recording.Changes);
        Assert.IsEmpty(recording.Named);
    }

    [TestMethod]
    public async Task ADisplayGoneAfterStopLeavesTheClipSaved()
    {
        using var recording = await Recording.Open();
        var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ =>
        {
            recording.Session.DisplaysChanged();
            return Task.CompletedTask;
        });
        await recording.Started();
        recording.FirstFrame();
        recording.Clock.Pass(TimeSpan.FromMilliseconds(70));

        recording.Frame.PressStop();
        recording.Screen.Shown = Swapped;
        recording.Session.DisplaysChanged();
        var saved = await outcome.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(saved.Succeeded && saved.Value is not null, saved.Failure?.Sentence);
        CollectionAssert.AreEqual(new[] { "show", "record", "saving", "close" }, recording.Frame.Calls.ToList());
    }

    [TestMethod]
    public async Task AReportedChangeOfScalingAloneLeavesTheWaitAndTheRecordingRunning()
    {
        using var recording = await Recording.Open();
        var outcome = recording.Session.Record(recording.Store, ThirtySeconds, _ => Task.CompletedTask);
        await recording.WhileWaiting();

        recording.Screen.Shown = [RecordingScreen.Primary with { Scaling = 1.25, WorkingArea = new PixelRect(0, 0, 1280, 740) }];
        recording.Session.DisplaysChanged();
        Assert.IsTrue(recording.Session.RecordingWaiting);
        CollectionAssert.AreEqual(new[] { "show" }, recording.Frame.Calls.ToList());
        recording.Screen.EachGrab = _ => Outcome<MediaFrame>.Of(recording.Screen.Paint(RecordingScreen.Primary, seed: 1));
        recording.Frame.PressRecord();
        await recording.WhileSampling();
        recording.FirstFrame();
        recording.Screen.Shown = [RecordingScreen.Primary];
        recording.Session.DisplaysChanged();
        recording.Clock.Pass(TimeSpan.FromMilliseconds(70));
        recording.Frame.PressStop();
        var saved = await outcome.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(saved.Succeeded && saved.Value is not null, saved.Failure?.Sentence);
    }

    private static void DrainUntil(QueuedContext ui, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(deadline, DateTime.UtcNow, "the session never got there");
            ui.Drain();
            Thread.Sleep(5);
        }
    }
}
