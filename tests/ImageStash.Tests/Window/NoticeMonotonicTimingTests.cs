using Avalonia.Controls;
using Avalonia.Styling;
using ImageStash.Look;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Monotonic notice and fade lifetimes (G16): forward or backward wall-clock UTC jumps (NTP / manual clock adjustments)
/// neither expire notices prematurely nor freeze their Undo clocks or fade progress; only monotonic time does.
/// </summary>
[TestClass]
public sealed class NoticeMonotonicTimingTests
{
    private static readonly TimeSpan Entrance = (TimeSpan)Looks.All[0].Resources(ThemeVariant.Light, Looks.DefaultAccent)[LookKeys.CardEntrance]!;

    [TestMethod]
    public void ForwardAndBackwardWallClockJumpsLeaveNoticeAndUndoLifetimesAccurate()
    {
        var clock = new SetClock();
        var notices = new Notices(clock);
        var notice = notices.Raise("Deleted “cat”.", "Undo", () => Task.FromResult(Outcome.Done));
        var duration = Notices.LastingFor(notice.Words);

        // Large forward UTC jump (NTP step forward) must not expire the notice or its Undo.
        clock.JumpWallClock(TimeSpan.FromSeconds(60));
        notices.Sweep();
        Assert.Contains(notice, notices.Shown.ToList(), "forward wall-clock step must not dismiss notice prematurely");
        Assert.IsTrue(notices.OffersUndo(notice));

        // Large backward UTC jump (NTP step backward) must not freeze or extend the notice.
        clock.JumpWallClock(TimeSpan.FromMinutes(-5));
        clock.AdvanceMonotonic(duration - TimeSpan.FromMilliseconds(1));
        notices.Sweep();
        Assert.Contains(notice, notices.Shown.ToList(), "notice still stands 1 ms before its monotonic deadline");
        Assert.IsTrue(notices.OffersUndo(notice));

        clock.AdvanceMonotonic(TimeSpan.FromMilliseconds(1));
        notices.Sweep();
        Assert.IsEmpty(notices.Shown, "notice expires at its exact monotonic deadline regardless of backward wall-clock step");
        Assert.IsFalse(notices.OffersUndo(notice));
    }

    [TestMethod]
    public void WallClockJumpsDoNotDistortNoticeStackFadeMotion()
    {
        var clock = new SetClock();
        var notices = new Notices(clock);
        ControlThread.Run(() =>
        {
            var stack = new NoticeStack(notices, n => NoticeCard.For(n, notices), () => true, inWindow: false);
            stack.View.Resources.MergedDictionaries.Add(Looks.All[0].Resources(ThemeVariant.Light, Looks.DefaultAccent));
            var notice = notices.Raise("3 added");
            stack.Show();
            var room = stack.RoomOf(notice)!;
            Assert.AreEqual(0, room.Opacity);

            // Forward wall-clock jump must not finish the fade.
            clock.JumpWallClock(TimeSpan.FromSeconds(30));
            stack.Step();
            Assert.AreEqual(0, room.Opacity, "forward wall-clock step must not advance fade");

            // Backward wall-clock jump followed by half entrance monotonic time reaches ~0.5 opacity.
            clock.JumpWallClock(TimeSpan.FromMinutes(-2));
            clock.AdvanceMonotonic(Entrance / 2);
            stack.Step();
            Assert.AreEqual(0.5, room.Opacity, 0.01);

            clock.AdvanceMonotonic(Entrance / 2);
            stack.Step();
            Assert.AreEqual(1, room.Opacity);
        });
    }
}
