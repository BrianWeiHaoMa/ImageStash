using System.Collections.Concurrent;
using ImageStash.Capture;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Capture;

public sealed partial class RecordingSessionTests
{
    [TestMethod]
    public async Task StallPastCapBeforeRecorderStartPerformsZeroGrabsSavesNothingAndClosesFrameCleanly()
    {
        var previous = SynchronizationContext.Current;
        var ui = new QueuedContext();
        using var recording = await Recording.Open();
        var committed = false;
        Task<Outcome<RecordedClip?>>? outcome = null;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            outcome = recording.Session.Record(
                recording.Store,
                new RecordingOptions(TimeSpan.FromSeconds(5), Pointer: true),
                _ =>
                {
                    committed = true;
                    return Task.CompletedTask;
                });

            var waitDeadline = DateTime.UtcNow.AddSeconds(10);
            while (!recording.Session.RecordingWaiting)
            {
                Assert.IsLessThan(waitDeadline, DateTime.UtcNow, "recording did not enter waiting state");
                ui.Drain();
                Thread.Sleep(5);
            }

            // Accept Record while the UI continuation for RecordLive stays queued, then stall past the cap before it runs.
            var grabsBeforeRecord = recording.Screen.Grabs.Count;
            recording.Frame.PressRecord();
            recording.Clock.Pass(TimeSpan.FromSeconds(6));

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!outcome.IsCompleted)
            {
                Assert.IsLessThan(deadline, DateTime.UtcNow, "recording did not finish after pre-start cap expiry");
                ui.Drain();
                Thread.Sleep(5);
            }

            var result = outcome.GetAwaiter().GetResult();
            Assert.IsTrue(result.Succeeded, result.Failure?.Sentence);
            Assert.IsNull(result.Value, "pre-start cap expiry saves no clip");
            Assert.IsFalse(committed, "no item may be saved");
            Assert.HasCount(grabsBeforeRecord, recording.Screen.Grabs, "zero recording grabs performed");
            Assert.IsEmpty(recording.Stash.WorkFiles(), "no .work file left behind");
            CollectionAssert.AreEqual(new[] { "show", "close" }, recording.Frame.Calls.ToList(), "frame closes directly without entering recording look");
            Assert.IsFalse(recording.Session.RecordingInProgress);
            Assert.AreEqual(RecordingStage.None, recording.Session.Stage);
        }
        finally
        {
            if (outcome is { IsCompleted: false })
            {
                recording.Session.CancelRecording();
                var cleanupDeadline = DateTime.UtcNow.AddSeconds(10);
                while (!outcome.IsCompleted && DateTime.UtcNow < cleanupDeadline)
                {
                    ui.Drain();
                    Thread.Sleep(5);
                }
            }

            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [TestMethod]
    public async Task StallPastCapBeforeFirstSamplerWakePerformsZeroGrabsSavesNothingAndClosesFrameCleanly()
    {
        using var recording = await Recording.Open();
        var committed = false;
        var outcome = recording.Session.Record(
            recording.Store,
            new RecordingOptions(TimeSpan.FromSeconds(5), Pointer: true),
            _ =>
            {
                committed = true;
                return Task.CompletedTask;
            });
        await recording.Started();
        var grabsBeforeSampling = recording.Screen.Grabs.Count;

        // Stall past the 5 s cap before the very first sampler wake runs.
        recording.Clock.Pass(TimeSpan.FromSeconds(6));
        recording.Clock.Advance(TimeSpan.Zero);

        var result = await outcome.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(result.Succeeded, result.Failure?.Sentence);
        Assert.IsNull(result.Value, "zero-frame cap expiry produces no clip");
        Assert.IsFalse(committed, "no item may be saved");
        Assert.HasCount(grabsBeforeSampling, recording.Screen.Grabs, "zero recording grabs performed");
        Assert.IsEmpty(recording.Stash.WorkFiles(), "no .work file left behind");
        Assert.AreEqual("close", recording.Frame.Calls[^1], "frame and bar closed cleanly");
        Assert.IsFalse(recording.Session.RecordingInProgress);
        Assert.AreEqual(RecordingStage.None, recording.Session.Stage);
    }

    [TestMethod]
    public async Task RecordClipZeroFrameCapExpirySavesNoItemRaisesNoNotificationAndRestoresWindow()
    {
        using var clip = await ClipRecording.Open();
        clip.Settings.Change(s => s with { RecordingMaxSeconds = 2 });

        var acting = clip.RecordClip.StartOrStop();
        await clip.RecordFromTheWait();
        var grabsBeforeSampling = clip.Screen.Grabs.Count;

        // Stall past the 2 s cap before the first sampler wake runs.
        clip.Stepped!.Pass(TimeSpan.FromSeconds(3));
        clip.Stepped.Advance(TimeSpan.Zero);

        await acting.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.HasCount(grabsBeforeSampling, clip.Screen.Grabs, "zero recording grabs performed");
        Assert.IsEmpty(await clip.Stash.All(), "no item saved");
        Assert.IsEmpty(clip.Notifications.Shown, "no notification raised for zero-frame cap expiry");
        Assert.IsEmpty(clip.Stash.WorkFiles(), "no leftover .work file");
        Assert.AreEqual("close", clip.Frame.Calls[^1], "frame and bar closed cleanly");
        Assert.IsFalse(clip.Capture.AnyInProgress);
        CollectionAssert.AreEqual(new[] { "hide", "restore Flyout" }, clip.WindowSteps);
    }

    [TestMethod]
    public async Task SecondRecordShortcutBeforeRecordLiveResumesStopsRecordingCleanly()
    {
        var previous = SynchronizationContext.Current;
        var ui = new QueuedContext();
        using var clip = await ClipRecording.Open();
        Task? acting = null;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            acting = clip.RecordClip.StartOrStop();
            var waitDeadline = DateTime.UtcNow.AddSeconds(10);
            while (!clip.Capture.RecordingWaiting)
            {
                Assert.IsLessThan(waitDeadline, DateTime.UtcNow, "recording did not enter waiting state");
                ui.Drain();
                Thread.Sleep(5);
            }

            var grabsBeforeRecord = clip.Screen.Grabs.Count;
            await clip.RecordClip.StartOrStop();
            Assert.IsTrue(clip.Capture.RecordingUnfinished, "accepted Record marks the recording unfinished at once (G3, G15)");

            // A second shortcut press before RecordLive resumes stops the recording cleanly.
            await clip.RecordClip.StartOrStop();
            Assert.IsFalse(clip.Capture.RecordingUnfinished);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!acting.IsCompleted)
            {
                Assert.IsLessThan(deadline, DateTime.UtcNow, "stopped recording did not finish");
                ui.Drain();
                Thread.Sleep(5);
            }

            Assert.HasCount(grabsBeforeRecord, clip.Screen.Grabs);
            Assert.IsEmpty(clip.Stash.WorkFiles());
            Assert.AreEqual("close", clip.Frame.Calls[^1]);
        }
        finally
        {
            if (acting is { IsCompleted: false })
            {
                clip.Capture.CancelRecording();
                var cleanupDeadline = DateTime.UtcNow.AddSeconds(10);
                while (!acting.IsCompleted && DateTime.UtcNow < cleanupDeadline)
                {
                    ui.Drain();
                    Thread.Sleep(5);
                }
            }

            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.IsEmpty(await clip.Stash.All());
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();

        public override void Post(SendOrPostCallback d, object? state) => queue.Enqueue((d, state));

        public void Drain()
        {
            while (queue.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
    }
}
