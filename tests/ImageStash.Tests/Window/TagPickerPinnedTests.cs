using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;
using static ImageStash.Tests.Support.TagMenuControls;

namespace ImageStash.Tests.Window;

/// <summary>
/// The pinned symbol on rows of <see cref="ChipRow"/>'s Every tag dropdown (<see cref="TagPicker"/>): live pin/unpin,
/// Marked + Pinned simultaneously, dormant 0-item inert rows vs unpinned/merged 0-item rows, rename/merge/Undo, Import
/// stash replacement, <see cref="TagField"/> staying unpinned, and DPI-scaled width reservation for pinned entries.
/// </summary>
[TestClass]
public sealed class TagPickerPinnedTests
{
    [TestMethod]
    public async Task PinnedRowShowsPinGlyphBesideNameAndUpdatesLiveOnPinUnpinAndSearchMark()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.Import("a");
        var b = await listed.Stash.Import("b");
        listed.Stash.Tag(a.Id, "alpha");
        listed.Stash.Tag(b.Id, "beta");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "alpha")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Open(row);

            var alphaEntry = row.Picker.Entries.Single(e => e.Tag == "alpha");
            var betaEntry = row.Picker.Entries.Single(e => e.Tag == "beta");
            Assert.IsTrue(alphaEntry.Pinned);
            Assert.IsFalse(betaEntry.Pinned);

            var alphaButton = PickerRow(row.Picker, "alpha");
            var betaButton = PickerRow(row.Picker, "beta");
            AssertRowStructure(alphaButton, "alpha", pinned: true, marked: false, helpText: "1 item, pinned");
            AssertRowStructure(betaButton, "beta", pinned: false, marked: false, helpText: "1 item");

            // Search for #alpha: Marked + Pinned simultaneously on the same live row button.
            await listed.Listing.SetQuery("alpha");
            AssertRowStructure(alphaButton, "alpha", pinned: true, marked: true, helpText: "1 item, pinned");

            // Pin beta while the picker is open: updates the existing button live.
            Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "beta")).Succeeded);
            AssertRowStructure(betaButton, "beta", pinned: true, marked: false, helpText: "1 item, pinned");

            // Unpin alpha while the picker is open: keeps its search mark while hiding the pin glyph.
            Assert.IsTrue((await listed.Organising.UnpinTag(listed.Listing.Store!, "alpha")).Succeeded);
            AssertRowStructure(alphaButton, "alpha", pinned: false, marked: true, helpText: "1 item");
        }));
    }

    [TestMethod]
    public async Task DormantZeroCarrierPinKeepsPinGlyphOnInertRowWhileUnpinnedZeroCarrierRowStaysUnpinned()
    {
        using var listed = await ListedStash.Open();
        var pinnedItem = await listed.Stash.Import("pinned-item");
        var plainItem = await listed.Stash.Import("plain-item");
        listed.Stash.Tag(pinnedItem.Id, "kept");
        listed.Stash.Tag(plainItem.Id, "plain");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "kept")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Open(row);
            var keptButton = PickerRow(row.Picker, "kept");
            var plainButton = PickerRow(row.Picker, "plain");

            // Deleting the last item of a pinned tag leaves a dormant pin (G17): inert 0-item row still shows the pin glyph.
            Assert.IsTrue((await listed.Deletion.Delete([pinnedItem])).Succeeded);
            Assert.IsFalse(listed.Listing.IsPinned("kept"), "Listing.IsPinned keeps its live-only contract");
            Assert.IsFalse(keptButton.IsEnabled, "0-item row is inert");
            Assert.IsTrue(row.Picker.Entries.Single(e => e.Tag == "kept").Pinned);
            AssertRowStructure(keptButton, "kept", pinned: true, marked: false, helpText: "0 items, pinned");

            // Even after a scope reset drops dead pinned chip places, the open picker's dormant row stays pinned.
            await listed.Listing.ShowScope(Scope.All);
            Assert.IsEmpty(listed.Listing.PinnedChips);
            AssertRowStructure(keptButton, "kept", pinned: true, marked: false, helpText: "0 items, pinned");

            // Deleting the last item of an unpinned tag leaves an inert 0-item row with no pin glyph.
            Assert.IsTrue((await listed.Deletion.Delete([plainItem])).Succeeded);
            Assert.IsFalse(plainButton.IsEnabled);
            Assert.IsFalse(row.Picker.Entries.Single(e => e.Tag == "plain").Pinned);
            AssertRowStructure(plainButton, "plain", pinned: false, marked: false, helpText: "0 items");

            // Undo restores the pinned item and re-enables the row with its pin glyph intact.
            await listed.Notices.Undo(listed.Notices.Shown[0]);
            Assert.IsTrue(keptButton.IsEnabled);
            Assert.IsTrue(listed.Listing.IsPinned("kept"));
            AssertRowStructure(keptButton, "kept", pinned: true, marked: false, helpText: "1 item, pinned");
        }));
    }

    [TestMethod]
    public async Task RenameMergeAndUndoUpdatePinGlyphsLiveInOpenEveryTagPicker()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.Import("a");
        var b = await listed.Stash.Import("b");
        var c = await listed.Stash.Import("c");
        listed.Stash.Tag(a.Id, "p1");
        listed.Stash.Tag(b.Id, "p2");
        listed.Stash.Tag(c.Id, "u1");
        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "p1")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "p2")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Open(row);

            // 1. Non-merge rename of pinned tag keeps the pin glyph on the renamed row; Undo restores the old name pinned.
            Assert.IsTrue((await listed.Organising.RenameTag(store, "p1", "p1-renamed")).Succeeded);
            AssertRowStructure(PickerRow(row.Picker, "p1-renamed"), "p1-renamed", pinned: true, marked: false, helpText: "1 item, pinned");

            var renameUndo = listed.Notices.Shown.Last(n => listed.Notices.OffersUndo(n));
            await listed.Notices.Undo(renameUndo);
            AssertRowStructure(PickerRow(row.Picker, "p1"), "p1", pinned: true, marked: false, helpText: "1 item, pinned");

            // 2. Merge pinned p1 into unpinned u1: p1's inert 0-item row loses its pin glyph; u1 gains the pin glyph.
            var p1Button = PickerRow(row.Picker, "p1");
            var u1Button = PickerRow(row.Picker, "u1");
            Assert.IsTrue((await listed.Organising.RenameTag(store, "p1", "u1")).Succeeded);
            Assert.IsFalse(p1Button.IsEnabled);
            AssertRowStructure(p1Button, "p1", pinned: false, marked: false, helpText: "0 items");
            AssertRowStructure(u1Button, "u1", pinned: true, marked: false, helpText: "2 items, pinned");

            var mergeIntoUnpinnedUndo = listed.Notices.Shown.Last(n => listed.Notices.OffersUndo(n));
            await listed.Notices.Undo(mergeIntoUnpinnedUndo);
            Assert.IsTrue(p1Button.IsEnabled);
            AssertRowStructure(p1Button, "p1", pinned: true, marked: false, helpText: "1 item, pinned");
            AssertRowStructure(u1Button, "u1", pinned: false, marked: false, helpText: "1 item");

            // 3. Merge pinned p1 into pinned p2: p1's inert 0-item row loses its pin glyph (merged away, not dormant); p2 stays pinned.
            var p2Button = PickerRow(row.Picker, "p2");
            Assert.IsTrue((await listed.Organising.RenameTag(store, "p1", "p2")).Succeeded);
            Assert.IsFalse(p1Button.IsEnabled);
            AssertRowStructure(p1Button, "p1", pinned: false, marked: false, helpText: "0 items");
            AssertRowStructure(p2Button, "p2", pinned: true, marked: false, helpText: "2 items, pinned");

            var mergePinnedUndo = listed.Notices.Shown.Last(n => listed.Notices.OffersUndo(n));
            await listed.Notices.Undo(mergePinnedUndo);
            Assert.IsTrue(p1Button.IsEnabled);
            AssertRowStructure(p1Button, "p1", pinned: true, marked: false, helpText: "1 item, pinned");
            AssertRowStructure(p2Button, "p2", pinned: true, marked: false, helpText: "1 item, pinned");
        }));
    }

    [TestMethod]
    public async Task ImportStashReplacementReplacesEveryTagPinGlyphs()
    {
        using var listed = await ListedStash.Open();
        using var replacement = await ListedStash.Open();
        var oldItem = await listed.Stash.ImportFixture("old", "still.png");
        var newItem = await replacement.Stash.ImportFixture("new", "still.png");
        listed.Stash.Tag(oldItem.Id, "shared");
        replacement.Stash.Tag(newItem.Id, "shared");
        replacement.Stash.Tag(newItem.Id, "fresh");
        await listed.Listing.ShowScope(Scope.All);
        await replacement.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "shared")).Succeeded);
        Assert.IsTrue((await replacement.Organising.PinTag(replacement.Listing.Store!, "fresh")).Succeeded);

        var archive = replacement.Stash.Outside("replacement.zip");
        replacement.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await replacement.Transferring.Export(null!)).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Open(row);
            AssertRowStructure(PickerRow(row.Picker, "shared"), "shared", pinned: true, marked: false, helpText: "1 item, pinned");

            Assert.IsTrue((await listed.ImportStash(archive)).Succeeded);
            if (!row.Picker.IsOpen)
            {
                Open(row);
            }

            AssertRowStructure(PickerRow(row.Picker, "shared"), "shared", pinned: false, marked: false, helpText: "1 item");
            AssertRowStructure(PickerRow(row.Picker, "fresh"), "fresh", pinned: true, marked: false, helpText: "1 item, pinned");
        }));
    }

    [TestMethod]
    public async Task TagFieldPickerKeepsPinnedTagsWithoutPinGlyph()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("pic");
        listed.Stash.Tag(item.Id, "shared");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "shared")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            listed.Listing.Select([item.Id], item.Id);
            var host = new TagFieldOverlay(listed.Listing, listed.Organising, listed.Notices);
            host.Open(listed.Listing.SelectedItems, new Button());
            await OpenFieldPicker(host.Field);

            Assert.IsTrue(host.Field.Picker.IsOpen);
            var entry = host.Field.Picker.Entries.Single(e => e.Tag == "shared");
            Assert.IsFalse(entry.Pinned, "TagField entries stay unpinned by default");
            var button = PickerRow(host.Field.Picker, "shared");
            AssertRowStructure(button, "shared", pinned: false, marked: true, helpText: "1 item");
        }));
    }

    /// <summary>
    /// Pinned entries reserve <c>Ceiling(pinWidth * scaling) + Round(4 * scaling, ToEven)</c> extra physical pixels
    /// on top of <see cref="TagPicker.CardWidth(double, double, double)"/>, clamped to [180, 320].
    /// </summary>
    [TestMethod]
    [DataRow(1.0, 65 + 10 + 199 + 21 + 12 + 4)]
    [DataRow(1.25, 81 + 12 + 248 + 26 + 14 + 5)]
    [DataRow(1.5, 98 + 15 + 298 + 31 + 17 + 6)]
    [DataRow(1.75, 114 + 18 + 348 + 36 + 20 + 7)]
    [DataRow(2.0, 130 + 20 + 397 + 41 + 23 + 8)]
    [DataRow(2.25, 146 + 22 + 447 + 46 + 26 + 9)]
    public void PinnedCardWidthReservesPinGlyphAndGapInWholePhysicalPixels(double scaling, int pixels)
    {
        var width = TagPicker.CardWidth(198.3, 20.4, scaling, pinWidth: 11.2);

        Assert.AreEqual(pixels, width * scaling, 1e-6, $"at {scaling}: {width} units");
        Assert.AreEqual(TagPicker.CardWidth(198.3, 20.4, scaling), TagPicker.CardWidth(198.3, 20.4, scaling, pinWidth: 0), 1e-9);
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.5)]
    [DataRow(2.0)]
    public void PinnedCardWidthClampsToNarrowestAndWidest(double scaling)
    {
        Assert.AreEqual(180, TagPicker.CardWidth(12, 20, scaling, pinWidth: 11), 1e-9);
        Assert.AreEqual(320, TagPicker.CardWidth(400, 20, scaling, pinWidth: 11), 1e-9);
    }

    private static async Task OpenFieldPicker(TagField field)
    {
        var button = field.GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == "Every tag");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty && button.IsVisible)
            {
                ready.TrySetResult();
            }
        }

        button.PropertyChanged += Changed;
        try
        {
            if (!button.IsVisible)
            {
                await ready.Task;
            }

            Click(button);
        }
        finally
        {
            button.PropertyChanged -= Changed;
        }
    }

    private static void Open(ChipRow row)
    {
        var opener = row.Children.OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == "Every tag");
        Click(opener);
        Assert.IsTrue(row.Picker.IsOpen);
    }

    private static void AssertRowStructure(Button button, string tag, bool pinned, bool marked, string helpText)
    {
        Assert.AreEqual(tag, AutomationProperties.GetName(button));
        Assert.AreEqual(helpText, AutomationProperties.GetHelpText(button));

        var outer = (Grid)button.Content!;
        var mark = (TextBlock)outer.Children[0];
        var label = (Grid)outer.Children[1];
        var count = (TextBlock)outer.Children[2];
        var pin = (TextBlock)label.Children[0];
        var words = (TextBlock)label.Children[1];

        Assert.AreEqual(0, Grid.GetColumn(mark));
        Assert.AreEqual(1, Grid.GetColumn(label));
        Assert.AreEqual(2, Grid.GetColumn(count));
        Assert.AreEqual(0, Grid.GetColumn(pin));
        Assert.AreEqual(1, Grid.GetColumn(words));

        Assert.AreEqual(marked ? 1 : 0, mark.Opacity);
        Assert.AreEqual(PinnedChipSection.PinGlyph, pin.Text);
        Assert.AreEqual(PinnedChipSection.PinGlyphSize, pin.FontSize);
        Assert.AreEqual(new Thickness(0, 0, PinnedChipSection.PinGlyphGap, 0), pin.Margin);
        Assert.AreEqual(pinned, pin.IsVisible);
        Assert.AreEqual(tag, words.Text);
        Assert.AreEqual(TextTrimming.CharacterEllipsis, words.TextTrimming);
    }
}
