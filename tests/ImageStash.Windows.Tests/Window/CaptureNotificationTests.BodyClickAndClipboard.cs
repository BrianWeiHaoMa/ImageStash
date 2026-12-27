using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.CaptureDesk;
using static ImageStash.Windows.Tests.Support.ShownWindow;
using static ImageStash.Windows.Tests.Support.TestMouse;

namespace ImageStash.Windows.Tests.Window;

public sealed partial class CaptureNotificationTests
{
    [TestMethod]
    public async Task ClickingCaptureCardBodyAndPressingEnterImmediatelyPastesCaptureBOnceAndPreservesNewerTyping()
    {
        using var targets = new WindowsTarget();
        using var desk = await CaptureDesk.Open(["alpha.png"], platformTarget: targets);
        var a = desk.Items().Single();
        var b = await desk.Import(desk.Shown.Picture("beta.png", 40, 30, (x, y) => new SkiaSharp.SKColor((byte)(x * 4), (byte)(y * 5), 140)));
        await TrayDesktop.Get(() => desk.Shown.Listing.ShowScope(Scope.All));
        TrayDesktop.Run(() => desk.Shown.Listing.Focus(a.Id));
        desk.Chat.ClickTitleBar();
        var card = await desk.Raise(b, CaptureKind.Screenshot);
        var flyout = desk.Shown.Window;
        var handle = TrayDesktop.Get(() => flyout.TryGetPlatformHandle()!.Handle);
        var keysBefore = desk.Chat.Messages().Count;

        using (desk.Shown.HoldStore())
        {
            var title = TrayDesktop.Get(() => card.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == CaptureNotification.Title(CaptureKind.Screenshot)));
            TestMouse.Click(Centre(title));
            await Eventually(() => FrontWindow.GetForegroundWindow() == handle && TrayDesktop.Get(() => flyout.IsActive));
            TrayDesktop.Run(() =>
            {
                flyout.UpdateLayout();
                ShownWindow.Tap(desk.Shown.Search, Key.Enter);
            });
        }

        await Eventually(() => desk.Chat.Messages().Skip(keysBefore).Contains("WM_KEYDOWN:0x56"));
        Assert.AreEqual(1, desk.Chat.Messages().Skip(keysBefore).Count(message => message == "WM_KEYDOWN:0x56"),
            "capture B is pasted exactly once (G8, G16)");
        CollectionAssert.AreEqual(new[] { b.FilePath }, TestClipboard.Read().Files.ToArray(),
            "Enter after capture-card body click waits for B and pastes B once, never A (G1, G8, G16)");

        // Separate click during a store hold followed by newer typing: the typed query survives.
        var cardAgain = await desk.Raise(b, CaptureKind.Screenshot);
        desk.Chat.ClickTitleBar();
        using (desk.Shown.HoldStore())
        {
            var title = TrayDesktop.Get(() => cardAgain.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == CaptureNotification.Title(CaptureKind.Screenshot)));
            TestMouse.Click(Centre(title));
            await Eventually(() => FrontWindow.GetForegroundWindow() == handle && TrayDesktop.Get(() => flyout.IsActive));
            TrayDesktop.Run(() => ShownWindow.Type(desk.Shown.Search, "alpha"));
        }

        await Eventually(() => TrayDesktop.Get(() => desk.Shown.Listing.Settled));
        TrayDesktop.Run(() =>
        {
            Assert.AreEqual("alpha", desk.Shown.Listing.Query, "newer search typing survives delayed card click (G5, G16)");
            CollectionAssert.AreEqual(new[] { a.Id }, desk.Shown.Listing.Selection.ToArray());
        });
    }

    [TestMethod]
    public async Task CaptureCardRetiresClipboardClaimAcrossSubsequentCaptureUndoAndSearchTextCopy()
    {
        using var targets = new WindowsTarget();
        using var desk = await CaptureDesk.Open(["seed.png"], platformTarget: targets);
        desk.Shown.Settings.Change(settings => settings with { AlsoCopyCapture = true });
        var first = await desk.Import(desk.Shown.Picture("first shot.png", 40, 30, (x, y) => new SkiaSharp.SKColor((byte)x, 90, (byte)y)));
        var second = await desk.Import(desk.Shown.Picture("second shot.png", 40, 30, (x, y) => new SkiaSharp.SKColor(90, (byte)x, (byte)y)));
        var third = await desk.Import(desk.Shown.Picture("third shot.png", 40, 30, (x, y) => new SkiaSharp.SKColor((byte)y, (byte)x, 120)));

        Assert.IsTrue((await TrayDesktop.Get(() => desk.Shown.Handoff.CopyCapture(desk.Shown.Window, first))).Succeeded);
        var cardA = await desk.Raise(first, CaptureKind.Screenshot, onClipboard: true);
        TrayDesktop.Run(() => StringAssert.Contains(cardA.Words.Line, CaptureNotification.PastesIt));

        Assert.IsTrue((await TrayDesktop.Get(() => desk.Shown.Handoff.CopyCapture(desk.Shown.Window, second))).Succeeded);
        var cardB = await desk.Raise(second, CaptureKind.Screenshot, onClipboard: true);
        await Eventually(() => TrayDesktop.Get(() => !cardA.Words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal)));
        TrayDesktop.Run(() =>
        {
            Assert.IsFalse(cardA.Words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "second capture retires first card's claim (G16, G26)");
            StringAssert.Contains(cardB.Words.Line, CaptureNotification.PastesIt);
        });

        try
        {
            TestMouse.Click(Centre(TrayDesktop.Get(() => UndoButton(cardB))));
            await Eventually(() => desk.Items().All(item => item.Id != second.Id));
            await desk.FinishNoticeExit(cardB);
            TrayDesktop.Run(() =>
                Assert.IsFalse(cardA.Words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "Undo on second capture leaves first card retired"));
        }
        finally
        {
            foreach (var entry in RecycleBinEntries.Of(second.FilePath))
            {
                File.Delete(entry.Recycled);
                File.Delete(entry.Record);
            }
        }

        Assert.IsTrue((await TrayDesktop.Get(() => desk.Shown.Handoff.CopyCapture(desk.Shown.Window, third))).Succeeded);
        var cardC = await desk.Raise(third, CaptureKind.Screenshot, onClipboard: true);
        TrayDesktop.Run(() => StringAssert.Contains(cardC.Words.Line, CaptureNotification.PastesIt));
        Assert.IsTrue((await TrayDesktop.Get(() => desk.Shown.Handoff.CopyText(desk.Shown.Window, "Copy", "query text"))).Succeeded);
        await Eventually(() => TrayDesktop.Get(() => !cardC.Words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal)));
        TrayDesktop.Run(() =>
            Assert.IsFalse(cardC.Words.Line.Contains(CaptureNotification.PastesIt, StringComparison.Ordinal), "search-text copy retires active capture card claim (G16, G26)"));
    }
}
