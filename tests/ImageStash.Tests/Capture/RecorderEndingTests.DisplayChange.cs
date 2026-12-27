using Avalonia;
using ImageStash.Capture;
using ImageStash.Seams;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Capture;

/// <summary>
/// The region's display gone, or no longer at the bounds it had, while a recording samples (G15, G35): seen before a grab,
/// after one that itself succeeded, or at a reported change between ticks, it ends the recording as one failure, no
/// sample it surrounds reaching the encoder; a recording Stop or the cap already ended keeps what was sampled before it.
/// </summary>
public sealed partial class RecorderEndingTests
{
    private static readonly Failure DisplayGone = new("Record a clip", SteppedRecorder.Clip, "the display its region was on is gone, or changed size or position");

    /// <summary>Another display where the region's was, the region's own moved beside it: a grab there still succeeds.</summary>
    private static readonly IReadOnlyList<Display> Swapped =
    [
        SteppedRecorder.Display with { IsPrimary = false },
        SteppedRecorder.Display with { Bounds = new PixelRect(64, 0, 64, 48) },
    ];

    [TestMethod]
    public async Task ASampleWhoseDisplayIsSwappedDuringItsGrabNeverReachesTheEncoderAndEndsTheRecording()
    {
        var recording = new SteppedRecorder();
        recording.WhileGrabbing = index =>
        {
            if (index == 2)
            {
                recording.Screen.Shown = Swapped;
            }
        };
        recording.Start();

        recording.StepKeepingUp(140);
        var ended = await recording.Ended();

        Assert.HasCount(3, recording.Screen.Grabs, "the third grab was made, and succeeded");
        Assert.AreEqual(DisplayGone, ended.Failure);
        CollectionAssert.AreEqual(new[] { 0, 1 }, recording.Encoder.Appends.Select(a => a.Mark).ToList(), "its pixels never reach the encoder");
        Assert.IsTrue(recording.Encoder.Cancelled && recording.Encoder.StoppedAt is null, "the clip is not finished");
        Assert.AreEqual(0, recording.Recorder.FramesHeld);
        Assert.IsFalse(await recording.Recorder.SamplingEnded, "nothing is being saved");
    }

    [TestMethod]
    public async Task ADisplayGoneBeforeATickIsNamedForItselfAndNothingIsGrabbed()
    {
        var recording = new SteppedRecorder();
        recording.Start();
        recording.StepKeepingUp(70);

        recording.Screen.Shown = [];
        recording.Step(70);
        var ended = await recording.Ended();

        Assert.AreEqual(DisplayGone, ended.Failure, "not the grab's own refusal");
        Assert.HasCount(2, recording.Screen.Grabs);
    }

    [TestMethod]
    public async Task AReportedChangeEndsTheSamplingAtOnceThoughTheQueueIsFullAndNoTickComes()
    {
        var recording = new SteppedRecorder();
        recording.Encoder.Hold();
        recording.Start();
        recording.Step(0);
        recording.Encoder.WaitForAppendsBegun(1);
        // Two frames fill the queue; the tick at 210 is skipped.
        recording.Step(70);
        recording.Step(70);
        recording.Step(70);
        Assert.HasCount(3, recording.Screen.Grabs, "the last tick was skipped");

        recording.Screen.Shown = Swapped;
        recording.Recorder.DisplaysChanged();

        Assert.IsFalse(recording.Recorder.Sampling, "ended by the report itself");
        recording.Recorder.Stop();
        recording.Encoder.LetAllThrough();
        var ended = await recording.Ended();
        Assert.AreEqual(DisplayGone, ended.Failure);
        CollectionAssert.AreEqual(new[] { 0 }, recording.Encoder.Appends.Select(a => a.Mark).ToList(), "the queue let go");
    }

    [TestMethod]
    public async Task AReportedChangeOfScalingAloneEndsNothing()
    {
        var recording = new SteppedRecorder();
        recording.Start();
        recording.StepKeepingUp(70);

        recording.Screen.Shown = [SteppedRecorder.Display with { Scaling = 1.25, WorkingArea = new PixelRect(0, 0, 64, 40) }];
        recording.Recorder.DisplaysChanged();
        recording.Step(70);
        recording.Encoder.WaitForAppends(3);
        recording.Recorder.Stop();
        var ended = await recording.Ended();

        Assert.IsTrue(ended.Succeeded, ended.Failure?.Sentence);
        Assert.AreEqual(3, ended.Value!.FrameCount);
    }

    [TestMethod]
    public async Task AStopInsideTheGrabTheChangeCrossesKeepsTheClipWithoutThatSample()
    {
        var recording = new SteppedRecorder();
        recording.WhileGrabbing = index =>
        {
            if (index == 2)
            {
                recording.Clock.Pass(TimeSpan.FromMilliseconds(10));
                recording.Recorder.Stop();
                recording.Screen.Shown = Swapped;
            }
        };
        recording.Start();

        recording.StepKeepingUp(140);
        var ended = await recording.Ended();
        recording.Recorder.DisplaysChanged();

        Assert.IsTrue(ended.Succeeded, ended.Failure?.Sentence);
        CollectionAssert.AreEqual(new[] { 0, 1 }, recording.Encoder.Appends.Select(a => a.Mark).ToList(), "the sample the change crossed dropped");
        Assert.AreEqual(150L, recording.Encoder.StoppedAt, "the clip finished at Stop");
        Assert.IsFalse(recording.Encoder.Cancelled);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "reported between ticks")]
    [DataRow(false, DisplayName = "during a grab")]
    public async Task AChangeSeenPastTheCapsMomentKeepsTheClipEndedAtTheCap(bool reported)
    {
        var recording = new SteppedRecorder();
        recording.WhileGrabbing = index =>
        {
            if (index == 2 && !reported)
            {
                recording.Clock.Pass(TimeSpan.FromMilliseconds(30));
                recording.Screen.Shown = Swapped;
            }
        };
        recording.Start(cap: TimeSpan.FromMilliseconds(150));
        recording.StepKeepingUp(140);
        if (reported)
        {
            recording.Clock.Pass(TimeSpan.FromMilliseconds(30));
            recording.Screen.Shown = Swapped;
            recording.Recorder.DisplaysChanged();
        }

        var ended = await recording.Ended();

        Assert.IsTrue(ended.Succeeded, ended.Failure?.Sentence);
        CollectionAssert.AreEqual(reported ? new[] { 0, 1, 2 } : new[] { 0, 1 }, recording.Encoder.Appends.Select(a => a.Mark).ToList());
        Assert.AreEqual(150L, recording.Encoder.StoppedAt, "the cap had ended it, though no tick had noticed");
    }
}
