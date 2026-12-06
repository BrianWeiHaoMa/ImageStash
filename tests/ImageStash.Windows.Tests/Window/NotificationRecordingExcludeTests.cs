using Avalonia;
using Avalonia.Controls;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// A notification window that Windows refuses to exclude from capture during an active recording is closed without
/// showing and the refusal is named, so it is never recorded into the clip (G15, G35).
/// </summary>
[TestClass]
public sealed class NotificationRecordingExcludeTests
{
    [TestMethod]
    public void ExcludeFromCaptureRefusalDuringActiveRecordingDoesNotShowNotificationWindow()
    {
        using var tray = new WindowsTray();
        var named = new List<Failure>();
        var notifications = new Notices(new StoppedClock());
        using var notification = TrayDesktop.Get(() => new Notification(
            notifications,
            new WindowsQuietWindows(tray),
            new RefusingExcludeScreen(),
            named.Add,
            isRecording: () => true));

        TrayDesktop.Run(() => notifications.Raise("Should stay hidden during recording"));

        Assert.IsNull(TrayDesktop.Get(() => notification.Shown), "un-excluded notification window must not show during active recording (G15)");
        Assert.HasCount(1, named, "refusal is named (G35)");
    }

    private sealed class RefusingExcludeScreen : IScreen
    {
        public IReadOnlyList<Display> Displays() => new WindowsScreen().Displays();

        public Outcome<MediaFrame> Grab(PixelRect rectangle, bool withPointer) =>
            new Failure("Grab the screen", "display", "unused");

        public Outcome ExcludeFromCapture(TopLevel window) =>
            new Failure("Hide a window from captures", (window as Avalonia.Controls.Window)?.Title ?? "", "the platform refused it");
    }
}
