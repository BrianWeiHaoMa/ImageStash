using Avalonia;
using ImageStash.Seams;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Real <see cref="StashWindow.SummonFromShortcut"/> through <see cref="WindowActivation.WithOwnActivation"/> on
/// foreground editing and pinned summons (G2, G8): verifies a pending late hook report still resolves the paste target
/// after pressing the open shortcut while ImageStash is already in front.
/// </summary>
[TestClass]
public sealed class TargetSummonLateResolutionTests
{
    [TestMethod]
    public async Task ForegroundPinnedAndEditingShortcutSummonsPreservePendingLateTargetResolution()
    {
        var target = new PresetTarget
        {
            InFront = new ForegroundReading(true, null),
            Before = null,
        };
        using var shown = ShownWindow.Open(target: target);
        var item = (await shown.OpenStash(shown.Picture("summon-late.png"))).Single();

        // Pinned summon while ImageStash is already foreground with a pending late activation report.
        TrayDesktop.Run(() =>
        {
            shown.Window.PasteTarget.FromActivation(target);
            Assert.IsNull(shown.Window.PasteTarget.Current);
            shown.Window.SummonFromShortcut(new ForegroundReading(true, null), new SummonAnchor(new PixelPoint(200, 200), null));
        });
        target.Before = PresetTarget.App("Teams");
        target.ReportLate();
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Window.PasteTarget.Current == PresetTarget.App("Teams")));

        // Editing summon in flyout mode while ImageStash is foreground with a pending late activation report.
        TrayDesktop.Run(() =>
        {
            shown.Window.Close();
            shown.Window.SummonFromShortcut(new ForegroundReading(false, PresetTarget.App("Slack")), new SummonAnchor(new PixelPoint(200, 200), null));
        });
        await TrayDesktop.Get(() => shown.Editing.Open(item, EditOrigin.Grid));

        TrayDesktop.Run(() =>
        {
            target.Before = null;
            shown.Window.PasteTarget.FromActivation(target);
            Assert.IsNull(shown.Window.PasteTarget.Current);
            shown.Window.SummonFromShortcut(new ForegroundReading(true, null), new SummonAnchor(new PixelPoint(200, 200), null));
        });
        target.Before = PresetTarget.App("Discord");
        target.ReportLate();
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Window.PasteTarget.Current == PresetTarget.App("Discord")));
    }
}
