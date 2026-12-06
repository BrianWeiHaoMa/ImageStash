using Avalonia.Controls;
using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Capture;

/// <summary>
/// Desktop checks for <see cref="RecordingFrame.Show"/> aborting and closing both windows when
/// <see cref="IScreen.ExcludeFromCapture"/> refuses either the bar window or the frame window (G15, G35).
/// </summary>
[TestClass]
public sealed class RecordingFrameExcludeTests
{
    [TestMethod]
    [DataRow(1, DisplayName = "ExcludeFromCapture refused on the bar window")]
    [DataRow(2, DisplayName = "ExcludeFromCapture refused on the frame window")]
    public void AWindowRefusedExclusionFromCaptureClosesBothWindowsAndFailsShow(int refuseAt)
    {
        using var tray = new WindowsTray();
        var screen = new ExcludeRefused(new WindowsScreen(), refuseAt);
        var display = DisplayPlaces.Primary();
        var region = new SelectedRegion(display, DisplayPlaces.Rect(display, 140, 140, 260, 180));
        var frame = TrayDesktop.Get(() => new RecordingFrame(new WindowsQuietWindows(tray), screen, TimeProvider.System));
        try
        {
            var shown = TrayDesktop.Get(() => frame.Show(region, TimeSpan.FromSeconds(30), "Ctrl+Shift+PrtScn", () => { }, () => { }, () => { }));
            Assert.IsFalse(shown.Succeeded, "ExcludeFromCapture refusal must fail RecordingFrame.Show (G15, G35)");
            Assert.AreEqual(new Failure(Recorder.Action, RecordingFrame.Title, "access is denied"), shown.Failure);
            TrayDesktop.Run(() => Assert.IsTrue(frame.FrameWindow is null && frame.BarWindow is null, "neither frame nor bar stays open after ExcludeFromCapture refusal"));
        }
        finally
        {
            TrayDesktop.Run(frame.Close);
        }
    }

    private sealed class ExcludeRefused(IScreen inner, int refuseAt) : IScreen
    {
        private int calls;

        public IReadOnlyList<Display> Displays() => inner.Displays();

        public Outcome<MediaFrame> Grab(Avalonia.PixelRect rectangle, bool withPointer) => inner.Grab(rectangle, withPointer);

        public Outcome ExcludeFromCapture(TopLevel window) =>
            ++calls == refuseAt
                ? new Failure("Exclude from capture", (window as Avalonia.Controls.Window)?.Title ?? "", "access is denied")
                : inner.ExcludeFromCapture(window);
    }
}
