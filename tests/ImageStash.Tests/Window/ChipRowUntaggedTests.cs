using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ImageStash.Look;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;

namespace ImageStash.Tests.Window;

/// <summary>
/// The Untagged filter in the chip row (G4, G5, G8, G17): right-edge chip reachability, the lit Untagged chip and its
/// held slot under the pointer, immediate toggle before Enter, non-tag behavior, way out at zero items or zero tags,
/// narrow-row room, and exclusion from every other tag list.
/// </summary>
[TestClass]
public sealed class ChipRowUntaggedTests
{
    [TestMethod]
    public async Task RightEdgeChipShowsWhenUntaggedAndTaggedItemsCoexistEvenWhenAllTagsFitAndHidesWhenAllTaggedOrNoTags()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        var bare = await listed.Stash.Import("bare");
        await listed.Organising.AddTag([cat], "cat");
        await listed.Organising.AddTag([dog], "dog");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            var everyTag = LayoutWide(row);
            Assert.IsTrue(everyTag.IsHitTestVisible, "two fitting tags plus one untagged item keeps Every tag in reach (G4)");

            Click(everyTag);
            Assert.IsTrue(row.Picker.IsOpen);
            Assert.AreEqual(new TagPickerHeader(UntaggedChip.EntryLabel(1), Marked: false), row.Picker.Header);
            row.Picker.Close();

            Assert.IsTrue((await listed.Organising.AddTag([bare], "cat")).Succeeded);
            everyTag = LayoutWide(row);
            Assert.IsFalse(everyTag.IsHitTestVisible, "every picture tagged and every tag fitting: no Every tag chip (G4)");

            Assert.IsTrue((await listed.Organising.RemoveTag([cat, bare], "cat")).Succeeded);
            Assert.IsTrue((await listed.Organising.RemoveTag([dog], "dog")).Succeeded);
            everyTag = LayoutWide(row);
            Assert.IsFalse(everyTag.IsHitTestVisible, "no tag in the stash and Untagged off: no Every tag chip (G4)");
            Click(everyTag);
            Assert.IsFalse(row.Picker.IsOpen, "with no tag and Untagged off the list does not open");
        }));
    }

    [TestMethod]
    public async Task LitUntaggedChipStandsAtHeadOfTagChipsWithTooltipAndClickTurnsUntaggedOffLeavingBoxWords()
    {
        using var listed = await ListedStash.Open();
        var tagged = await listed.Stash.Import("pic tagged");
        var bare = await listed.Stash.Import("pic bare");
        await listed.Organising.AddTag([tagged], "reaction");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var box = WindowLayout.SearchBox();
            SearchBoxQuery.Wire(box, listed.Listing, new SummonSelection());
            box.Text = "pic";
            await listed.Listing.Settle();

            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            var everyTag = LayoutWide(row);
            Click(everyTag);
            Assert.IsTrue(row.Picker.IsOpen);

            Click(row.Picker.HeaderButton!);
            await listed.Listing.Settle();

            Assert.IsTrue(listed.Listing.UntaggedOnly);
            Assert.AreEqual("pic", box.Text, "turning Untagged on writes no word into the box (G5)");
            Assert.AreEqual("pic", listed.Listing.Query);
            CollectionAssert.AreEqual(new[] { bare.Id }, listed.Listing.Items.Select(item => item.Id).ToArray());

            var buttons = row.Children.OfType<Button>().ToList();
            var untagged = buttons[4];
            Assert.AreEqual(Listing.UntaggedLabel, untagged.Content);
            Assert.AreEqual(Listing.UntaggedLabel, AutomationProperties.GetName(untagged));
            Assert.AreEqual(UntaggedChip.ToolTipText, ToolTip.GetTip(untagged));
            Assert.IsTrue(untagged.Classes.Contains(LookStyles.Lit), "lit while Untagged is on (G5)");
            Assert.IsTrue(untagged.IsEnabled);
            Assert.AreEqual(1d, untagged.Opacity);
            Assert.IsFalse(untagged.Focusable);

            Click(untagged);
            await listed.Listing.Settle();
            Assert.IsFalse(listed.Listing.UntaggedOnly);
            Assert.AreEqual("pic", box.Text, "clicking the Untagged chip leaves the box's words (G5)");
            Assert.AreEqual("pic", listed.Listing.Query);
            Assert.HasCount(2, listed.Listing.Items);
        }));
    }

    [TestMethod]
    public async Task ClickingLitUntaggedChipHoldsItsSlotUntilRowTakesNewOrderSoSecondClickDoesNotFilterByATag()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        await listed.Stash.Import("bare");
        await listed.Organising.AddTag([cat], "cat");
        await listed.Organising.AddTag([dog], "dog");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            await listed.Listing.SetUntaggedOnly(true);
            LayoutWide(row);

            var untagged = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Listing.UntaggedLabel);
            var catChip = row.Children.OfType<Button>().Single(button => button.Content as string == "#cat");
            var untaggedBounds = untagged.Bounds;
            var catBounds = catChip.Bounds;

            Click(untagged);
            await listed.Listing.Settle();
            LayoutWide(row);

            Assert.IsFalse(listed.Listing.UntaggedOnly);
            Assert.IsTrue(row.Children.Contains(untagged), "the slot stays held after click-off (G4, G5)");
            Assert.IsFalse(untagged.IsEnabled, "disabled so a second click at the same spot does nothing");
            Assert.IsFalse(untagged.Classes.Contains(LookStyles.Lit));
            Assert.IsLessThan(1d, untagged.Opacity);
            Assert.AreEqual(untaggedBounds, untagged.Bounds);
            Assert.AreEqual(catBounds, catChip.Bounds, "the first tag chip does not slide under the pointer");

            // A second click at the held slot cannot filter by any tag.
            Assert.AreEqual("", listed.Listing.Query);

            // Choosing a scope makes the row take its order and releases the held slot.
            await listed.Listing.ChooseScope(Scope.All);
            LayoutWide(row);
            Assert.IsFalse(row.Children.Contains(untagged), "the held slot leaves once the row next takes its order (G4)");
            Assert.AreEqual(untaggedBounds.Left, row.Children.OfType<Button>().Single(button => button.Content as string == "#cat").Bounds.Left);

            // Turning Untagged off via Esc (ClearSearch) leaves no held slot.
            await listed.Listing.SetUntaggedOnly(true);
            LayoutWide(row);
            Assert.IsTrue(row.Children.Contains(untagged));
            await listed.Listing.ClearSearch();
            LayoutWide(row);
            Assert.IsFalse(row.Children.Contains(untagged), "clearing the search reorders the row with no held slot");
        }));
    }

    [TestMethod]
    public async Task ClickingUntaggedEntryTurnsUntaggedOnImmediatelySoEnterPressedStraightAfterHandsOverFirstUntaggedPicture()
    {
        using var listed = await ListedStash.Open();
        var bare = await listed.Stash.ImportFixture("bare", "still.png");
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(5);
        var tagged = await listed.Stash.ImportFixture("tagged", "animated.gif");
        await listed.Organising.AddTag([tagged], "cat");
        await listed.Listing.ShowScope(Scope.All);
        Assert.AreEqual(tagged.Id, listed.Listing.Items[0].Id, "tagged is first in All before Untagged turns on");

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            var everyTag = LayoutWide(row);
            Click(everyTag);
            Assert.IsTrue(row.Picker.IsOpen);

            Task enter;
            using (listed.Stash.HoldStore())
            {
                // Click Untagged while the store is held: the turn must register synchronously, before any tag read.
                Click(row.Picker.HeaderButton!);
                Assert.IsTrue(listed.Listing.UntaggedOnly, "Untagged turns on at the click without waiting on a read (G8)");
                Assert.IsFalse(listed.Listing.ShowsRequestedView, "the Untagged rows have not arrived yet");

                enter = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
                listed.Keys.Released(Key.Enter);
            }

            await enter;
            await listed.Listing.Settle();
            CollectionAssert.AreEqual(new[] { bare.Id }, listed.Clipboard.Holds!.Items.ToArray(),
                "Enter pressed straight after clicking Untagged hands over the first Untagged picture (G8)");
        }));
    }

    [TestMethod]
    public async Task UntaggedChipAndEntryHaveNoTagMenuAndAcceptNoTileDrop()
    {
        using var listed = await ListedStash.Open();
        var bare = await listed.Stash.Import("bare");
        var tagged = await listed.Stash.Import("tagged");
        await listed.Organising.AddTag([tagged], "cat");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var drag = new OwnDrag([bare]);
            var row = new ChipRow(listed.Listing, listed.Organising, () => drag);
            await listed.Listing.SetUntaggedOnly(true);
            var everyTag = LayoutWide(row);
            Click(everyTag);

            var chip = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Listing.UntaggedLabel);
            var entry = row.Picker.HeaderButton!;

            Assert.IsNull(chip.ContextMenu, "Untagged chip has no tag menu (G5, G17)");
            Assert.IsFalse(TagMenuControls.RequestMenu(chip).Handled);
            Assert.IsNull(entry.ContextMenu, "Untagged entry has no tag menu (G5, G17)");
            Assert.IsFalse(TagMenuControls.RequestMenu(entry).Handled);

            Assert.IsFalse(DragDrop.GetAllowDrop(chip));
            Assert.IsFalse(DragDrop.GetAllowDrop(entry));
            RaiseDrop(chip);
            Assert.IsFalse(drag.TakenByChip, "Untagged chip takes no tile drop (G5, G17)");
            RaiseDrop(entry);
            Assert.IsFalse(drag.TakenByChip, "Untagged entry takes no tile drop (G5, G17)");
        }));

        Assert.IsEmpty((await listed.Stash.Store!.Item(bare.Id)).Value!.Tags, "dragging onto Untagged changes no picture's tags");
    }

    [TestMethod]
    public async Task UntaggedRemainsReachableToTurnOffWhenLastUntaggedPictureIsTaggedOrLastTagIsRemoved()
    {
        using var listed = await ListedStash.Open();
        var bare = await listed.Stash.Import("bare");
        var tagged = await listed.Stash.Import("tagged");
        await listed.Organising.AddTag([tagged], "cat");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            await listed.Listing.SetUntaggedOnly(true);
            Assert.IsTrue((await listed.Organising.AddTag([bare], "cat")).Succeeded);
            LayoutWide(row);

            Assert.IsTrue(listed.Listing.NoMatch, "nothing left untagged");
            var chip = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Listing.UntaggedLabel);
            Assert.IsTrue(chip.IsHitTestVisible && chip.IsEnabled && chip.Classes.Contains(LookStyles.Lit),
                "the lit Untagged chip stays reachable when nothing is listed (G5)");
            Click(chip);
            await listed.Listing.Settle();
            Assert.IsFalse(listed.Listing.UntaggedOnly);
            Assert.HasCount(2, listed.Listing.Items);

            // Turn Untagged back on, then remove the stash's last tag so no tag exists.
            await listed.Listing.SetUntaggedOnly(true);
            Assert.IsTrue((await listed.Organising.RemoveTag([bare, tagged], "cat")).Succeeded);
            Assert.IsEmpty(listed.Listing.Tags);

            var everyTag = LayoutWide(row);
            Assert.IsTrue(everyTag.IsHitTestVisible, "Every tag stays in reach while Untagged is on even with no tag left (G4)");
            Click(everyTag);
            Assert.IsTrue(row.Picker.IsOpen, "the list still opens on the Untagged entry with no tag left (G4)");
            Assert.IsEmpty(row.Picker.Entries);
            Assert.AreEqual(new TagPickerHeader(UntaggedChip.EntryLabel(2), Marked: true), row.Picker.Header);

            Click(row.Picker.HeaderButton!);
            await listed.Listing.Settle();
            Assert.IsFalse(listed.Listing.UntaggedOnly);
        }));
    }

    [TestMethod]
    public async Task EveryTagStillOpensOnUntaggedWhenStaleReadFailsWhileUntaggedIsOn()
    {
        using var listed = await ListedStash.Open();
        var tagged = await listed.Stash.Import("tagged");
        await listed.Organising.AddTag([tagged], "cat");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            await listed.Listing.SetUntaggedOnly(true);
            Assert.IsTrue((await listed.Stash.Store!.RemoveTag([tagged], "cat")).Single().Succeeded);

            using (listed.Stash.HoldStore())
            {
                var everyTag = LayoutWide(row);
                Assert.IsTrue(everyTag.IsHitTestVisible);
                Click(everyTag);
                // Opening retries the stale catalogue read, which fails under the store lock; while Untagged is on, it still opens.
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Changed(object? _, AvaloniaPropertyChangedEventArgs e)
                {
                    if (e.Property == TagPicker.IsOpenProperty && row.Picker.IsOpen)
                    {
                        opened.TrySetResult();
                    }
                }

                row.Picker.PropertyChanged += Changed;
                try
                {
                    if (!row.Picker.IsOpen)
                    {
                        await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                }
                finally
                {
                    row.Picker.PropertyChanged -= Changed;
                }

                Assert.IsTrue(row.Picker.IsOpen, "Every tag still opens on Untagged even when a stale read fails");
                Click(row.Picker.HeaderButton!);
                Assert.IsFalse(listed.Listing.UntaggedOnly);
            }

            await listed.Listing.Refresh();
        }));
    }

    [TestMethod]
    public async Task UntaggedChipNeverPushesScopesOrRightEdgeChipOutAndTakesRoomBeforeTagChips()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        await listed.Stash.Import("bare");
        await listed.Organising.AddTag([cat], "cat");
        await listed.Organising.AddTag([dog], "dog");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            await listed.Listing.SetUntaggedOnly(true);
            row.Measure(new Size(600, 40));
            Dispatcher.UIThread.RunJobs();

            var untagged = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Listing.UntaggedLabel);
            var catChip = row.Children.OfType<Button>().Single(button => button.Content as string == "#cat");
            var dogChip = row.Children.OfType<Button>().Single(button => button.Content as string == "#dog");
            var everyTag = row.Children.OfType<Button>().Last();
            untagged.Width = 70;
            catChip.Width = 50;
            dogChip.Width = 50;
            everyTag.Width = 40;

            // Exact narrowest width for 4 scopes (36 each, 3*6 gaps) + spacing (6) + Every tag (40) = 208.
            var narrow = new Size(4 * 36 + 3 * 6 + 6 + 40, 40);
            row.Measure(narrow);
            row.Arrange(new Rect(narrow));
            Assert.IsTrue(row.Children.OfType<Button>().Take(4).All(scope => scope.IsHitTestVisible), "all four scopes fit");
            Assert.IsTrue(everyTag.IsHitTestVisible, "Every tag is not pushed out of a narrow row (G4)");
            Assert.IsFalse(untagged.IsHitTestVisible, "Untagged hides rather than pushing scopes or Every tag out");
            Assert.IsFalse(catChip.IsHitTestVisible);

            // Room for separator (1 + 2*2 = 5) + Untagged (70) + two gaps (12), not #cat (50 + 6).
            var oneChip = new Size(narrow.Width + 6 + 5 + 6 + 70, 40);
            row.Measure(oneChip);
            row.Arrange(new Rect(oneChip));
            Assert.IsTrue(row.Children.OfType<Button>().Take(4).All(scope => scope.IsHitTestVisible));
            Assert.IsTrue(untagged.IsHitTestVisible, "Untagged takes room before any tag chip (G4, G5)");
            Assert.IsTrue(everyTag.IsHitTestVisible);
            Assert.IsFalse(catChip.IsHitTestVisible);
            Assert.IsFalse(dogChip.IsHitTestVisible);
        }));
    }

    [TestMethod]
    public async Task UntaggedNeverAppearsInOtherTagLists()
    {
        using var listed = await ListedStash.Open();
        var tagged = await listed.Stash.ImportFixture("tagged", "animated.gif");
        var bare = await listed.Stash.ImportFixture("bare", "still.png");
        await listed.Organising.AddTag([tagged], "cat");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetUntaggedOnly(true);

        var add = TagLists.AddTagEntries(listed.Listing.Tags, [tagged]);
        var remove = TagLists.RemoveTagEntries(listed.Listing.Tags, [tagged]);
        CollectionAssert.AreEqual(new[] { "cat" }, add.Where(entry => entry.Tag is not null).Select(entry => entry.Tag).ToArray());
        CollectionAssert.AreEqual(new[] { "cat" }, remove.Select(entry => entry.Tag).ToArray());

        var suggestions = TagField.SuggestionsFor("un", listed.Listing.Tags, []);
        Assert.IsEmpty(suggestions);
        var allSuggestions = TagField.SuggestionsFor("c", listed.Listing.Tags, []);
        CollectionAssert.AreEqual(new[] { "cat" }, allSuggestions.Select(entry => entry.Tag).ToArray());

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            listed.Listing.Select([bare.Id], bare.Id);
            var overlay = new TagFieldOverlay(listed.Listing, listed.Organising, listed.Notices);
            overlay.Open([bare], new Button());
            await OpenFieldPicker(overlay.Field);
            Assert.IsTrue(overlay.Field.Picker.IsOpen);
            Assert.IsNull(overlay.Field.Picker.Header, "the tag field's list of every tag has no Untagged entry (G5, G17)");
            CollectionAssert.AreEqual(new[] { "cat" }, overlay.Field.Picker.Entries.Select(entry => entry.Tag).ToArray());

            var preview = new Preview(listed.Listing, listed.Handoff, listed.Organising, listed.Deletion, listed.Renaming, listed.Editing,
                listed.ItemMenu, listed.Notices, listed.Stash.Clock, listed.PasteTarget, _ => { }, new Button());
            preview.Open(bare);
            try
            {
                await OpenFieldPicker(preview.TagField);
                Assert.IsTrue(preview.TagField.Picker.IsOpen);
                Assert.IsNull(preview.TagField.Picker.Header, "the preview's list of every tag has no Untagged entry (G5, G17)");
                CollectionAssert.AreEqual(new[] { "cat" }, preview.TagField.Picker.Entries.Select(entry => entry.Tag).ToArray());
                Assert.IsFalse(preview.TagField.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == Listing.UntaggedLabel),
                    "a picture's tags in the preview hold real tags only");
            }
            finally
            {
                await preview.LetGo();
            }
        }));
    }

    private static Button LayoutWide(ChipRow row)
    {
        var size = new Size(700, 40);
        row.Measure(size);
        Dispatcher.UIThread.RunJobs();
        foreach (var chip in row.Children.OfType<Button>())
        {
            if (double.IsNaN(chip.Width))
            {
                chip.Width = chip.Content as string == Listing.UntaggedLabel ? 70 : chip.Content is string ? 50 : 40;
            }
        }

        row.Measure(size);
        row.Arrange(new Rect(size));
        return row.Children.OfType<Button>().Last();
    }

    private static async Task OpenFieldPicker(TagField field)
    {
        var button = field.GetVisualDescendants().OfType<Button>().Single(candidate => AutomationProperties.GetName(candidate) == "Every tag");
        if (!button.IsVisible)
        {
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
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                button.PropertyChanged -= Changed;
            }
        }

        Click(button);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void RaiseDrop(Control target)
    {
        using var data = new DataTransfer();
        var enter = new DragEventArgs(DragDrop.DragEnterEvent, data, target, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
        target.RaiseEvent(enter);
        var drop = new DragEventArgs(DragDrop.DropEvent, data, target, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
        target.RaiseEvent(drop);
    }
}
