using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Pin tag and Unpin tag in a tag's context menu on the real desktop (G4, G17): right-clicking a tag chip or an entry
/// in Every tag pins the tag into the pinned section and unpins it back into the other chips.
/// </summary>
[TestClass]
public sealed class TagManagementPinnedWindowTests
{
    [TestMethod]
    [DataRow("chip")]
    [DataRow("chip picker")]
    [DataRow("selection picker")]
    [DataRow("preview picker")]
    public async Task ARealRightClickPinsAndUnpinsATagFromChipAndEveryTagLists(string origin)
    {
        using var pointer = TestMouse.PutBackAfterwards();
        using var shown = Open();
        var items = await shown.OpenStash(shown.Picture("first.png"), shown.Picture("second.png"), shown.Picture("bare.png"));
        var first = items.Single(item => item.Name == "first");
        var second = items.Single(item => item.Name == "second");
        await shown.Tag([first], "alpha");
        await shown.Tag([second], "beta");
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));

        var source = origin == "chip"
            ? TrayDesktop.Get(() => shown.Chip("#beta"))
            : await OpenPickerEntry(shown, first, origin, "beta");

        TestMouse.RightClick(await HitPoint(source));
        await Eventually(() => TrayDesktop.Get(() => source.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().First().Bounds.Height > 0));
        var pin = TrayDesktop.Get(() => ShownTagLists.Entry(source.ContextMenu!, "Pin tag"));
        var noticesBefore = TrayDesktop.Get(() => shown.Notices.Shown.ToArray());

        TestMouse.Click(await HitPoint(pin));
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.IsPinned("beta")));
        if (origin == "preview picker")
        {
            TrayDesktop.Run(() => shown.Preview.Close());
        }

        await Eventually(() => TrayDesktop.Get(() => shown.ShownChips().Skip(4).FirstOrDefault() == "#beta"));
        TrayDesktop.Run(() => CollectionAssert.AreEqual(noticesBefore, shown.Notices.Shown.ToArray(), "pinning raises no notice"));

        var afterPin = origin == "chip"
            ? TrayDesktop.Get(() => shown.Chip("#beta"))
            : await OpenPickerEntry(shown, first, origin, "beta");

        TestMouse.RightClick(await HitPoint(afterPin));
        await Eventually(() => TrayDesktop.Get(() => afterPin.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().First().Bounds.Height > 0));
        var unpin = TrayDesktop.Get(() => ShownTagLists.Entry(afterPin.ContextMenu!, "Unpin tag"));

        TestMouse.Click(await HitPoint(unpin));
        await Eventually(() => TrayDesktop.Get(() => !shown.Listing.IsPinned("beta") && shown.Listing.PinnedChips.Count == 0));
        if (origin == "preview picker")
        {
            TrayDesktop.Run(() => shown.Preview.Close());
        }

        TrayDesktop.Run(() => Assert.HasCount(1, shown.ChipRow.Children.OfType<Border>(), "section divider gone after last unpin"));
    }

    private static async Task<Button> OpenPickerEntry(ShownWindow shown, StashItem item, string origin, string tag)
    {
        var picker = TrayDesktop.Get(() =>
        {
            if (origin == "chip picker")
            {
                if (!shown.ChipRow.Picker.IsOpen)
                {
                    CollectionAssert.Contains(shown.ShownChips(), "Every tag");
                    RaiseClick(shown.Chip("Every tag"));
                }

                return shown.ChipRow.Picker;
            }

            shown.Listing.Select([item.Id], item.Id);
            if (origin == "preview picker")
            {
                if (!shown.Preview.IsOpen)
                {
                    shown.OpenPreview(item);
                    Tap(shown.PreviewPicture, Key.T, KeyModifiers.Control);
                }

                return shown.PreviewTags.Field.Picker;
            }

            if (!shown.TagField.IsVisible)
            {
                shown.Grid.Focus();
                Tap(shown.Grid, Key.T, KeyModifiers.Control);
            }

            return shown.TagField.Field.Picker;
        });

        if (origin != "chip picker" && !TrayDesktop.Get(() => picker.IsOpen))
        {
            var opener = TrayDesktop.Get(() => EveryTagButton(origin == "preview picker" ? shown.PreviewTags.Field : shown.TagField.Field));
            await Eventually(() => TrayDesktop.Get(() => opener.IsEffectivelyVisible));
            TrayDesktop.Run(() => RaiseClick(opener));
        }

        await Eventually(() => TrayDesktop.Get(() => picker.IsOpen));
        return TrayDesktop.Get(() => Entry(picker, tag));
    }

    private static async Task<PixelPoint> HitPoint(Control control)
    {
        PixelPoint at = default;
        await Eventually(() => TrayDesktop.Get(() =>
        {
            at = TestMouse.Centre(control);
            return TopLevel.GetTopLevel(control) is { } root
                && root.InputHitTest(root.PointToClient(at)) is Visual hit
                && hit.GetSelfAndVisualAncestors().Contains(control);
        }));
        return at;
    }
}
