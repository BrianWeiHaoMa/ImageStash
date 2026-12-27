using Avalonia;
using Avalonia.Controls;
using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// A recording across the window system's own reports of a display change (G15, G35), each made by really changing the
/// primary display's scale and set back afterwards: the scale alone changing, the display's identity and physical bounds
/// as they were, a region goes on waiting and a recording goes on, its clip saved at the region's size; and with the
/// Screen seam's reading of the displays saying the region's display has moved, which one display cannot be made to do,
/// the report closes a waiting region's frame and bar with no key or button pressed, and a recording ends, each named
/// once with nothing kept. These checks show the overlay over the primary display and a frame and bar around a region
/// over the chat at (100, 100); they drag across it and click Record and Stop.
/// </summary>
[TestClass]
public sealed class RecordingDisplayChangeTests
{
    private const string Gone = "the display its region was on is gone, or changed size or position";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AChangeOfScaleAloneLeavesTheRegionWaitingAndThenRecordingAndItsClipSaved()
    {
        using var scale = new PrimaryScale();
        using var desk = await CaptureDesk.Open();
        var reports = Reports(desk);
        var before = DisplayPlaces.Primary();
        var recording = desk.Record();
        var region = await DragOverTheChat(desk);

        foreach (var percent in new[] { scale.Other, scale.Before })
        {
            await Changed(scale, percent, reports);
            var now = DisplayPlaces.Primary();
            Assert.AreEqual((before.Id, before.Bounds), (now.Id, now.Bounds), "the scale alone changed");
            AssertShows(desk, $"at {percent} % while the region waits");
            Assert.IsTrue(TrayDesktop.Get(() => desk.Session.RecordingWaiting), $"still waiting at {percent} %");
        }

        desk.ClickRecord();
        await desk.WhileRecording();
        foreach (var percent in new[] { scale.Other, scale.Before })
        {
            await Changed(scale, percent, reports);
            AssertShows(desk, $"at {percent} % while it records");
            Assert.IsTrue(TrayDesktop.Get(() => desk.Session.RecordingSampling), $"still recording at {percent} %");
        }

        TestMouse.Click(TestMouse.Centre(TrayDesktop.Get(() => desk.Frame.Bar!.StopButton!)));
        await recording.WaitAsync(TimeSpan.FromSeconds(30));
        await CaptureDesk.NothingOfTheRecordingLeft();

        var item = desk.Items().Single();
        Assert.AreEqual((ImageFormat.Gif, region.Width, region.Height), (item.Facts.Format, item.Facts.Width, item.Facts.Height));
        CollectionAssert.AreEqual(new[] { RecordingStage.Waiting, RecordingStage.Sampling, RecordingStage.None }, desk.TrayRecording);
    }

    [TestMethod]
    public async Task TheRegionsDisplayReadAsMovedEndsTheWaitOnTheReportAloneAndTheNextRecordingIsSaved()
    {
        using var scale = new PrimaryScale();
        var screen = new MovableDisplay();
        using var desk = await CaptureDesk.Open(screen: screen);
        var reports = Reports(desk);
        var recording = desk.Record();
        await DragOverTheChat(desk);

        screen.Moved = true;
        await Task.Delay(500);
        Assert.IsTrue(TrayDesktop.Get(() => desk.Session.RecordingWaiting), "nothing has reported a change yet");
        await Changed(scale, scale.Other, reports);
        await recording.WaitAsync(TimeSpan.FromSeconds(10));
        await CaptureDesk.NothingOfTheRecordingLeft();

        AssertNamedOnceNothingKept(desk, $"Couldn't record a clip (the screen): {Gone}.");
        CollectionAssert.AreEqual(new[] { RecordingStage.Waiting, RecordingStage.None }, desk.TrayRecording);

        await Changed(scale, scale.Before, reports);
        screen.Moved = false;
        await RecordForAMoment(desk);
        Assert.AreEqual(ImageFormat.Gif, desk.Items().Single().Facts.Format, "the next recording is saved");
    }

    [TestMethod]
    public async Task TheRegionsDisplayReadAsMovedEndsTheRecordingWithNothingKept()
    {
        var screen = new MovableDisplay();
        using var desk = await CaptureDesk.Open(screen: screen);
        var recording = desk.Record();
        await DragOverTheChat(desk);
        desk.ClickRecord();
        await desk.WhileRecording();

        screen.Moved = true;
        await recording.WaitAsync(TimeSpan.FromSeconds(10));
        await CaptureDesk.NothingOfTheRecordingLeft();

        var said = TrayDesktop.Get(() => desk.Notifications.Shown.Single().Text);
        StringAssert.StartsWith(said, "Couldn't record a clip (Recording ");
        AssertNamedOnceNothingKept(desk, said);
        StringAssert.EndsWith(said, $"{Gone}.");
        CollectionAssert.AreEqual(new[] { RecordingStage.Waiting, RecordingStage.Sampling, RecordingStage.None }, desk.TrayRecording);
    }

    /// <summary>The reports of a display change the stash window has had so far, on the UI thread.</summary>
    private static Func<int> Reports(CaptureDesk desk)
    {
        var reports = 0;
        TrayDesktop.Run(() => desk.Shown.Window.Screens.Changed += (_, _) => reports++);
        return () => TrayDesktop.Get(() => reports);
    }

    /// <summary>The scale really changed, then until the window system's report of it has reached the stash window, then a moment more for what it starts.</summary>
    private async Task Changed(PrimaryScale scale, int percent, Func<int> reports)
    {
        var had = reports();
        scale.Set(percent);
        await Eventually(() => reports() > had);
        await Task.Delay(700);
        TestContext.WriteLine($"{percent} %: {reports() - had} report(s), {DisplayPlaces.Primary()}");
    }

    private static async Task<PixelRect> DragOverTheChat(CaptureDesk desk)
    {
        await desk.OverlayInFront();
        var chat = desk.Chat.Bounds;
        var region = await CaptureDesk.Drag(new PixelPoint(chat.X + 40, chat.Y + 60), new PixelPoint(chat.X + 300, chat.Y + 200));
        await desk.WhileWaiting();
        return region;
    }

    private static async Task RecordForAMoment(CaptureDesk desk)
    {
        var recording = desk.Record();
        await DragOverTheChat(desk);
        desk.ClickRecord();
        await desk.WhileRecording();
        await Task.Delay(500);
        await desk.Record();
        await recording.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>The frame and the bar on the screen, their places written to the check's output.</summary>
    private void AssertShows(CaptureDesk desk, string when) => TrayDesktop.Run(() =>
    {
        Assert.IsTrue(desk.Frame.FrameWindow is { IsVisible: true } && desk.Frame.BarWindow is { IsVisible: true }, $"the frame and the bar show {when}");
        TestContext.WriteLine($"{when}: frame {CaptureDesk.Outer(desk.Frame.FrameWindow!)}, bar {CaptureDesk.Outer(desk.Frame.BarWindow!)}");
    });

    private static void AssertNamedOnceNothingKept(CaptureDesk desk, string sentence)
    {
        Assert.AreEqual(sentence, TrayDesktop.Get(() => desk.Notifications.Shown.Single().Text));
        Assert.IsEmpty(desk.Items());
        Assert.IsEmpty(Directory.GetFiles(TrayDesktop.Get(() => desk.Shown.Listing.Store!.Folder.Work)), "no clip left in .work");
    }

    /// <summary>The real screen, whose displays a check can have read as moved right by their own width, another in the primary's place.</summary>
    private sealed class MovableDisplay : IScreen
    {
        private readonly WindowsScreen real = new();
        private volatile bool moved;

        public bool Moved
        {
            get => moved;
            set => moved = value;
        }

        public IReadOnlyList<Display> Displays()
        {
            var displays = real.Displays();
            return !moved ? displays : displays.SelectMany(display => new[]
            {
                display with { Id = display.Id + "-other" },
                display with { Bounds = display.Bounds.WithX(display.Bounds.Right), IsPrimary = false },
            }).ToList();
        }

        public Outcome<MediaFrame> Grab(PixelRect rectangle, bool withPointer) => real.Grab(rectangle, withPointer);

        public Outcome ExcludeFromCapture(TopLevel window) => real.ExcludeFromCapture(window);
    }
}
