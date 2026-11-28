using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;

namespace ImageStash.Tests.Window;

/// <summary>
/// The chip row's faces (G4, G5, G7, F10): Recent, Hot, Favorites and All as compact icon chips called by G4's names, the
/// chip that lists every tag as a tag glyph and a chevron, and tag chips whose padding is the one the row counts by. How
/// many chips show in a laid-out width only a shown window measures: the desktop's chip row checks.
/// </summary>
[TestClass]
public sealed class ChipRowTests
{
    private const string Icons = "Segoe Fluent Icons";

    [TestMethod]
    public void TheScopeChipsAreIconsCalledRecentHotFavoritesAndAllToAScreenReaderAndInTheirTooltips()
    {
        ControlThread.Run(() =>
        {
            var row = Row(new Listing(_ => { }));
            var expected = new (string Name, string? Glyph, string Hint)[]
            {
                ("Recent", "", "Ctrl+1"),
                ("Hot", null, "Ctrl+2"),
                ("Favorites", FavoriteStar.Outlined, "Ctrl+3"),
                ("All", "", "Ctrl+4"),
            };
            Assert.HasCount(5, row.Children.OfType<Button>(), "the four scopes and the chip listing every tag, with no tag yet");
            var scopes = row.Children.OfType<Button>().Take(4).ToList();
            foreach (var ((name, glyph, hint), chip) in expected.Zip(scopes))
            {
                Assert.AreEqual(name, AutomationProperties.GetName(chip), "the name G4 gives it, which a screen reader reads");
                Assert.AreEqual($"{name} ({hint})", ToolTip.GetTip(chip), "the name and key in its tooltip");
                if (glyph is null)
                {
                    var flame = chip.Content as HotFlame;
                    Assert.IsNotNull(flame, $"{name}: drawn flame mark, not words");
                    Assert.AreEqual(new Size(16, 16), new Size(flame.Width, flame.Height), $"{name}: 16 × 16 like the 16-px scope glyphs");
                }
                else
                {
                    var face = chip.Content as TextBlock;
                    Assert.IsNotNull(face, $"{name}: a glyph, not words");
                    Assert.AreEqual(glyph, face.Text, $"{name}: its glyph (a clock, the favorite star, a grid)");
                    Assert.AreEqual(Icons, face.FontFamily.Name, $"{name}: in the look's icon font (F10)");
                }
            }
        });
    }

    [TestMethod]
    public void EveryChipIs32TallAndTakesNoFocusAndTheScopeChipsAre36Wide()
    {
        ControlThread.Run(() =>
        {
            var row = Row(new Listing(_ => { }));
            foreach (var chip in row.Children.OfType<Button>())
            {
                Assert.AreEqual(32, chip.Height, "a comfortable target (G7)");
                Assert.IsFalse(chip.Focusable, "Tab goes from the box to the grid (G7)");
            }

            CollectionAssert.AreEqual(new[] { 36.0, 36.0, 36.0, 36.0 }, row.Children.OfType<Button>().Take(4).Select(chip => chip.Width).ToList(), "compact, so the row leaves room for tags");
        });
    }

    [TestMethod]
    public void LookingInTheWholeStashAScopeChipsClickClearsTheSearchAndShowsItsScopeWhichIsThenTheLitChip()
    {
        ControlThread.Run(() =>
        {
            var listing = new Listing(_ => { }, () => SearchLooksIn.WholeStash);
            var row = Row(listing);
            var chips = row.Children.OfType<Button>().Take(4).ToList();
            foreach (var (name, scope) in new[] { ("Favorites", Scope.Favorites), ("All", Scope.All), ("Hot", Scope.Hot), ("Recent", Scope.Recent) })
            {
                _ = listing.SetQuery("cat food");
                CollectionAssert.AreEqual(new[] { false, false, false, true }, Lit(chips), "while a query is typed, the All chip is lit (G5)");

                chips.Single(chip => AutomationProperties.GetName(chip) == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.AreEqual(("", scope), (listing.Query, listing.Scope), $"{name}: the search cleared and that scope shown (G4)");
                CollectionAssert.AreEqual(chips.Select(chip => AutomationProperties.GetName(chip) == name).ToList(), Lit(chips), $"{name} alone is lit");
            }
        });
    }

    [TestMethod]
    public void AScopeChipsClickWhileASearchHasWordsKeepsTheWordsAndLightsThatScopeAndAgainClearsTheSearch()
    {
        ControlThread.Run(() =>
        {
            var listing = new Listing(_ => { });
            var row = Row(listing);
            var chips = row.Children.OfType<Button>().Take(4).ToList();
            var queryChanges = 0;
            listing.QueryChangedByWindow += () => queryChanges++;
            _ = listing.SetQuery("cat food");
            CollectionAssert.AreEqual(new[] { true, false, false, false }, Lit(chips), "Recent, the scope chosen, stays lit while a query is typed (G5)");
            foreach (var (name, scope) in new[] { ("Favorites", Scope.Favorites), ("All", Scope.All), ("Hot", Scope.Hot), ("Recent", Scope.Recent) })
            {
                var chip = chips.Single(chip => AutomationProperties.GetName(chip) == name);
                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.AreEqual(("cat food", scope, 0), (listing.Query, listing.Scope, queryChanges), $"{name}: the words kept, the box not told to change (G4)");
                CollectionAssert.AreEqual(chips.Select(each => each == chip).ToList(), Lit(chips), $"{name} alone is lit");
            }

            chips.Single(chip => AutomationProperties.GetName(chip) == "Recent").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.AreEqual(("", Scope.Recent, 1), (listing.Query, listing.Scope, queryChanges), "the scope already lit clears the search (G4)");
            CollectionAssert.AreEqual(new[] { true, false, false, false }, Lit(chips));
        });
    }

    [TestMethod]
    public void ALitScopeChipsGlyphTakesTheChipsWordsColourSoItTurnsWithTheLitGround()
    {
        ControlThread.Run(() =>
        {
            var row = Row(new Listing(_ => { }));
            foreach (var chip in row.Children.OfType<Button>().Take(4).Append(row.Children.OfType<Button>().Last()))
            {
                if (chip.Content is HotFlame flame)
                {
                    Assert.IsFalse(flame.IsSet(Avalonia.Controls.Documents.TextElement.ForegroundProperty), $"{AutomationProperties.GetName(chip)}: no colour of its own");
                    var sample = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.White);
                    Avalonia.Controls.Documents.TextElement.SetForeground(chip, sample);
                    Assert.AreSame(sample, Avalonia.Controls.Documents.TextElement.GetForeground(flame), $"{AutomationProperties.GetName(chip)}: flame inherits the chip's foreground");
                    chip.ClearValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty);
                }

                foreach (var glyph in Glyphs(chip))
                {
                    // A colour of its own would stay put while the look dresses the lit chip's words (F10, light and dark).
                    Assert.IsFalse(glyph.IsSet(TextBlock.ForegroundProperty), $"{AutomationProperties.GetName(chip)}: no colour of its own");
                }
            }
        });
    }

    [TestMethod]
    public void TheChipListingEveryTagShowsATagGlyphAndAChevronAndIsCalledEveryTag()
    {
        ControlThread.Run(() =>
        {
            var everyTag = Row(new Listing(_ => { })).Children.OfType<Button>().Last();
            Assert.AreEqual("Every tag", AutomationProperties.GetName(everyTag));
            Assert.AreEqual("Every tag", ToolTip.GetTip(everyTag));
            Assert.IsNotInstanceOfType<string>(everyTag.Content, "no longer the words …");
            var glyphs = Glyphs(everyTag);
            CollectionAssert.AreEqual(new[] { "", "" }, glyphs.Select(glyph => glyph.Text).ToList(), "a tag, then a chevron: it opens the tags");
            Assert.IsTrue(glyphs.All(glyph => glyph.FontFamily.Name == Icons), "in the look's icon font (F10)");
        });
    }

    [TestMethod]
    public async Task ATagChipsPaddingIsTheOneTheRowCountsItsNarrowestChipBy()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("cat picture");
        listed.Stash.Tag(item.Id, "cat");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsNotEmpty(listed.Listing.Chips, "the listing holds the tag");

        ControlThread.Run(() =>
        {
            var row = Row(listed.Listing, listed.Organising);
            var tagChip = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");
            Assert.AreEqual(10, tagChip.Padding.Left, "tighter than the 14 it had, so the row holds more tags");
            Assert.AreEqual(tagChip.Padding.Left, tagChip.Padding.Right);
            Assert.AreEqual(ChipRow.NarrowestChip, tagChip.Padding.Left + tagChip.Padding.Right,
                "the row measures a tag chip and counts how many to make by the padding the chip is built with");
        });
    }

    [TestMethod]
    public async Task TheFirstOverflowDoesNotChangeWhichTagPlacesFit()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("a picture with three tags");
        await listed.Organising.AddTag([item], "one two");
        await listed.Listing.ShowScope(Scope.All);
        var before = Places(listed.Listing, overflow: false);
        // Use a separate view of the same store to measure the new layout on the control thread.
        var after = new Listing(listed.Failures.Add);
        await after.StashOpened(listed.Stash.Store!);
        await after.ShowScope(Scope.All);
        await listed.Stash.Store!.AddTag([item], "z");
        await after.Refresh();
        CollectionAssert.AreEqual(before, Places(after, overflow: true));

        static Rect[] Places(Listing listing, bool overflow)
        {
            Rect[] places = [];
            ControlThread.Run(() =>
            {
                var row = Row(listing);
                var size = new Size(336, 40);
                // Supply measured chip widths because the portable test thread has no theme or font manager.
                row.Measure(size);
                Dispatcher.UIThread.RunJobs();
                var tags = row.Children.OfType<Button>().Where(chip => chip.Content is string).ToArray();
                foreach (var chip in tags)
                {
                    chip.Width = (string)chip.Content! == "#z" ? 36 : 50;
                }

                var picker = row.Children.OfType<Button>().Last();
                picker.Width = 40;
                row.Measure(size);
                row.Arrange(new Rect(size));
                Assert.AreEqual(overflow, picker.IsHitTestVisible);
                CollectionAssert.AreEqual(new[] { "#one", "#two" }, tags.Where(chip => chip.IsHitTestVisible).Select(chip => (string)chip.Content!).ToArray());
                places = tags.Take(2).Select(chip => chip.Bounds).ToArray();
            });
            return places;
        }
    }

    [TestMethod]
    public async Task ADropOnAChipWhoseLastCarrierIsGoneCannotCreateTheTag()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var carrier = await listed.Stash.Import("only carrier");
        var dropped = await listed.Stash.Import("dropped");
        Assert.IsTrue((await store.AddTag([carrier], "reaction")).Single().Succeeded);
        await listed.Listing.ShowScope(Scope.All);
        // Keep the control's read at the drop boundary while Organising refreshes its listing on completion.
        var shown = new Listing(listed.Failures.Add);
        await shown.StashOpened(store);
        await shown.ShowScope(Scope.All);
        // The other tagging action has committed, with its listing refresh still to come.
        Assert.IsTrue((await store.RemoveTag([carrier], "reaction")).Single().Succeeded);
        var drag = new OwnDrag([dropped]);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (!listed.Organising.Changing)
            {
                finished.TrySetResult();
            }
        }

        listed.Organising.Changed += OnChanged;
        try
        {
            ControlThread.Run(() =>
            {
                var row = new ChipRow(shown, listed.Organising, () => drag);
                DropOn(row, "#reaction");
            });
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listed.Organising.Changed -= OnChanged;
        }

        Assert.IsTrue(drag.TakenByChip, "the internal drop is consumed and records no outside use");
        Assert.IsEmpty((await store.TagCounts()).Value!, "the stale chip cannot recreate the tag");
        Assert.AreEqual("Can't add a tag (dropped): no item carries #reaction any more.", listed.Notices.Shown.Single().Text);
        Assert.IsEmpty(listed.Listing.LitTags);
        Assert.AreEqual(new TagCount("reaction", 0), listed.Listing.Chips.Single(), "its place remains inactive");
        Assert.IsTrue((await listed.Organising.AddTag([dropped], "reaction")).Succeeded);
        Assert.AreEqual("reaction", (await store.Item(dropped.Id)).Value!.Tags.Single(), "deliberately entering the tag can create it");
        ControlThread.Run(() =>
        {
            var row = Row(listed.Listing, listed.Organising);
            var chip = row.Children.OfType<Button>().Single(button => button.Content as string == "#reaction");
            Assert.IsTrue(chip.IsEnabled, "the revived tag can be used again");
        });
    }

    [TestMethod]
    public async Task ALiveChipCanStartAWholeStashSearchFromAnEmptyScope()
    {
        using var listed = await ListedStash.Open();
        var tagged = await listed.Stash.Import("a picture");
        await listed.Organising.AddTag([tagged], "reaction");
        await listed.Listing.ShowScope(Scope.Favorites);
        Assert.IsEmpty(listed.Listing.Items);
        ControlThread.Run(() =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            var chip = row.Children.OfType<Button>().Single(button => button.Content as string == "#reaction");
            Assert.IsTrue(chip.IsEnabled);
            Click(chip, listed.Listing);
        });
        Assert.AreEqual("reaction", listed.Listing.Query);
        Assert.AreEqual(tagged.Id, listed.Listing.Items.Single().Id);
    }

    [TestMethod]
    public async Task EveryTagFitsAtTheRightEdgeWhenTheSearchLeavesAnExistingTagOutOfAWideRow()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.Import("one");
        var dog = await listed.Stash.Import("two");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.SetQuery("cat");

        ControlThread.Run(() =>
        {
            var row = Row(listed.Listing, listed.Organising);
            var size = new Size(700, 40);
            var catChip = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");
            catChip.Width = 50;
            var picker = row.Children.OfType<Button>().Last();
            picker.Width = 40;
            row.Measure(size);
            row.Arrange(new Rect(size));
            Assert.IsTrue(catChip.IsHitTestVisible);
            Assert.IsTrue(picker.IsHitTestVisible, "dog would fit here, but selecting it requires Every tag");
            Assert.AreEqual(size.Width, picker.Bounds.Right);
        });
    }

    [TestMethod]
    public async Task ATileDroppedOnHotChangesNothing()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var picture = await listed.Stash.Import("picture");
        var shown = new Listing(listed.Failures.Add);
        await shown.StashOpened(store);
        var drag = new OwnDrag([picture]);

        ControlThread.Run(() =>
        {
            var row = new ChipRow(shown, listed.Organising, () => drag);
            row.Measure(new Size(400, 40));
            Dispatcher.UIThread.RunJobs();
            DropOn(row, "Hot");
        });

        Assert.IsFalse(drag.TakenByChip, "Hot takes no drop: the drag is left to the window, as over the grid");
        Assert.IsFalse((await store.Item(picture.Id)).Value!.Favorite, "the tile is not made a favorite");
    }

    [TestMethod]
    public async Task AChipUnavailableForFilteringStillTakesATileDrop()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var bare = await listed.Stash.Import("bare");
        var dog = await listed.Stash.Import("two");
        await store.AddTag([dog], "dog");
        var shown = new Listing(listed.Failures.Add);
        await shown.StashOpened(store);
        await shown.SetUntaggedOnly(true);

        var drag = new OwnDrag([bare]);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Organising.Changed += () =>
        {
            if (!listed.Organising.Changing)
            {
                finished.TrySetResult();
            }
        };
        ControlThread.Run(() =>
        {
            var row = new ChipRow(shown, listed.Organising, () => drag);
            row.Measure(new Size(400, 40));
            Dispatcher.UIThread.RunJobs();
            var chip = row.Children.OfType<Button>().Single(button => button.Content as string == "#dog");
            Assert.IsLessThan(1d, chip.Opacity, "unlit tag chips are dimmed while Untagged is on (G5)");
            Assert.AreEqual(DragDropEffects.Copy, DropOn(row, "#dog"));
        });

        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(drag.TakenByChip);
        Assert.IsTrue(shown.UntaggedOnly);
        CollectionAssert.AreEqual(new[] { "dog" }, (await store.Item(bare.Id)).Value!.Tags.ToArray());
        var undo = listed.Notices.Shown.Single(listed.Notices.OffersUndo);
        Assert.AreEqual("Tagged 1 item #dog", undo.Text);
        await listed.Notices.Undo(undo);
        Assert.IsEmpty((await store.Item(bare.Id)).Value!.Tags);
    }

    [TestMethod]
    [DataRow("#reaction", 1, false, "Tagged 1 item #reaction")]
    [DataRow("#reaction", 1, true, "1 item already tagged #reaction")]
    [DataRow("#reaction", 2, true, "Tagged 1 item #reaction")]
    [DataRow("Favorites", 1, false, "Added 1 item to Favorites")]
    [DataRow("Favorites", 1, true, "1 item already in Favorites")]
    [DataRow("Favorites", 2, true, "Added 1 item to Favorites")]
    public async Task AnInternalChipDropReportsTheActualChangeAndUndoRestoresOnlyTheDraggedFacts(
        string target, int count, bool alreadySet, string words)
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var first = await listed.Stash.Import("first");
        var second = await listed.Stash.Import("second");
        var carrier = await listed.Stash.Import("carrier");
        await store.AddTag(alreadySet ? [carrier, first] : [carrier], "reaction");
        await store.SetFavorite(alreadySet ? [carrier, first] : [carrier], true);
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(carrier.Id);
        var drag = new OwnDrag(count == 1 ? [first] : [first, second]);

        ControlThread.Run(() =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => drag);
            FinishOnDispatcher(() => listed.WaitForOrganising(() => Assert.AreEqual(DragDropEffects.Copy, DropOn(row, target))));
        });

        Assert.IsTrue(drag.TakenByChip);
        bool HasFact(StashItem item) => target == "Favorites" ? item.Favorite : item.Tags.Contains("reaction");
        Assert.IsTrue((await listed.Stash.All()).Where(item => count == 2 || item.Id != second.Id).All(HasFact));
        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var notice = listed.Notices.Shown.Single();
            Assert.IsTrue(listed.Notices.OffersUndo(notice));
            Assert.AreEqual(words, notice.Text);
            if (count == 1 && alreadySet)
            {
                var later = target == "Favorites"
                    ? await listed.Organising.SetFavorite([first], false)
                    : await listed.Organising.RemoveTag([first], "reaction");
                Assert.IsTrue(later.Succeeded);
            }

            await listed.Notices.Undo(notice);
            await listed.Reopen();
        }));
        CollectionAssert.AreEquivalent(alreadySet && count > 1 ? new[] { carrier.Id, first.Id } : new[] { carrier.Id },
            (await listed.Stash.All()).Where(HasFact).Select(item => item.Id).ToArray());
        Assert.AreEqual(0L, listed.Uses());
    }

    [TestMethod]
    public async Task ClickingATagChipMovesItToTheFrontAndClickingItOffRestoresTheUnfilteredRow()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var cat = await listed.Stash.Import("picture one");
        var dog = await listed.Stash.Import("picture two");
        await store.AddTag([cat], "cat");
        await store.AddTag([dog], "dog");
        await listed.Listing.ShowScope(Scope.All);
        var changes = listed.Listing.PersonsChanges;
        ControlThread.Run(() =>
        {
            var row = Row(listed.Listing, listed.Organising);
            var box = WindowLayout.SearchBox();
            SearchBoxQuery.Wire(box, listed.Listing, new SummonSelection());
            row.Measure(new Size(400, 40));
            Dispatcher.UIThread.RunJobs();
            var dogChip = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#dog");

            Click(dogChip, listed.Listing);
            Assert.AreEqual("dog", listed.Listing.Query);
            Assert.AreEqual("dog", box.Text);
            Assert.AreEqual(3, box.CaretIndex);
            Assert.AreEqual("", box.SelectedText ?? "");
            Assert.AreEqual(changes + 1, listed.Listing.PersonsChanges);
            Assert.AreEqual(dog.Id, listed.Listing.Items.Single().Id);
            CollectionAssert.AreEqual(new[] { "#dog" }, row.Children.OfType<Button>().Select(chip => chip.Content).OfType<string>().ToArray(),
                "dog moves to the front lit and non-narrowing cat leaves the row (G5)");

            var litDog = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#dog");
            Click(litDog, listed.Listing);
            Assert.AreEqual("", listed.Listing.Query);
            Assert.AreEqual("", box.Text ?? "");
            Assert.HasCount(2, listed.Listing.Items);
            Assert.AreEqual(changes + 2, listed.Listing.PersonsChanges);
            CollectionAssert.AreEqual(new[] { "#cat", "#dog" }, row.Children.OfType<Button>().Select(chip => chip.Content).OfType<string>().ToArray(),
                "clicking the last lit chip off restores the unfiltered row (G5)");

            Type(box, listed.Listing, "ca");
            Assert.AreEqual("ca", listed.Listing.Query);
            Assert.AreEqual(cat.Id, listed.Listing.Items.Single().Id);
            CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.Chips.Select(chip => chip.Tag).ToArray());
            Assert.AreEqual(changes + 3, listed.Listing.PersonsChanges);
        });
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("ca")]
    public async Task NewTagsJoinTheEndOfTheUnfilteredRowOnceTheLastFilterIsClickedOff(string typed)
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("picture");
        var other = await listed.Stash.Import("other");
        await listed.Organising.AddTag([item], "cat");
        await listed.Organising.AddTag([other], "owl");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() =>
        {
            var row = Row(listed.Listing, listed.Organising);
            var box = WindowLayout.SearchBox();
            SearchBoxQuery.Wire(box, listed.Listing, new SummonSelection());
            Type(box, listed.Listing, typed);
            row.Measure(new Size(700, 40));
            Dispatcher.UIThread.RunJobs();
            var unfiltered = new[] { "#cat", "#owl" };
            CollectionAssert.AreEqual(typed.Length == 0 ? unfiltered : new[] { "#cat" }, TagFaces());
            var cat = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");

            Click(cat, listed.Listing);
            Assert.AreEqual("cat", box.Text);
            CollectionAssert.AreEqual(new[] { "#cat" }, TagFaces(), "the clicked filter shows only lit cat");
            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.AddTag([item], "dog")).Succeeded));
            CollectionAssert.AreEqual(new[] { "#cat" }, TagFaces(), "a new tag waits while the search row holds steady");

            var litCat = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");
            Click(litCat, listed.Listing);
            Assert.AreEqual("", box.Text ?? "");
            CollectionAssert.AreEqual(new[] { "#cat", "#owl", "#dog" }, TagFaces(), "removing the last filter returns to the unfiltered row with the new tag at the end");
            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.AddTag([item], "ant")).Succeeded));
            var expanded = new[] { "#cat", "#owl", "#dog", "#ant" };
            CollectionAssert.AreEqual(expanded, TagFaces(), "new tags join in the order discovered");

            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.RemoveTag([item], "dog")).Succeeded));
            CollectionAssert.AreEqual(expanded, TagFaces(), "a tag that joined keeps its place when it dies");
            Assert.IsFalse(row.Children.OfType<Button>().Single(chip => chip.Content as string == "#dog").IsEnabled);

            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.RemoveTag([other], "owl")).Succeeded));
            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.AddTag([other], "Owl")).Succeeded));
            CollectionAssert.AreEqual(new[] { "#cat", "#Owl", "#dog", "#ant" }, TagFaces(), "the recreated tag shows its live spelling in its unfiltered place");

            string[] TagFaces() => row.Children.OfType<Button>().Select(chip => chip.Content).OfType<string>().ToArray();
        });
    }

    [TestMethod]
    public async Task ANewTagShowsInTheUnfilteredRowBeforeTheScopeReadAndNarrowsWhenClickedBackOn()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("picture");
        var plainCat = await listed.Stash.Import("cat only");
        await listed.Organising.AddTag([item, plainCat], "cat");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() =>
        {
            var box = WindowLayout.SearchBox();
            SearchBoxQuery.Wire(box, listed.Listing, new SummonSelection());
            Type(box, listed.Listing, "ca");
            var row = Row(listed.Listing, listed.Organising);
            row.Measure(new Size(700, 40));
            Dispatcher.UIThread.RunJobs();
            var cat = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");
            Click(cat, listed.Listing);
            FinishOnDispatcher(async () => Assert.IsTrue((await listed.Organising.AddTag([item], "dog")).Succeeded));

            FinishOnDispatcher(() =>
            {
                using (listed.Stash.HoldStore())
                {
                    var litCat = row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat");
                    litCat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual("", box.Text ?? "");
                    Assert.IsFalse(listed.Listing.Settled);
                    Assert.IsTrue(row.Children.OfType<Button>().Any(chip => chip.Content as string == "#dog"), "the new tag is visible in the unfiltered row while the scope read is pending");
                    row.Children.OfType<Button>().Single(chip => chip.Content as string == "#cat").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual("cat", box.Text);
                }

                return listed.Listing.Settle();
            });
            CollectionAssert.AreEqual(new[] { "#cat", "#dog" },
                row.Children.OfType<Button>().Select(chip => chip.Content).OfType<string>().ToArray(),
                "cat lit at the front, followed by dog narrowing one of the two matches (G5)");
        });
    }

    private static void Click(Button chip, Listing listing) =>
        FinishOnDispatcher(() =>
        {
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return listing.Settle();
        });

    private static void Type(TextBox box, Listing listing, string text) =>
        FinishOnDispatcher(() =>
        {
            box.Text = text;
            return listing.Settle();
        });

    private static DragDropEffects DropOn(ChipRow row, string tag)
    {
        var chip = row.Children.OfType<Button>().Single(button =>
            button.Content as string == tag || AutomationProperties.GetName(button) == tag);
        using var data = new DataTransfer();
        var drop = new DragEventArgs(DragDrop.DropEvent, data, chip, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
        chip.RaiseEvent(drop);
        return drop.DragEffects;
    }

    private static ChipRow Row(Listing listing, Organising? organising = null) =>
        new(listing, organising ?? new Organising(listing, new Notices(TimeProvider.System)), () => null);

    private static List<bool> Lit(IEnumerable<Button> chips) => chips.Select(chip => chip.Classes.Contains("accent")).ToList();

    private static List<TextBlock> Glyphs(Button chip) => chip.Content switch
    {
        TextBlock glyph => [glyph],
        Panel panel => panel.Children.OfType<TextBlock>().ToList(),
        _ => [],
    };
}
