using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ImageStash.Look;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;
using static ImageStash.Tests.Support.TagMenuControls;

namespace ImageStash.Tests.Window;

/// <summary>
/// The pinned section in <see cref="ChipRow"/> (G4, G5, G7, G17, F10): section visibility and divider, Untagged and
/// truncation order, Every tag visibility, grey live pinned chips vs dead pinned places, Tab focus, and the full stage
/// walk across pin, reopen, rename, Undo, grey drop, and unpin from Every tag.
/// </summary>
[TestClass]
public sealed class ChipRowPinnedTests
{
    [TestMethod]
    public async Task PinnedSectionAppearsOnlyWhileAPinnedPlaceExistsAndRemovesItsDividerOnLastUnpinOrDeadPlaceReset()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            LayoutWide(row);

            Assert.HasCount(1, row.Children.OfType<Border>(), "with nothing pinned, only the scope divider exists");
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#cat", "#dog" }, ShownNames(row));

            var pin = MenuCommand(Chip(row, "dog"), "Pin tag");
            await listed.WaitForOrganising(() => Click(pin));
            LayoutWide(row);

            Assert.HasCount(2, row.Children.OfType<Border>(), "one pinned tag adds its section divider");
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#dog", "#cat" }, ShownNames(row));
            Assert.HasCount(1, row.Children.OfType<Button>().Where(b => AutomationProperties.GetName(b) == "#dog"), "no tag appears twice");
            AssertDividerBetween(row, "#dog", "#cat");

            // Removing the pinned tag from all items leaves a dead pinned place until order reset clears it.
            var remove = MenuCommand(Chip(row, "dog"), "Remove from all 1 item");
            await listed.WaitForOrganising(() => Click(remove));
            LayoutWide(row);
            Assert.HasCount(2, row.Children.OfType<Border>(), "dead pinned place keeps the section and divider until order reset");
            Assert.IsFalse(Chip(row, "dog").IsEnabled);

            // Summoning resets chip order and drops the dead place together with the section and divider.
            await listed.Listing.ShowScope(Scope.All);
            LayoutWide(row);
            Assert.HasCount(1, row.Children.OfType<Border>(), "clearing the last dead pinned place removes the section and its divider");
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#cat", "Every tag" }, ShownNames(row),
                "dog is now untagged while cat is tagged, so Every tag shows (G4)");

            // Giving #dog back revives its dormant pin into the pinned section with its divider; Unpin tag removes both.
            await listed.Organising.AddTag([dog], "dog");
            await listed.Listing.ShowScope(Scope.All);
            LayoutWide(row);
            Assert.HasCount(2, row.Children.OfType<Border>(), "revived pin restores the pinned section and divider");
            AssertDividerBetween(row, "#dog", "#cat");

            var unpinDog = MenuCommand(Chip(row, "dog"), "Unpin tag");
            await listed.WaitForOrganising(() => Click(unpinDog));
            LayoutWide(row);
            Assert.HasCount(1, row.Children.OfType<Border>(), "after unpinning the last pinned tag, the section divider is gone");
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#cat", "#dog" }, ShownNames(row));
        }));
    }

    [TestMethod]
    public async Task UntaggedStandsBeforePinnedChipsAndPinnedChipsBeforeOtherChipsWithNoLaterChipShowingWhenAnEarlierOneDoesNotFit()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("tagged");
        await listed.Stash.Import("bare");
        listed.Stash.Tag(item.Id, "p1");
        listed.Stash.Tag(item.Id, "p2");
        listed.Stash.Tag(item.Id, "other");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "p1")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "p2")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            await listed.Listing.SetUntaggedOnly(true);
            LayoutWide(row);

            CollectionAssert.AreEqual(
                new[] { "Hot", "Recent", "Favorites", "All", Listing.UntaggedLabel, "#p1", "#p2", "#other", "Every tag" },
                ShownNames(row), "scopes, Untagged, pinned chips, other chips, Every tag (G4, G5)");

            var untagged = row.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == Listing.UntaggedLabel);
            var p1 = Chip(row, "p1");
            var p2 = Chip(row, "p2");
            var other = Chip(row, "other");
            var everyTag = EveryTag(row);
            var pinnedDivider = row.Children.OfType<Border>().Last();
            untagged.Width = 70;
            p1.Width = 50;
            p2.Width = 50;
            other.Width = 30;
            everyTag.Width = 40;

            // Narrow so Untagged + #p1 fit, #p2 does not, even though #other (30) is narrower than #p2 (50).
            // 4 scopes (4*36 + 3*6 = 162) + sep (6+5) + untagged (6+70) + p1 (6+50) + gap+everyTag (6+40) = 351.
            var fitP1Only = new Size(351, 40);
            row.Measure(fitP1Only);
            row.Arrange(new Rect(fitP1Only));
            Assert.IsTrue(untagged.IsHitTestVisible, "Untagged still shows when pinned chips are truncated (G5)");
            Assert.IsTrue(p1.IsHitTestVisible, "first pinned chip fits before any unpinned chip");
            Assert.IsFalse(p2.IsHitTestVisible, "second pinned chip does not fit");
            Assert.IsFalse(pinnedDivider.IsHitTestVisible, "pinned divider hides when no unpinned chip fits after it");
            Assert.IsFalse(other.IsHitTestVisible, "no later chip shows where an earlier pinned chip is missing (G4)");
            Assert.IsTrue(everyTag.IsHitTestVisible, "Every tag stays at the right edge");

            // Narrow further so both pinned chips fit and the divider fits, but #other does not: divider must not dangle.
            // 351 + p2 (6+50) + divider (6+5) = 418 (still short of #other 6+30).
            var fitBothPinsNoOther = new Size(425, 40);
            row.Measure(fitBothPinsNoOther);
            row.Arrange(new Rect(fitBothPinsNoOther));
            Assert.IsTrue(p1.IsHitTestVisible && p2.IsHitTestVisible);
            Assert.IsFalse(other.IsHitTestVisible);
            Assert.IsFalse(pinnedDivider.IsHitTestVisible, "divider does not dangle when no unpinned chip fits after it");
        }));
    }

    [TestMethod]
    public async Task EveryTagHidesWhenPinnedAndOtherTagsAllFitAndShowsWhenAPinnedChipIsClippedOrGrey()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "cat")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            var everyTag = LayoutWide(row);
            Assert.IsFalse(everyTag.IsHitTestVisible, "no search, no untagged item, pinned and other tags all fitting: Every tag hides (G4)");

            // Narrow until the pinned chip #cat itself does not fit whole.
            var catChip = Chip(row, "cat");
            catChip.Width = 80;
            everyTag.Width = 40;
            // 4 scopes (162) + sep (11) + partial #cat (6+40) + gap+everyTag (46) = 265 < needed 305.
            var narrow = new Size(265, 40);
            row.Measure(narrow);
            row.Arrange(new Rect(narrow));
            Assert.IsFalse(catChip.IsHitTestVisible, "pinned chip is clipped");
            Assert.IsTrue(everyTag.IsHitTestVisible, "Every tag shows when a pinned chip does not fit whole (G4)");

            // Wide again, during a search none of whose matches carries #cat: #cat is in sight and grey, so Every tag shows.
            await listed.Listing.SetQuery("dog");
            everyTag = LayoutWide(row);
            Assert.IsTrue(Chip(row, "cat").IsHitTestVisible);
            Assert.IsTrue(Chip(row, "cat").Classes.Contains(LookStyles.FilterUnavailable));
            Assert.IsTrue(everyTag.IsHitTestVisible, "Every tag shows while a pinned chip in sight is grey (G4)");
        }));
    }

    [TestMethod]
    public async Task GreyPinnedChipIgnoresClickStillAcceptsTileDropAndMenuWhileDeadPinnedPlaceAcceptsNone()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "cat")).Succeeded);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            OwnDrag? activeDrag = null;
            var row = new ChipRow(listed.Listing, listed.Organising, () => activeDrag);
            await listed.Listing.SetQuery("dog");
            LayoutWide(row);

            var greyPin = Chip(row, "cat");
            Assert.IsTrue(greyPin.IsEnabled, "grey pinned chip stays enabled for drop and menu");
            Assert.IsTrue(greyPin.Classes.Contains(LookStyles.FilterUnavailable));
            Assert.IsLessThan(1, greyPin.Opacity);

            // Click changes nothing while unavailable for filtering.
            Click(greyPin);
            await listed.Listing.Settle();
            Assert.AreEqual("dog", listed.Listing.Query, "clicking a grey pinned chip changes nothing");

            // Dropping a tile onto the grey pinned chip applies the tag without recording a use.
            activeDrag = new OwnDrag([dog]);
            await listed.WaitForOrganising(() => RaiseDrop(greyPin));
            Assert.IsTrue(activeDrag.TakenByChip);
            CollectionAssert.AreEquivalent(new[] { "dog", "cat" },
                (await listed.Stash.All()).Single(i => i.Id == dog.Id).Tags.ToArray());

            // Right-click on the pinned chip offers Unpin tag and Remove from all; removing leaves a dead pinned place.
            Assert.IsTrue(RequestMenu(greyPin).Handled, "pinned chip opens its context menu");
            var headers = greyPin.ContextMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string).ToArray();
            CollectionAssert.AreEqual(new[] { "Unpin tag", "Rename tag…", "Remove from all 2 items" }, headers);
            var remove = greyPin.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Remove from all 2 items"));
            await listed.WaitForOrganising(() => Click(remove));
            LayoutWide(row);

            var deadPin = Chip(row, "cat");
            Assert.IsFalse(deadPin.IsEnabled, "dead pinned place is disabled (G4)");
            Assert.IsFalse(RequestMenu(deadPin).Handled, "dead pinned place has no menu (G4)");
            activeDrag = new OwnDrag([dog]);
            RaiseDrop(deadPin);
            Assert.IsFalse(listed.Organising.Changing, "dead pinned place ignores drops (G4)");
            CollectionAssert.AreEqual(new[] { "dog" },
                (await listed.Stash.All()).Single(i => i.Id == dog.Id).Tags.ToArray());
        }));
    }

    [TestMethod]
    public async Task PinnedChipsAndDividerTakeNoFocusSoTabFromSearchBoxReachesGrid()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "cat")).Succeeded);

        ControlThread.Run(() =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            LayoutWide(row);

            foreach (var child in row.Children)
            {
                Assert.IsFalse(child.Focusable, "no chip or divider in the row takes keyboard focus (G7)");
            }

            Assert.AreEqual(KeyAction.FocusGrid, StashKeys.Route(Key.Tab, KeyModifiers.None, KeyPlace.SearchBox),
                "Tab from search box still moves focus to the grid with a pinned section present (G7)");
        });
    }

    [TestMethod]
    public async Task StageAssembledWalkPinsReopensRenamesUndoesDropsOnGreyAndUnpinsFromEveryTag()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("cat");
        var dog = await listed.Stash.Import("dog");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);

        // 1. Pin tag from a chip's menu puts the tag in the pinned section and takes it out of the other chips.
        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null, listed.Keys, listed.Paste);
            LayoutWide(row);
            var pin = MenuCommand(Chip(row, "cat"), "Pin tag");
            await listed.WaitForOrganising(() => Click(pin));
            LayoutWide(row);

            CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.PinnedChips.Select(c => c.Tag).ToArray());
            CollectionAssert.AreEqual(new[] { "dog" }, listed.Listing.Chips.Select(c => c.Tag).ToArray());
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#cat", "#dog" }, ShownNames(row));
            AssertDividerBetween(row, "#cat", "#dog");
            Assert.IsEmpty(listed.Notices.Shown, "pinning raises no notice and offers no Undo");
        }));

        // 2. Closing the stash and opening its folder again shows it pinned still.
        using var reopened = await listed.Restart();
        await reopened.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            OwnDrag? activeDrag = null;
            var row = new ChipRow(reopened.Listing, reopened.Organising, () => activeDrag, reopened.Keys, reopened.Paste);
            LayoutWide(row);

            CollectionAssert.AreEqual(new[] { "cat" }, reopened.Listing.PinnedChips.Select(c => c.Tag).ToArray());
            CollectionAssert.AreEqual(new[] { "dog" }, reopened.Listing.Chips.Select(c => c.Tag).ToArray());
            AssertDividerBetween(row, "#cat", "#dog");

            // 3. Case correction keeps the same pinned chip in place; Rename tag… keeps it pinned under the new word and Undo under the old.
            var chip = Chip(row, "cat");
            Assert.IsTrue((await reopened.Organising.RenameTag(reopened.Listing.Store!, "cat", "CAT")).Succeeded);
            Assert.AreSame(chip, Chip(row, "CAT"), "case correction updates the pinned chip in place without rebuilding it (G5)");
            Assert.AreEqual("#CAT", AutomationProperties.GetName(chip));
            var box = OpenRename(chip);
            var presenter = new ContentPresenter { Content = chip.Content, ContentTemplate = chip.ContentTemplate };
            presenter.UpdateChild();
            Assert.AreSame(box, presenter.Child, "pinned chip presents TagRenameBox while renaming");
            box.Text = "feline";
            await reopened.WaitForOrganising(() => Press(box, Key.Enter));
            LayoutWide(row);

            CollectionAssert.AreEqual(new[] { "feline" }, reopened.Listing.PinnedChips.Select(c => c.Tag).ToArray());
            CollectionAssert.AreEqual(new[] { "dog" }, reopened.Listing.Chips.Select(c => c.Tag).ToArray());
            AssertDividerBetween(row, "#feline", "#dog");

            var renameNotice = reopened.Notices.Shown.Single(n => reopened.Notices.OffersUndo(n));
            await reopened.Notices.Undo(renameNotice);
            LayoutWide(row);
            CollectionAssert.AreEqual(new[] { "CAT" }, reopened.Listing.PinnedChips.Select(c => c.Tag).ToArray());
            AssertDividerBetween(row, "#CAT", "#dog");

            // 4. During a search none of whose matches carries it, its chip is grey, takes no click, and gives a dropped tile the tag.
            await reopened.Listing.SetQuery("dog");
            LayoutWide(row);
            var grey = Chip(row, "CAT");
            Assert.IsTrue(grey.Classes.Contains(LookStyles.FilterUnavailable));
            Assert.IsLessThan(1, grey.Opacity);
            Click(grey);
            await reopened.Listing.Settle();
            Assert.AreEqual("dog", reopened.Listing.Query);

            activeDrag = new OwnDrag([dog]);
            await reopened.WaitForOrganising(() => RaiseDrop(grey));
            Assert.IsTrue(activeDrag.TakenByChip);
            CollectionAssert.AreEquivalent(new[] { "dog", "CAT" },
                (await reopened.Stash.All()).Single(i => i.Id == dog.Id).Tags.ToArray());

            // 5. Unpin tag from the list of every tag ends the section.
            await reopened.Listing.ClearSearch();
            await reopened.Listing.ShowScope(Scope.All);
            // Make Every tag visible by ensuring it can open (or open via a narrow width).
            var catChip = Chip(row, "CAT");
            catChip.Width = 50;
            var everyTag = EveryTag(row);
            everyTag.Width = 40;
            row.Measure(new Size(220, 40));
            row.Arrange(new Rect(0, 0, 220, 40));
            Click(everyTag);
            var entry = PickerRow(row.Picker, "CAT");
            var unpin = MenuCommand(entry, "Unpin tag");
            await reopened.WaitForOrganising(() => Click(unpin));
            row.Picker.Close();
            LayoutWide(row);

            Assert.IsEmpty(reopened.Listing.PinnedChips, "section ended after Unpin tag from Every tag");
            Assert.HasCount(1, row.Children.OfType<Border>(), "section divider removed when section ends");
            CollectionAssert.AreEqual(new[] { "Hot", "Recent", "Favorites", "All", "#dog", "#CAT" }, ShownNames(row));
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

    private static string[] ShownNames(ChipRow row) =>
        row.Children.OfType<Button>().Where(b => b.IsHitTestVisible).Select(AutomationProperties.GetName).OfType<string>().ToArray();

    private static void AssertDividerBetween(ChipRow row, string leftChip, string rightChip)
    {
        var leftIndex = row.Children.IndexOf(row.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == leftChip));
        var rightIndex = row.Children.IndexOf(row.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == rightChip));
        Assert.IsLessThan(rightIndex, leftIndex, $"{leftChip} must precede {rightChip}");
        Assert.IsTrue(row.Children.Skip(leftIndex + 1).Take(rightIndex - leftIndex - 1).OfType<Border>().Any(b => b.IsHitTestVisible),
            $"a visible divider must separate {leftChip} from {rightChip}");
    }

    private static MenuItem MenuCommand(Button source, string label)
    {
        Assert.IsTrue(RequestMenu(source).Handled, "the tag has a context menu");
        return source.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
    }

    private static void RaiseDrop(Control target)
    {
        using var data = new DataTransfer();
        var enter = new DragEventArgs(DragDrop.DragEnterEvent, data, target, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
        target.RaiseEvent(enter);
        var drop = new DragEventArgs(DragDrop.DropEvent, data, target, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
        target.RaiseEvent(drop);
    }
}
