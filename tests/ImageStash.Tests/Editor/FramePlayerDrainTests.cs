using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// G35, G36: <see cref="FramePlayer"/> aborts its skip loop promptly when disposed or superseded and never mutates
/// <c>Count</c> or fires failures for a stale generation.
/// </summary>
[TestClass]
public sealed class FramePlayerDrainTests
{
    [TestMethod]
    public async Task DisposingFramePlayerMidSeekAbortsSkipLoopAndClosesDecoderFileHandle()
    {
        using var scratch = new ScratchFolder();
        var path = scratch.File("long.gif");
        File.WriteAllBytes(path, SyntheticClips.Long(5000, 16, 12));

        var opened = MediaDecoder.Open(path, "long", TestStash.ShortRetry);
        Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
        var decoder = opened.Value!;
        var first = decoder.NextFrame(16).Value!;

        var player = new FramePlayer(decoder, first, "long", new SteppedClock(), action => action(), () => { }, _ => { });
        player.Seek(4999);
        player.Dispose();
        await player.Idle();

        // Once Idle() completes, the decoder's FileStream must be closed.
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsGreaterThan(0, exclusive.Length);
    }

    [TestMethod]
    public async Task SupersedingSeekBeforeAnUnreadableFrameDoesNotMutateCountOrReportStaleFailure()
    {
        var gif = SyntheticClips.WithFrameUnreadable(SyntheticClips.Gif(300, 16, 12), 299);
        using var scratch = new ScratchFolder();
        var path = scratch.File("bad.gif");
        File.WriteAllBytes(path, gif);

        var opened = MediaDecoder.Open(path, "bad", TestStash.ShortRetry);
        Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
        var decoder = opened.Value!;
        var first = decoder.NextFrame(16).Value!;

        var failures = new List<Failure>();
        var player = new FramePlayer(decoder, first, "bad", new SteppedClock(), action => action(), () => { }, failure =>
        {
            lock (failures)
            {
                failures.Add(failure);
            }
        });
        try
        {
            // Ask for frame 299 (which must skip 298 frames before hitting unreadable frame 299), then immediately supersede with frame 1.
            player.Seek(299);
            player.Seek(1);
            await Until(() => player.Shown.Index == 1, "superseded seek never landed on frame 1");

            Assert.AreEqual(300, player.Count, "a stale-generation failure must not mutate Count");
            lock (failures)
            {
                Assert.IsEmpty(failures, "a stale-generation failure must not report a failure");
            }
        }
        finally
        {
            player.Dispose();
            await player.Idle();
        }
    }
}
