using Avalonia;
using Avalonia.Controls;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Multi-monitor notification stack lifecycle (E1, F4, G15, G16): display-identity keying across rearrangement,
/// unplug re-homing preserving deadlines/callbacks and transfer wait accounting, late failure routing to the surviving
/// stack, <see cref="SameActionStacks"/> detachment after drain, single static <c>PopupRoot</c> registration, and
/// <see cref="IScreen.ExcludeFromCapture"/> refusal handling during active recording.
/// </summary>
[TestClass]
public sealed class NotificationStacksRehomingTests
{
    private static readonly Display Primary = new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 1.0, IsPrimary: true, Id: @"\\.\DISPLAY1");
    private static readonly Display SecondBefore = new(new PixelRect(1920, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1040), 1.0, IsPrimary: false, Id: @"\\.\DISPLAY2");
    private static readonly Display SecondRearranged = new(new PixelRect(-1920, 200, 2880, 1620), new PixelRect(-1920, 200, 2880, 1560), 1.5, IsPrimary: false, Id: @"\\.\DISPLAY2");

    [TestMethod]
    public void RearrangingSecondaryDisplayKeepsSameStackAndUpdatesItsDisplayIdentity()
    {
        var clock = new SetClock();
        var tray = new Notices(clock);
        var stacks = new NotificationStacks(tray);
        var opened = 0;
        var closed = 0;
        stacks.Opened += (_, _) => opened++;
        stacks.Closed += _ => closed++;

        var stack = stacks.On(SecondBefore);
        var notice = stack.Raise("Copied · press Ctrl+V");

        stacks.Reconcile([Primary, SecondRearranged]);

        Assert.AreEqual(1, opened, "rearranging must not open a duplicate stack");
        Assert.AreEqual(0, closed, "surviving display must not retire its stack");
        Assert.AreSame(stack, stacks.On(SecondRearranged), "same display ID maps to the same stack after bounds/DPI change");
        Assert.AreEqual(SecondRearranged, stacks.DisplayOf(stack), "display metadata updated in place");
        Assert.Contains(notice, stack.Shown.ToList());
        Assert.IsEmpty(tray.Shown, "notice stays on secondary stack rather than jumping to primary");
        Assert.AreEqual(SecondRearranged, Summon.StillShown(SecondBefore, [Primary, SecondRearranged]));
    }

    [TestMethod]
    public async Task UnpluggingSecondaryDisplayRehomesLiveNoticesPreservingDeadlinesWaitAccountingAndLateFailureRouting()
    {
        var clock = new SetClock();
        var tray = new Notices(clock);
        var stacks = new NotificationStacks(tray);
        var closed = new List<Notices>();
        stacks.Closed += closed.Add;

        var second = stacks.On(SecondBefore);

        // 1. Live notice with remaining deadline and once-only Left callback.
        var leftCount = 0;
        var live = second.Raise("Screenshot stashed.", "Undo", () => Task.FromResult(Outcome.Done), left: () =>
        {
            leftCount++;
            return Task.CompletedTask;
        });
        var fullDuration = Notices.LastingFor(live.Words);
        clock.AdvanceMonotonic(TimeSpan.FromSeconds(2));

        // 2. A second notice whose Undo is ALREADY in flight when the monitor is unplugged, and will fail late.
        var undoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseUndo = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightNotice = second.Raise("In-flight undo", "Undo", async () =>
        {
            undoStarted.TrySetResult();
            return await releaseUndo.Task;
        });
        var undoTask = second.Undo(inFlightNotice);
        await undoStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(stacks.RunningUndo);

        // Unplug the secondary display while live notice shows and inFlightNotice's Undo is running.
        stacks.Reconcile([Primary]);

        CollectionAssert.AreEqual(new[] { second }, closed);
        Assert.IsEmpty(second.Shown, "retired stack drained");
        Assert.Contains(live, tray.Shown.ToList(), "live notice re-homed to Tray");
        Assert.AreEqual(0, leftCount, "re-homing must not fire LeftAction");
        Assert.IsTrue(stacks.RunningUndo, "retiring stack stays in wait accounting until in-flight Undo drains");
        Assert.Contains(second, stacks.All.ToList(), "retiring stack remains in All while draining");

        // Re-homed notice preserves its remaining deadline (4 s left out of 6 s).
        clock.AdvanceMonotonic(fullDuration - TimeSpan.FromSeconds(2) - TimeSpan.FromMilliseconds(1));
        tray.Sweep();
        Assert.Contains(live, tray.Shown.ToList(), "1 ms before preserved deadline");
        clock.AdvanceMonotonic(TimeSpan.FromMilliseconds(1));
        tray.Sweep();
        Assert.DoesNotContain(live, tray.Shown.ToList(), "expires at exact preserved deadline");
        Assert.AreEqual(1, leftCount, "LeftAction runs once on expiry");

        // Late Undo failure from the retired stack routes to the surviving Tray stack and detaches retired stack.
        var lateFailure = new Failure("Undo", "item", "the file is held");
        releaseUndo.SetResult(lateFailure);
        await undoTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsFalse(stacks.RunningUndo);
        Assert.DoesNotContain(second, stacks.All.ToList(), "retired stack removed from All once drained");
        Assert.IsTrue(tray.Shown.Any(n => n.Text == lateFailure.Sentence), "late Undo failure routed to surviving Tray stack");
        Assert.IsEmpty(second.Shown, "retired stack receives no late failure");
        Assert.AreSame(tray, stacks.Live(second));
    }

    [TestMethod]
    public async Task RehomedCaptureCardOpensOnPrimaryAndRoutesLateClipboardFailureToSurvivingStack()
    {
        var displays = await TwoDisplays.Open();
        using var listed = displays.Listed;
        var secondWithId = TwoDisplays.Second with { Id = @"\\.\DISPLAY2" };
        listed.Screen.Shown = [RecordingScreen.Primary, secondWithId];
        listed.Screen.EachGrab = _ => Outcome<MediaFrame>.Of(listed.Screen.Paint(secondWithId, seed: 1));
        listed.Selection.Answer = new ImageStash.Capture.SelectedRegion(secondWithId, new PixelRect(secondWithId.Bounds.X + 10, secondWithId.Bounds.Y + 10, 16, 16));
        await listed.Screenshot.Take();

        var secondStack = listed.Stacks.On(secondWithId);
        Assert.HasCount(1, secondStack.Shown);

        // Unplug second display -> capture card re-homes to Tray.
        listed.Stacks.Reconcile([Primary]);
        Assert.IsEmpty(secondStack.Shown);
        Assert.HasCount(1, listed.Notifications.Shown);
        Assert.IsNull(listed.Stacks.DisplayOf(listed.Notifications));
        Assert.AreSame(listed.Notifications, listed.Stacks.On(secondWithId), "stale snapshot of unplugged monitor routes to Tray instead of opening an orphaned stack");

        // Clicking the re-homed card opens on primary (StoodOn == null).
        CaptureOpening? opened = null;
        listed.CaptureNotification.OpenRequested += asked => opened = asked;
        var rehomedNotice = listed.Notifications.Shown.Single();
        ControlThread.Run(() =>
        {
            var card = (CaptureCard)rehomedNotice.Card!(rehomedNotice, listed.Notifications);
            card.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(card, new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true), card, default, 0,
                new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None));
        });
        await Handing.Eventually(() => opened is not null);
        Assert.IsNull(opened!.StoodOn, "re-homed card opens on primary display, not the vanished monitor");

        // Late clipboard-empty failure from a capture Undo started on the unplugged stack routes to surviving Tray stack.
        var second2 = TwoDisplays.Second with { Id = @"\\.\DISPLAY3" };
        listed.Screen.Shown = [RecordingScreen.Primary, second2];
        listed.Stacks.Reconcile([Primary, second2]);
        listed.Screen.EachGrab = _ => Outcome<MediaFrame>.Of(listed.Screen.Paint(second2, seed: 2));
        listed.Selection.Answer = new ImageStash.Capture.SelectedRegion(second2, new PixelRect(second2.Bounds.X + 10, second2.Bounds.Y + 10, 16, 16));
        await listed.Screenshot.Take();
        var second2Stack = listed.Stacks.On(second2);
        var card2 = second2Stack.Shown.Single();
        var releaseEmpty = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Clipboard.HoldEmpty = releaseEmpty.Task;
        listed.Clipboard.FailNextEmpty = new Failure("Empty the clipboard", "the clipboard", "another app holds it");

        var undoTask = second2Stack.Undo(card2);
        await Handing.Eventually(() => listed.CaptureNotification.Undoing);
        listed.Stacks.Reconcile([Primary]);
        releaseEmpty.SetResult();
        await undoTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(listed.Notifications.Shown.Any(n => n.Text.Contains("another app holds it", StringComparison.OrdinalIgnoreCase)),
            "late clipboard-empty failure from retired stack must route to surviving Tray stack");
        Assert.IsEmpty(second2Stack.Shown);
    }

    [TestMethod]
    public void MultipleNotificationInstancesRegisterPopupHandlerOnceAndHideOnExcludeFailureDuringRecording()
    {
        var clock = new SetClock();
        var screen = new RefusingExcludeScreen();
        var quiet = new TrackingQuietWindows();
        var named = new List<Failure>();
        var recording = true;

        ControlThread.Run(() =>
        {
            var first = new Notices(clock);
            var second = new Notices(clock);
            using var n1 = new Notification(first, quiet, screen, named.Add, isRecording: () => recording);
            using var n2 = new Notification(second, quiet, screen, named.Add, isRecording: () => recording);

            Assert.AreEqual(1, Notification.PopupHandlerRegistrations, "single static PopupRoot class handler across instances");
            Assert.IsTrue(Notification.ShouldAbortShow(excluded: false, recording: true), "ExcludeFromCapture refusal during active recording aborts showing (G15)");
            Assert.IsFalse(Notification.ShouldAbortShow(excluded: false, recording: false), "outside recording, refusal names failure and still shows (G35)");
            Assert.IsFalse(Notification.ShouldAbortShow(excluded: true, recording: true), "excluded notification shows normally during recording");
            Assert.AreEqual(0, quiet.ShowCalls);
            Assert.IsEmpty(named);
        });
    }

    private sealed class RefusingExcludeScreen : IScreen
    {
        public IReadOnlyList<Display> Displays() => [Primary];

        public Outcome<MediaFrame> Grab(PixelRect rectangle, bool withPointer) =>
            new Failure("Grab the screen", "display", "unused");

        public Outcome ExcludeFromCapture(TopLevel window) =>
            new Failure("Hide a window from captures", (window as Avalonia.Controls.Window)?.Title ?? "", "refused");
    }

    private sealed class TrackingQuietWindows : IQuietWindows
    {
        public int ShowCalls { get; private set; }

        public void ShowWithoutActivating(Avalonia.Controls.Window window) => ShowCalls++;

        public Outcome ShowOnly(Avalonia.Controls.Window window, IReadOnlyList<PixelRect> parts) => Outcome.Done;

        public Outcome<IDisposable> TakeActivation(Avalonia.Controls.Window window) => Outcome<IDisposable>.Of(new Noop());

        public bool BringToFront(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");

        public void RoundCorners(Avalonia.Controls.Window window)
        {
        }

        public PixelRect? TrayIconRectangle() => null;

        public PixelPoint? PointerPosition() => null;

        public bool PrimaryButtonHeld() => false;

        public bool AnimationEffectsShown() => false;

        public PixelRect? FrontWindowRectangle() => null;

        private sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
