using Avalonia;
using Avalonia.Controls;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Desktop checks for <see cref="CaptureReturn"/> preserving <see cref="WindowState.Maximized"/> on a maximised
/// pinned stash window across capture hide and restore (G3), both when active and when inactive behind another app.
/// </summary>
[TestClass]
public sealed class CaptureReturnMaximizedTests
{
    private const ushort VkEscape = 0x1B;

    [TestMethod]
    public async Task AMaximizedPinnedWindowInFrontIsMinimisedForCaptureAndRestoredMaximizedActive()
    {
        using var desk = await CaptureDesk.Open(["max active.png"]);
        var window = desk.Shown.Window;
        TrayDesktop.Run(window.SummonPinned);
        await Task.Delay(300);
        TrayDesktop.Run(() => window.WindowState = WindowState.Maximized);
        await Eventually(() => TrayDesktop.Get(() => window.WindowState == WindowState.Maximized));
        var handle = TrayDesktop.Get(() => window.TryGetPlatformHandle()!.Handle);
        TestMouse.Click(TestMouse.Centre(TrayDesktop.Get(() => desk.Shown.Search)));
        await Eventually(() => FrontWindow.GetForegroundWindow() == handle && TrayDesktop.Get(() => window.IsActive));

        var taking = desk.Take();
        await desk.OverlayInFront();
        TrayDesktop.Run(() => Assert.AreEqual(WindowState.Minimized, window.WindowState, "minimised while overlay is up (G3)"));
        TestHotKeys.Tap(VkEscape);
        await taking;

        await Eventually(() => FrontWindow.GetForegroundWindow() == handle && TrayDesktop.Get(() => window.IsActive));
        TrayDesktop.Run(() => Assert.AreEqual(WindowState.Maximized, window.WindowState, "restored Maximized once the capture ended (G3)"));
    }

    [TestMethod]
    public async Task AMaximizedPinnedWindowBehindTheChatIsRestoredMaximizedWithoutTakingFocus()
    {
        using var desk = await CaptureDesk.Open(["max behind.png"]);
        var window = desk.Shown.Window;
        TrayDesktop.Run(window.SummonPinned);
        await Task.Delay(300);
        TrayDesktop.Run(() => window.WindowState = WindowState.Maximized);
        await Eventually(() => TrayDesktop.Get(() => window.WindowState == WindowState.Maximized));
        var stash = TrayDesktop.Get(() => window.TryGetPlatformHandle()!.Handle);
        TestMouse.Click(TestMouse.Centre(TrayDesktop.Get(() => desk.Shown.Search)));
        await Eventually(() => FrontWindow.GetForegroundWindow() == stash && TrayDesktop.Get(() => window.IsActive));
        // Maximised and not topmost, it covers the chat's title bar, where a click reaches the stash window: a person
        // brings the chat back in front of it with Alt+Tab, the chat being the window in front just before it.
        TestHotKeys.SwitchWindows(TimeSpan.Zero, () => { });
        await Eventually(() => TrayDesktop.Get(() => !window.IsActive) && FrontWindow.GetForegroundWindow() == desk.Chat.Window);

        var taking = desk.Take();
        await desk.OverlayInFront();
        TrayDesktop.Run(() => Assert.AreEqual(WindowState.Minimized, window.WindowState));
        using var watch = FrontWindow.Watch(stash);
        TestHotKeys.Tap(VkEscape);
        await taking;

        await Eventually(() => TrayDesktop.Get(() => window.IsVisible && window.WindowState == WindowState.Maximized));
        TrayDesktop.Run(() => Assert.IsFalse(window.IsActive, "not active, as it was not (G3)"));
        Assert.IsTrue(FrontWindow.StandsInFrontOf(desk.Chat.Window, stash), "behind the chat, as it was (G3)");
        desk.ChatKeepsTheKeystrokes("after the capture");
        watch.Dispose();
        Assert.IsFalse(watch.Seen, "the maximised pinned window was at no moment in front while restoring inactive (G3)");
    }
}
