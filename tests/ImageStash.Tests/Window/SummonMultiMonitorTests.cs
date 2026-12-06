using Avalonia;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Multi-monitor and mixed-DPI summon placement (E1, G1, G2, G8, G16):
/// <see cref="Summon.Pinned"/> converts saved DIP sizes using the holding monitor's scaling when a window straddles
/// displays of different DPI, and <see cref="Summon.ClearOf"/> places notifications below the stash window when room
/// exists below and not above, left, or right.
/// </summary>
[TestClass]
public sealed class SummonMultiMonitorTests
{
    [TestMethod]
    public void PinnedWindowStraddlingMixedDpiMonitorsUsesHoldingMonitorsScaling()
    {
        var left = new Display(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), Scaling: 1.0, IsPrimary: true, Id: @"\\.\DISPLAY1");
        var right = new Display(new PixelRect(1920, 0, 2880, 1620), new PixelRect(1920, 0, 2880, 1560), Scaling: 1.5, IsPrimary: false, Id: @"\\.\DISPLAY2");
        Display[] displays = [left, right];
        var savedSize = new WindowSize(880, 600);

        // Top-left 100 px on 100% left monitor, majority on 150% right monitor -> must scale by 1.5 (1320 x 900).
        var placedRight = Summon.Pinned(new WindowPosition(1820, 100), displays, savedSize);
        Assert.AreEqual(new PixelRect(1820, 100, 1320, 900), placedRight, "majority on 150% monitor must use 150% scaling");

        // Reverse direction: top-left 100 px on 150% left monitor, majority on 100% right monitor -> must scale by 1.0 (880 x 600).
        var leftHigh = new Display(new PixelRect(0, 0, 2880, 1620), new PixelRect(0, 0, 2880, 1560), Scaling: 1.5, IsPrimary: true, Id: @"\\.\DISPLAY1");
        var rightLow = new Display(new PixelRect(2880, 0, 1920, 1080), new PixelRect(2880, 0, 1920, 1040), Scaling: 1.0, IsPrimary: false, Id: @"\\.\DISPLAY2");
        var placedLow = Summon.Pinned(new WindowPosition(2780, 100), [leftHigh, rightLow], savedSize);
        Assert.AreEqual(new PixelRect(2780, 100, 880, 600), placedLow, "majority on 100% monitor must use 100% scaling");
    }

    [TestMethod]
    public void NotificationClearsBelowWideTopObstructionWhenNoRoomAboveLeftOrRight()
    {
        var primary = new Display(new PixelRect(0, 0, 1200, 800), new PixelRect(0, 0, 1200, 760), Scaling: 1.0, IsPrimary: true, Id: @"\\.\DISPLAY1");
        var stashWindow = new PixelRect(80, 40, 1040, 615); // Bottom = 655; room below = 105 px (>= 100 px card).
        var cardSize = new WindowSize(360, 100);

        var placed = Summon.NotificationPlace(icon: null, [primary], cardSize, on: null, clearOf: stashWindow);

        Assert.IsTrue(primary.WorkingArea.Contains(placed), $"{placed} must stay wholly inside {primary.WorkingArea}");
        Assert.IsFalse(placed.Intersects(stashWindow), $"{placed} must not overlap {stashWindow}");
        Assert.IsGreaterThanOrEqualTo(stashWindow.Bottom, placed.Y, "placed below the stash window (G16)");

        // Growing slightly while already standing below keeps it on the below side.
        var grown = Summon.NotificationPlace(icon: null, [primary], new WindowSize(360, 102), on: null, clearOf: stashWindow, standing: placed);
        Assert.IsFalse(grown.Intersects(stashWindow));
        Assert.IsGreaterThanOrEqualTo(stashWindow.Bottom, grown.Y, "stays below while room holds");
    }
}
