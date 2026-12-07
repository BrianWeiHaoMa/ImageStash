using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Untagged's lifecycle alongside the search (G1, G2, G4, G5, G11, G12, G13, G16, G26, G32, G36):
/// cleared everywhere the search is cleared (Esc with and without words, the no-match state's Clear, the lit scope or
/// any scope under WholeStash, the clean start after a use, and showing new items for import end, import Show, capture
/// card click, and Save as new item), kept everywhere the search is kept (another scope under ChosenScopeFirst, flyout
/// hide/summon with no use, emptying the box by editing its text, replacing the stash, and an import whose person moved
/// on), re-listed at once when Settings changes Search looks in, and giving no tag and naming none on an import.
/// </summary>
[TestClass]
public sealed class ListingUntaggedSearchLifecycleTests
{
    [TestMethod]
    public async Task EscTurnsUntaggedOffBeforeHidingAndClearsWordsAndUntaggedInOnePress()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bare = await stash.Import("bare");
        var tagged = await stash.Import("tagged");
        stash.Tag(tagged.Id, "reaction");
        await listed.Listing.ShowScope(Scope.All);

        var queryChanged = 0;
        listed.Listing.QueryChangedByWindow += () => queryChanged++;

        // Untagged on, empty box, flyout: first Esc turns Untagged off and keeps the flyout open; second Esc hides it.
        await listed.Listing.SetUntaggedOnly(true);
        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed));
        var hid = false;
        var changesBefore = listed.Listing.PersonsChanges;
        var (first, firstWork) = Summon.RunEscape(listed.Listing, pinned: false, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await firstWork;

        Assert.AreEqual(EscapeAction.ClearSearch, first, "Esc clears Untagged before hiding the flyout (G2, G5)");
        Assert.IsFalse(hid, "flyout stays open on the clearing Esc");
        Assert.IsFalse(listed.Listing.UntaggedOnly);
        Assert.AreEqual(changesBefore + 1, listed.Listing.PersonsChanges, "Esc's clear counts as the person's change");
        Assert.IsGreaterThan(0, queryChanged);
        CollectionAssert.AreEquivalent(new[] { bare.Id, tagged.Id }, Ids(listed), "scope shows again");

        var (second, secondWork) = Summon.RunEscape(listed.Listing, pinned: false, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await secondWork;
        Assert.AreEqual(EscapeAction.Hide, second);
        Assert.IsTrue(hid, "second Esc hides the flyout");

        // Untagged on, empty box, pinned: first Esc turns Untagged off; second Esc does nothing.
        await listed.Listing.SetUntaggedOnly(true);
        hid = false;
        var (pinnedFirst, pinnedFirstWork) = Summon.RunEscape(listed.Listing, pinned: true, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await pinnedFirstWork;
        Assert.AreEqual(EscapeAction.ClearSearch, pinnedFirst);
        Assert.IsFalse(listed.Listing.UntaggedOnly);
        Assert.IsFalse(hid);

        var (pinnedSecond, pinnedSecondWork) = Summon.RunEscape(listed.Listing, pinned: true, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await pinnedSecondWork;
        Assert.AreEqual(EscapeAction.Nothing, pinnedSecond, "pinned goes no further (G2)");
        Assert.IsFalse(hid);

        // Untagged on with words typed: one Esc clears both words and Untagged.
        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("bare");
        var (bothAction, bothWork) = Summon.RunEscape(listed.Listing, pinned: false, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await bothWork;
        Assert.AreEqual(EscapeAction.ClearSearch, bothAction);
        Assert.IsFalse(listed.Listing.UntaggedOnly);
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEquivalent(new[] { bare.Id, tagged.Id }, Ids(listed));

        // Preview open still closes preview first, leaving Untagged on until the next Esc (G2).
        await listed.Listing.SetUntaggedOnly(true);
        var previewClosed = false;
        var (previewAction, previewWork) = Summon.RunEscape(listed.Listing, pinned: false, previewOpen: true, pickerOpen: false,
            () => { }, () => previewClosed = true, () => hid = true);
        await previewWork;
        Assert.AreEqual(EscapeAction.ClosePreview, previewAction);
        Assert.IsTrue(previewClosed);
        Assert.IsTrue(listed.Listing.UntaggedOnly);

        // A box holding only a space is still cleared by Esc.
        await listed.Listing.SetUntaggedOnly(false);
        await listed.Listing.SetQuery(" ");
        var (spaceAction, spaceWork) = Summon.RunEscape(listed.Listing, pinned: true, previewOpen: false, pickerOpen: false,
            () => { }, () => { }, () => hid = true);
        await spaceWork;
        Assert.AreEqual(EscapeAction.ClearSearch, spaceAction);
        Assert.AreEqual("", listed.Listing.Query);
    }

    [TestMethod]
    public async Task NoMatchClearButtonTurnsUntaggedOffWithAndWithoutWords()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var tagged = await stash.Import("tagged");
        stash.Tag(tagged.Id, "reaction");
        await listed.Listing.ShowScope(Scope.All);

        WindowStatus? status = null;
        ControlThread.Run(() => status = new WindowStatus(listed.Listing, listed.Notices, listed.Settings, listed.FooterHints,
            new ScrollViewer(), () => false, clearSearch: null, listed.WaysIn, () => false));

        // Untagged on, no words, all items tagged -> no-match state.
        await listed.Listing.SetUntaggedOnly(true);
        Assert.IsTrue(listed.Listing.NoMatch);
        ControlThread.Run(() =>
        {
            status!.ShowListing();
            ClickClearButton(status);
        });
        await listed.Listing.Settle();

        Assert.IsFalse(listed.Listing.UntaggedOnly, "Clear search turns Untagged off when the box is empty (G5)");
        Assert.IsFalse(listed.Listing.NoMatch);
        CollectionAssert.AreEqual(new[] { tagged.Id }, Ids(listed));

        // Untagged on, non-matching word -> Clear search clears both words and Untagged.
        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("nope");
        Assert.IsTrue(listed.Listing.NoMatch);
        ControlThread.Run(() =>
        {
            status!.ShowListing();
            ClickClearButton(status);
        });
        await listed.Listing.Settle();

        Assert.IsFalse(listed.Listing.UntaggedOnly);
        Assert.AreEqual("", listed.Listing.Query);
        Assert.IsFalse(listed.Listing.NoMatch);
        CollectionAssert.AreEqual(new[] { tagged.Id }, Ids(listed));
    }

    [TestMethod]
    public async Task EmptyingTheSearchBoxByEditingKeepsUntaggedOn()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bareCat = await stash.Import("bare cat");
        var bareDog = await stash.Import("bare dog");
        var taggedCat = await stash.Import("tagged cat");
        stash.Tag(taggedCat.Id, "meme");
        await listed.Listing.ShowScope(Scope.All);

        TextBox? box = null;
        ControlThread.Run(() =>
        {
            box = new TextBox();
            SearchBoxQuery.Wire(box, listed.Listing, new SummonSelection());
        });

        await listed.Listing.SetUntaggedOnly(true);
        ControlThread.Run(() => box!.Text = "cat");
        await listed.Listing.Settle();
        CollectionAssert.AreEqual(new[] { bareCat.Id }, Ids(listed));
        Assert.IsTrue(listed.Listing.UntaggedOnly);

        ControlThread.Run(() => box!.Text = "");
        await listed.Listing.Settle();

        Assert.IsTrue(listed.Listing.UntaggedOnly, "editing the box back to empty keeps Untagged on (G5)");
        CollectionAssert.AreEquivalent(new[] { bareCat.Id, bareDog.Id }, Ids(listed), "every untagged item is listed again");
    }

    [TestMethod]
    public async Task ScopeKeysAndClicksKeepUntaggedOnAnotherScopeAndTurnItOffOnTheLitScopeOrInWholeStash()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var recentBare = await stash.Import("recent bare");
        var favBare = await stash.Import("fav bare");
        var favTagged = await stash.Import("fav tagged");
        stash.Tag(favTagged.Id, "reaction");
        await stash.Store!.SetFavorite([favBare, favTagged], true);
        await stash.Store.RecordUses([recentBare], stash.Clock.Now);
        await listed.Listing.ShowScope(Scope.Recent);

        await listed.Listing.SetUntaggedOnly(true);
        Assert.AreEqual(Scope.Recent, listed.Listing.LitChip);
        Assert.AreEqual(recentBare.Id, listed.Listing.Items[0].Id);

        // Another scope's key under ChosenScopeFirst keeps Untagged on and lists that scope's first.
        Assert.AreEqual(KeyAction.ShowFavorites, await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox));
        Assert.IsTrue(listed.Listing.UntaggedOnly, "another scope keeps Untagged on (G4, G5)");
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual(Scope.Favorites, listed.Listing.LitChip);
        CollectionAssert.AreEqual(new[] { favBare.Id, recentBare.Id }, Ids(listed), "Favorites' untagged item first, then elsewhere");
        Assert.AreEqual(1, listed.Listing.ElsewhereStart);

        // The lit scope's key turns Untagged off and shows that scope.
        Assert.AreEqual(KeyAction.ShowFavorites, await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox));
        Assert.IsFalse(listed.Listing.UntaggedOnly, "the lit scope's key turns Untagged off (G4, G5)");
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        CollectionAssert.AreEquivalent(new[] { favBare.Id, favTagged.Id }, Ids(listed), "tagged favorites appear again");

        // Scope click behaves the same: another scope keeps it, lit scope clears it.
        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.ChooseScope(Scope.Recent);
        Assert.IsTrue(listed.Listing.UntaggedOnly);
        Assert.AreEqual(Scope.Recent, listed.Listing.Scope);
        Assert.AreEqual(recentBare.Id, listed.Listing.Items[0].Id);

        await listed.Listing.ChooseScope(Scope.Recent);
        Assert.IsFalse(listed.Listing.UntaggedOnly);
        CollectionAssert.AreEqual(new[] { recentBare.Id }, Ids(listed));

        // Under Your whole stash, any scope's key turns Untagged off.
        await listed.Page().SetSearchLooksIn(SearchLooksIn.WholeStash);
        await listed.Listing.SetUntaggedOnly(true);
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);

        Assert.AreEqual(KeyAction.ShowFavorites, await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox));
        Assert.IsFalse(listed.Listing.UntaggedOnly, "under WholeStash any scope turns Untagged off (G4, G5)");
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        CollectionAssert.AreEquivalent(new[] { favBare.Id, favTagged.Id }, Ids(listed));
    }

    [TestMethod]
    public async Task FlyoutHideAndSummonKeepUntaggedWithoutAUseAndTurnItOffAfterAUse()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bare = await stash.ImportFixture("bare", "still.png");
        var tagged = await stash.ImportFixture("tagged", "photo.jpg");
        stash.Tag(tagged.Id, "reaction");
        await listed.Summon();
        await listed.Listing.ShowScope(Scope.All);

        await listed.Listing.SetUntaggedOnly(true);
        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed));

        await listed.HideFlyout();
        await listed.Summon();

        Assert.IsTrue(listed.Listing.UntaggedOnly, "hide and summon with no use keeps Untagged (G1, G5)");
        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed));

        // Copy from the flyout, hide, summon -> clean start in the same scope with Untagged off.
        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        await listed.HideFlyout();
        await listed.Summon();

        Assert.IsFalse(listed.Listing.UntaggedOnly, "clean start after a use turns Untagged off (G1, G5)");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { tagged.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task ShowingNewItemsTurnsUntaggedOffAndAnImportAfterThePersonMovedOnKeepsIt()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var tagged = await stash.ImportFixture("tagged", "still.png");
        stash.Tag(tagged.Id, "reaction");
        await listed.Listing.ShowScope(Scope.All);

        // 1. Import's end shows All with new items selected and Untagged off.
        await listed.Listing.SetUntaggedOnly(true);
        var dropped = await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("photo.jpg")]));
        var added = dropped.Single().Item!;

        Assert.IsFalse(listed.Listing.UntaggedOnly, "import's end turns Untagged off (G12, G5)");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { added.Id }, listed.Listing.Selection.ToList());

        // Turning Untagged on again lists the untagged item.
        await listed.Listing.SetUntaggedOnly(true);
        CollectionAssert.AreEqual(new[] { added.Id }, Ids(listed));

        // 2. Import that ends after the person changed the search keeps their search and Untagged; its Show turns Untagged off.
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);
        await listed.Listing.SetQuery("photo");
        held.Release();
        var second = (await running).Single().Item!;

        Assert.IsTrue(listed.Listing.UntaggedOnly, "person moved on during import: Untagged stays on (G12)");
        Assert.AreEqual("photo", listed.Listing.Query);
        var showNotice = listed.Notices.Shown[^1];
        Assert.IsNotNull(showNotice.Button, "Show is offered on the notice");
        await NoticeButton.Press(listed.Notices, showNotice);

        Assert.IsFalse(listed.Listing.UntaggedOnly, "import notice's Show turns Untagged off (G12, G5)");
        Assert.AreEqual("", listed.Listing.Query);
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { second.Id }, listed.Listing.Selection.ToList());

        // 3. Capture card's click turns Untagged off and shows All with the capture selected.
        var capture = await stash.Import("Screenshot 2026-11-27 10.00.00");
        await listed.Listing.SetUntaggedOnly(true);
        await listed.CaptureNotification.ShowOnAll(capture, () => { });

        Assert.IsFalse(listed.Listing.UntaggedOnly, "capture card's click turns Untagged off (G16, G5)");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { capture.Id }, listed.Listing.Selection.ToList());

        // 4. Save as new item where the list cannot hold its copy (tagged copy while Untagged is on) turns Untagged off.
        var copy = await stash.Import("tagged 2");
        stash.Tag(copy.Id, "reaction");
        await listed.Listing.SetUntaggedOnly(true);
        Assert.IsNull(listed.Listing.PlaceOf(copy.Id));
        await listed.Listing.ShowNewItem(copy.Id);

        Assert.IsFalse(listed.Listing.UntaggedOnly, "Save as new item showing All for its copy turns Untagged off (G26, G5)");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { copy.Id }, listed.Listing.Selection.ToList());

        await listed.Listing.SetUntaggedOnly(true);
        Assert.DoesNotContain(copy.Id, Ids(listed), "turning Untagged on again still filters to untagged items");
        Assert.Contains(added.Id, Ids(listed));
    }

    [TestMethod]
    public async Task ReplacingTheStashKeepsUntaggedOn()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.Import("old bare");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetUntaggedOnly(true);

        using var replacement = new TestStash();
        await replacement.Open();
        var newBare = await replacement.Import("new bare");
        var newTagged = await replacement.Import("new tagged");
        replacement.Tag(newTagged.Id, "meme");

        await listed.Listing.Withdraw();
        listed.Listing.StashReplaced();
        await listed.Listing.StashOpened(replacement.Store!);

        Assert.IsTrue(listed.Listing.UntaggedOnly, "replacing the stash keeps Untagged on as it keeps the search (G36, G5)");
        CollectionAssert.AreEqual(new[] { newBare.Id }, Ids(listed), "lists only the new stash's untagged items");
    }

    [TestMethod]
    public async Task SearchLooksInSettingReListsUntaggedAtOnceWithoutWords()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var recentBare = await stash.Import("recent bare");
        var otherBare = await stash.Import("other bare");
        await stash.Store!.RecordUses([recentBare], stash.Clock.Now);
        await listed.Listing.ShowScope(Scope.Recent);

        await listed.Listing.SetUntaggedOnly(true);
        Assert.AreEqual((1, Scope.Recent), (listed.Listing.ElsewhereStart, listed.Listing.LitChip));

        await listed.Page().SetSearchLooksIn(SearchLooksIn.WholeStash);

        Assert.IsTrue(listed.Listing.UntaggedOnly);
        Assert.IsNull(listed.Listing.ElsewhereStart, "WholeStash lists Untagged as one list at once (G32, G5)");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
        CollectionAssert.AreEquivalent(new[] { recentBare.Id, otherBare.Id }, Ids(listed));

        await listed.Page().SetSearchLooksIn(SearchLooksIn.ChosenScopeFirst);

        Assert.IsTrue(listed.Listing.UntaggedOnly);
        Assert.AreEqual(1, listed.Listing.ElsewhereStart, "ChosenScopeFirst splits by scope again at once (G32, G5)");
        Assert.AreEqual(Scope.Recent, listed.Listing.LitChip);
        CollectionAssert.AreEqual(new[] { recentBare.Id, otherBare.Id }, Ids(listed));
    }

    [TestMethod]
    public async Task ImportUnderUntaggedGivesNoTagAndSaysNothingAboutTagsOnDropPickPasteOrDropCard()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var tagged = await stash.ImportFixture("tagged", "still.png");
        stash.Tag(tagged.Id, "reaction");
        await stash.Import("reaction bare");
        await listed.Listing.ShowScope(Scope.All);

        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("reaction");

        CollectionAssert.AreEqual(new[] { "reaction" }, listed.Listing.LitTags.ToList(), "LitTags still lights the tag chip matching the query");
        Assert.IsEmpty(listed.Listing.ImportTags, "ImportTags gives no tag while Untagged is on (G5, G11)");

        // Drop card names no tag under Untagged.
        var cardContents = ListedStash.Contents([MediaFixtures.Path("photo.jpg")]);
        var card = DropCard.Of(cardContents, listed.Listing.ImportTags);
        Assert.IsFalse(card.Lines.Any(line => line.Contains("tag", StringComparison.OrdinalIgnoreCase)),
            $"drop card must say nothing about tags under Untagged: {string.Join(" | ", card.Lines)}");

        // 1. Drop gives no tag and notice says nothing about tags.
        var dropped = (await listed.Import.Drop(cardContents)).Single().Item!;
        Assert.IsEmpty((await stash.Store!.Item(dropped.Id)).Value!.Tags, "dropped item gets no tag under Untagged");
        var dropNotice = listed.Notices.Shown[^1];
        Assert.DoesNotContain("tag", dropNotice.Heading ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tag", dropNotice.Text, StringComparison.OrdinalIgnoreCase);

        // 2. Ctrl+O pick gives no tag, picker title names no tag, notice says nothing about tags.
        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("reaction");
        string? seenTitle = null;
        var picked = (await listed.Import.Pick(title =>
        {
            seenTitle = title;
            return Task.FromResult<IReadOnlyList<string>?>([MediaFixtures.Path("transparent.png")]);
        }, _ => { })).Single().Item!;
        Assert.DoesNotContain("tag", seenTitle!, StringComparison.OrdinalIgnoreCase);
        Assert.IsEmpty((await stash.Store.Item(picked.Id)).Value!.Tags, "picked item gets no tag under Untagged");
        var pickNotice = listed.Notices.Shown[^1];
        Assert.DoesNotContain("tag", pickNotice.Heading ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tag", pickNotice.Text, StringComparison.OrdinalIgnoreCase);

        // 3. Pasted picture gives no tag and notice says nothing about tags.
        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("reaction");
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], MediaFixtures.Bytes("still.png"), null, false));
        await listed.Paste.Paste();
        var pasted = (await stash.All()).Single(item => item.Name.StartsWith("Pasted ", StringComparison.Ordinal));
        Assert.IsEmpty((await stash.Store.Item(pasted.Id)).Value!.Tags, "pasted picture gets no tag under Untagged");
        var pasteNotice = listed.Notices.Shown[^1];
        Assert.DoesNotContain("tag", pasteNotice.Heading ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tag", pasteNotice.Text, StringComparison.OrdinalIgnoreCase);

        // Control: with Untagged off and the same word typed, drop gives 'reaction' and the drop card and notice name it.
        await listed.Listing.SetQuery("reaction");
        Assert.IsFalse(listed.Listing.UntaggedOnly);
        CollectionAssert.AreEqual(new[] { "reaction" }, listed.Listing.ImportTags.ToList());
        var normalCard = DropCard.Of(ListedStash.Contents([MediaFixtures.Path("animated.gif")]), listed.Listing.ImportTags);
        Assert.IsTrue(normalCard.Lines.Any(line => line.Contains("#reaction", StringComparison.Ordinal)));
        var normalDropped = (await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("animated.gif")]))).Single().Item!;
        CollectionAssert.AreEqual(new[] { "reaction" }, (await stash.Store.Item(normalDropped.Id)).Value!.Tags.ToList());
        Assert.Contains("#reaction", listed.Notices.Shown[^1].Heading ?? "", StringComparison.Ordinal);
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();

    private static void ClickClearButton(WindowStatus status)
    {
        var panel = (Panel)((ContentControl)status.StateView).Content!;
        var clear = panel.Children.OfType<Button>().Single(button => button.Content as string == "Clear search");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
