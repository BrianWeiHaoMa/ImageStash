using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Real desktop layout checks for <see cref="TagField"/> in both "Tags of …" (<see cref="TagFieldOverlay"/>) and the
/// preview (<see cref="PreviewTags"/>): the text box and its Every tag chevron button stay together as one unit across
/// every wrapping boundary, remain on the first row beside a short tag when both fit, keep long typed text within the
/// field's width, keep an open Every tag popup anchored when a pick wraps the input pair, and never overlap in a narrow
/// field.
/// </summary>
[TestClass]
public sealed class TagFieldLayoutTests
{
    [TestMethod]
    public async Task TheTagBoxAndEveryTagChevronNeverSplitAcrossRowsInOverlayOrPreview()
    {
        using var shown = ShownWindow.Open();
        var item = (await shown.OpenStash(shown.Picture("wrap layout.png"))).Single();
        await shown.Tag([item], "seed");

        // 1. Context menu / Ctrl+T overlay ("Tags of …")
        TrayDesktop.Run(() =>
        {
            shown.Grid.Focus();
            shown.Listing.Select([item.Id], item.Id);
            shown.RightClick(item.Id);
            shown.ClickMenuEntry("Add tags…");
            shown.CloseMenu();
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.TagField.IsVisible && shown.TagBox.IsFocused));
        TrayDesktop.Run(() => AssertInputUnitLayout(shown, shown.TagField.Field, shown.TagBox, "Tags of … overlay"));

        TrayDesktop.Run(() => ShownWindow.Press(shown.TagBox, Avalonia.Input.Key.Escape));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.TagField.IsVisible));

        // 2. Preview tags row
        TrayDesktop.Run(() => shown.OpenPreview(item));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Preview.Facts.Count > 0));
        TrayDesktop.Run(() => AssertInputUnitLayout(shown, shown.PreviewTags.Field, shown.PreviewTagBox, "Preview"));
    }

    [TestMethod]
    public async Task AnOpenEveryTagPopupFollowsTheChevronWhenPickingATagMovesOrWrapsTheInputPair()
    {
        using var shown = ShownWindow.Open();
        var items = await shown.OpenStash(shown.Picture("popup target.png"), shown.Picture("popup donor.png"));
        var target = items.Single(i => i.Name == "popup target");
        var donor = items.Single(i => i.Name == "popup donor");
        var wideTag = new string('m', 24);
        await shown.Tag([donor], $"cat {wideTag}");

        // 1. In "Tags of …" (top-aligned overlay), picking a wide tag wraps the input pair down in screen Y.
        TrayDesktop.Run(() =>
        {
            shown.Grid.Focus();
            shown.Listing.Select([target.Id], target.Id);
            shown.RightClick(target.Id);
            shown.ClickMenuEntry("Add tags…");
            shown.CloseMenu();
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() =>
            shown.TagField.IsVisible && ShownWindow.EveryTagButton(shown.TagField.Field).IsEffectivelyVisible));
        TrayDesktop.Run(() =>
        {
            ShownWindow.RaiseClick(ShownWindow.EveryTagButton(shown.TagField.Field));
            Assert.IsTrue(shown.TagField.Field.Picker.IsOpen);
            shown.Window.UpdateLayout();
        });

        var overlayBefore = PopupPositions(shown, shown.TagField.Field);
        TrayDesktop.Run(() => ShownWindow.RaiseClick(ShownWindow.Entry(shown.TagField.Field.Picker, wideTag)));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.TagField.Field.Tags.Contains(wideTag)));
        var overlayAfter = PopupPositions(shown, shown.TagField.Field);

        Assert.IsGreaterThan(overlayBefore.ChevronScreen.Y + 20, overlayAfter.ChevronScreen.Y,
            $"overlay: picking {wideTag} should wrap the chevron down in screen Y ({overlayBefore} -> {overlayAfter})");
        Assert.IsGreaterThan(overlayBefore.PopupScreen.Y + 20, overlayAfter.PopupScreen.Y,
            $"overlay: the open Every tag popup should follow the chevron down ({overlayBefore} -> {overlayAfter})");

        TrayDesktop.Run(() =>
        {
            ShownWindow.Press(shown.TagBox, Avalonia.Input.Key.Escape);
            ShownWindow.Press(shown.TagBox, Avalonia.Input.Key.Escape);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.TagField.IsVisible));

        // 2. In the preview, picking a short tag shifts the input pair right on row 1 in screen X.
        await shown.Listing.Store!.RemoveTag([target], wideTag);
        TrayDesktop.Run(() => shown.OpenPreview(target));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() =>
            shown.Preview.Facts.Count > 0 && shown.PreviewTags.Field.Tags.Count == 0
            && ShownWindow.EveryTagButton(shown.PreviewTags.Field).IsEffectivelyVisible));
        TrayDesktop.Run(() =>
        {
            ShownWindow.RaiseClick(ShownWindow.EveryTagButton(shown.PreviewTags.Field));
            Assert.IsTrue(shown.PreviewTags.Field.Picker.IsOpen);
            shown.Window.UpdateLayout();
        });

        var previewBefore = PopupPositions(shown, shown.PreviewTags.Field);
        TrayDesktop.Run(() => ShownWindow.RaiseClick(ShownWindow.Entry(shown.PreviewTags.Field.Picker, "cat")));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.PreviewTags.Field.Tags.Contains("cat")));
        var previewAfter = PopupPositions(shown, shown.PreviewTags.Field);

        Assert.IsGreaterThan(previewBefore.ChevronScreen.X + 30, previewAfter.ChevronScreen.X,
            $"preview: picking a short tag should shift the chevron right ({previewBefore} -> {previewAfter})");
        Assert.IsGreaterThan(previewBefore.PopupScreen.X + 30, previewAfter.PopupScreen.X,
            $"preview: the open Every tag popup should follow the chevron right ({previewBefore} -> {previewAfter})");
    }

    private static (PixelPoint ChevronScreen, PixelPoint PopupScreen) PopupPositions(ShownWindow shown, TagField field) =>
        TrayDesktop.Get(() =>
        {
            shown.Window.UpdateLayout();
            var everyTag = ShownWindow.EveryTagButton(field);
            var root = (PopupRoot)TopLevel.GetTopLevel(field.Picker.Child!)!;
            root.UpdateLayout();
            return (everyTag.PointToScreen(default), root.PointToScreen(default));
        });

    [TestMethod]
    public async Task NarrowFieldDoesNotOverlapTextBoxAndEveryTagChevron()
    {
        using var shown = ShownWindow.Open();
        var item = (await shown.OpenStash(shown.Picture("narrow.png"))).Single();
        await shown.Tag([item], "seed");
        TrayDesktop.Run(() => shown.OpenPreview(item));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Preview.Facts.Count > 0));

        TrayDesktop.Run(() =>
        {
            var field = shown.PreviewTags.Field;
            var box = shown.PreviewTagBox;
            var everyTag = ShownWindow.EveryTagButton(field);
            field.MaxWidth = 180;
            field.Show([], [new("seed", 1)], []);
            shown.Window.UpdateLayout();

            var boxPos = box.TranslatePoint(default, field)!.Value;
            var chevronPos = everyTag.TranslatePoint(default, field)!.Value;
            Assert.IsGreaterThanOrEqualTo(-0.5, boxPos.X, $"box should not overflow past left edge (boxX={boxPos.X:F1})");
            Assert.IsLessThanOrEqualTo(chevronPos.X + 0.5, boxPos.X + box.Bounds.Width,
                $"box right edge ({boxPos.X + box.Bounds.Width:F1}) must not overlap chevron ({chevronPos.X:F1})");
            Assert.IsLessThanOrEqualTo(180.5, chevronPos.X + everyTag.Bounds.Width,
                $"chevron right edge ({chevronPos.X + everyTag.Bounds.Width:F1}) should fit inside the 180-DIP field");
        });
    }

    [TestMethod]
    public async Task TypingHidesTheChevronWithoutReservingItsWidthSoTheBoxCanStayOnTheFirstRow()
    {
        using var shown = ShownWindow.Open();
        var item = (await shown.OpenStash(shown.Picture("typing fit.png"))).Single();
        await shown.Tag([item], "seed");
        TrayDesktop.Run(() => shown.OpenPreview(item));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Preview.Facts.Count > 0));

        TrayDesktop.Run(() =>
        {
            var field = shown.PreviewTags.Field;
            var box = shown.PreviewTagBox;
            var everyTag = ShownWindow.EveryTagButton(field);
            var existing = new TagCount[] { new("seed", 1), new("other", 1) };

            // Find a single-tag width where the box + chevron wrap to row 2, but the box alone still fits on row 1.
            var foundBoundary = false;
            for (var length = 1; length <= 40; length++)
            {
                var tag = new string('m', length);
                field.Show([tag], existing, [tag]);
                box.Text = "";
                shown.Window.UpdateLayout();

                var chip = field.GetVisualDescendants().OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == $"Remove tag {tag}")
                    .FindAncestorOfType<Border>()!;
                var chipTop = chip.TranslatePoint(default, field)!.Value.Y;
                var chipRight = chip.TranslatePoint(new Point(chip.Bounds.Width, 0), field)!.Value.X;
                var remaining = field.Bounds.Width - chipRight - 6;

                if (remaining is >= 166 and <= 192)
                {
                    foundBoundary = true;
                    var emptyBoxY = box.TranslatePoint(default, field)!.Value.Y;
                    Assert.IsGreaterThan(chipTop + 20, emptyBoxY,
                        $"with chevron visible and {remaining:F1} DIP remaining, the pair must wrap onto row 2");
                    AssertGlued(field, box, everyTag, "boundary empty");

                    box.Text = "a";
                    shown.Window.UpdateLayout();
                    Assert.IsFalse(everyTag.IsEffectivelyVisible);
                    var typedBoxY = box.TranslatePoint(default, field)!.Value.Y;
                    Assert.IsLessThanOrEqualTo(4.0, Math.Abs(typedBoxY - chipTop),
                        $"while typing hides the chevron, the box should not reserve its 38 DIP and should fit on row 1 (chipY={chipTop:F1}, boxY={typedBoxY:F1})");

                    box.Text = "";
                    shown.Window.UpdateLayout();
                    AssertGlued(field, box, everyTag, "boundary cleared");
                    break;
                }
            }

            Assert.IsTrue(foundBoundary, "expected to find a tag chip width leaving 166..192 DIP remaining on row 1");
        });
    }

    private static void AssertInputUnitLayout(ShownWindow shown, TagField field, TextBox box, string hostName)
    {
        var existing = new TagCount[] { new("seed", 1), new("other", 1) };
        var everyTag = ShownWindow.EveryTagButton(field);

        // Short tag + box + chevron all fit on the first row together.
        field.Show(["a"], existing, ["a"]);
        shown.Window.UpdateLayout();
        var firstChip = field.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Remove tag a")
            .FindAncestorOfType<Border>()!;
        var firstChipTop = firstChip.TranslatePoint(default, field)!.Value.Y;
        var boxPos = box.TranslatePoint(default, field)!.Value;
        var chevronPos = everyTag.TranslatePoint(default, field)!.Value;
        Assert.IsTrue(everyTag.IsEffectivelyVisible, $"{hostName}: Every tag chevron should be visible");
        Assert.IsLessThanOrEqualTo(4.0, Math.Abs(boxPos.Y - firstChipTop),
            $"{hostName}: short tag and input unit should share the first row (chip Y={firstChipTop:F1}, box Y={boxPos.Y:F1})");
        AssertGlued(field, box, everyTag, $"{hostName} [single short tag]");

        // Sweep tag combinations across the full width of a row (and multi-row) so the box hits every wrapping edge.
        for (var prefixCount = 0; prefixCount <= 3; prefixCount++)
        {
            var prefix = Enumerable.Range(1, prefixCount).Select(i => $"t{i}").ToList();
            for (var length = 1; length <= 32; length++)
            {
                var tags = prefix.Append(new string('m', length)).ToList();
                field.Show(tags, existing, tags);
                shown.Window.UpdateLayout();
                AssertGlued(field, box, everyTag, $"{hostName} [prefix={prefixCount}, len={length}]");
            }
        }

        // Long typed text stays within the field width rather than overflowing right, and clearing restores the chevron beside the box.
        field.Show(["a"], existing, ["a"]);
        box.Text = new string('w', 120);
        shown.Window.UpdateLayout();
        Assert.IsFalse(everyTag.IsEffectivelyVisible, $"{hostName}: chevron hides while typing");
        var typedBoxRight = box.TranslatePoint(new Point(box.Bounds.Width, 0), field)!.Value.X;
        Assert.IsLessThanOrEqualTo(field.Bounds.Width + 0.5, typedBoxRight,
            $"{hostName}: long typed text must not push the box past the field width ({typedBoxRight:F1} > {field.Bounds.Width:F1})");

        box.Text = "";
        shown.Window.UpdateLayout();
        AssertGlued(field, box, everyTag, $"{hostName} [after clearing text]");
    }

    private static void AssertGlued(TagField field, TextBox box, Button everyTag, string context)
    {
        Assert.IsTrue(everyTag.IsEffectivelyVisible, $"{context}: Every tag chevron should be visible");
        var boxTopLeft = box.TranslatePoint(default, field)!.Value;
        var chevronTopLeft = everyTag.TranslatePoint(default, field)!.Value;
        Assert.IsLessThanOrEqualTo(1.0, Math.Abs(boxTopLeft.Y - chevronTopLeft.Y),
            $"{context}: box (Y={boxTopLeft.Y:F1}) and Every tag chevron (Y={chevronTopLeft.Y:F1}) split across rows");
        var gap = chevronTopLeft.X - (boxTopLeft.X + box.Bounds.Width);
        Assert.IsTrue(gap is >= 2.0 and <= 12.0,
            $"{context}: Every tag chevron should sit right beside the box (gap={gap:F1}, boxRight={boxTopLeft.X + box.Bounds.Width:F1}, chevronX={chevronTopLeft.X:F1})");
        var chevronRight = chevronTopLeft.X + everyTag.Bounds.Width;
        Assert.IsLessThanOrEqualTo(field.Bounds.Width + 0.5, chevronRight,
            $"{context}: Every tag chevron must stay inside the field ({chevronRight:F1} > {field.Bounds.Width:F1})");
    }
}
