using Avalonia;
using ImageStash.Capture;
using ImageStash.Seams;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Capture;

/// <summary>
/// Whether the displays read now still hold the one a recording's region was selected on (G15): the same identity, where
/// either reading carries one, at the same bounds in physical pixels; with no identity on either side, the primary still
/// the primary; its scaling and working area free to change; and the app passing the window system's reports on.
/// </summary>
[TestClass]
public sealed class RecordedDisplayTests
{
    private const string One = @"\\.\DISPLAY1";
    private const string Two = @"\\.\DISPLAY2";

    private static readonly PixelRect Here = new(0, 0, 1280, 800);
    private static readonly PixelRect Beside = new(1280, 0, 1280, 800);
    private static readonly PixelRect Smaller = new(0, 0, 1024, 768);

    public static IEnumerable<object?[]> Readings =>
    [
        [One, One, Here, true, true, "the same display"],
        [One, One, Here, false, true, "its identity says it is the same, whatever is primary now"],
        [One, @"\\.\display1", Here, true, true, "Windows' device names ignore case"],
        [One, One, Beside, true, false, "moved"],
        [One, One, Smaller, true, false, "another resolution"],
        [One, Two, Here, true, false, "another display in its place"],
        [One, null, Here, true, false, "its identity gone, so not known to be it"],
        [null, One, Here, true, false, "an identity it never had"],
        [null, null, Here, true, true, "no identity either time, at the same place"],
        [null, "", Here, true, true, "an empty identity is none"],
        [null, null, Here, false, false, "no identity, and no longer the primary"],
        [null, null, Beside, true, false, "no identity, and moved"],
    ];

    [TestMethod]
    [DynamicData(nameof(Readings))]
    public void ADisplayIsStillTheRegionsByItsIdentityAndItsPhysicalBounds(string? selectedId, string? nowId, PixelRect nowAt, bool nowPrimary, bool still, string why)
    {
        var selected = new Display(Here, Here, 1, IsPrimary: true, selectedId);

        Assert.AreEqual(still, RecordedDisplay.IsStill(selected, new Display(nowAt, nowAt, 1, nowPrimary, nowId)), why);
    }

    [TestMethod]
    public void AChangeOfScalingOrWorkingAreaAloneIsNone()
    {
        var selected = new Display(Here, new PixelRect(0, 0, 1280, 752), 1, IsPrimary: true, One);

        Assert.IsTrue(RecordedDisplay.IsStill(selected, new Display(Here, new PixelRect(0, 0, 1280, 740), 1.25, IsPrimary: true, One)));
    }

    [TestMethod]
    public void ItIsFoundAmongTheOthersAndItsLossNamedOnTheGivenSubject()
    {
        var selected = new Display(Beside, Beside, 1.5, IsPrimary: false, Two);
        var primary = new Display(Here, Here, 1, IsPrimary: true, One);
        var screen = new RecordingScreen { Shown = [primary, selected] };

        Assert.IsNull(RecordedDisplay.Gone(screen, selected, "the screen"));
        screen.Shown = [primary];
        var gone = RecordedDisplay.Gone(screen, selected, "the screen");

        Assert.AreEqual("Couldn't record a clip (the screen): the display its region was on is gone, or changed size or position.", gone?.Sentence);
    }

    [TestMethod]
    public void TheAppTellsTheCaptureOfTheWindowSystemsDisplayChanges()
    {
        var tellers = ProductCalls.Methods()
            .Where(method => ProductCalls.CalledMethods(method).Any(called => called.DeclaringType == typeof(CaptureSession) && called.Name == nameof(CaptureSession.DisplaysChanged)))
            .ToList();

        Assert.AreEqual(typeof(App), ProductCalls.Outermost(tellers.Single().DeclaringType!));
        Assert.IsTrue(ProductCalls.CalledMethods(tellers.Single()).Any(called => called.DeclaringType == typeof(NotificationStacks)),
            "in the handler of the window's display changes, which also moves the notifications' stacks");
    }
}
