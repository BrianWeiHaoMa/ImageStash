using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A search in the window starts in the chosen scope (G4, G5): the scope's matches first, then the rest of the stash's,
/// with where those begin and how many they are; the first listed selected, the no-match state only when the whole stash
/// holds none; the scope's chip lit; a scope's chip or key keeping the words and the lit one clearing them, while the
/// window's own changes of scope clear them as before (G1); keys acting on the rows of the scope asked (G8); and, where
/// Settings has a search look in the whole stash (G32), one list with All lit and a scope's choice clearing the search.
/// </summary>
[TestClass]
public sealed class ListingScopedSearchTests
{
    [TestMethod]
    public async Task AfterAPasteOnRecentAPictureImportedAndNeverUsedIsListedAfterRecentsMatchesAndSelectedWhenRecentHoldsNone()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var used = await stash.ImportFixture("pasta later", "still.png");
        var imported = await stash.Import("party hat");
        await stash.Import("dog");
        await listed.Summon();
        await listed.Listing.ShowScope(Scope.Recent);
        listed.PasteTarget.FromPress(new ForegroundReading(false, RecordingTarget.Relay));
        Assert.IsTrue((await listed.PasteIntoTarget([used])).Succeeded);
        await listed.Summon();
        Assert.AreEqual((Scope.Recent, ""), (listed.Listing.Scope, listed.Listing.Query), "a paste on Recent keeps the flyout on Recent with no search (G1)");

        await listed.Listing.SetQuery("pa");

        CollectionAssert.AreEqual(new[] { used.Id, imported.Id }, Ids(listed), "Recent's match, then the never-used one from elsewhere");
        Assert.AreEqual((1, 1), (listed.Listing.ElsewhereStart, listed.Listing.ElsewhereCount), "where the matches from elsewhere begin, and how many");
        CollectionAssert.AreEqual(new[] { used.Id }, listed.Listing.Selection.ToList());
        Assert.AreEqual(Scope.Recent, listed.Listing.LitChip, "Recent stays lit (G5)");

        await listed.Listing.SetQuery("par");

        CollectionAssert.AreEqual(new[] { imported.Id }, Ids(listed));
        CollectionAssert.AreEqual(new[] { imported.Id }, listed.Listing.Selection.ToList(), "Recent holds no match: the first from elsewhere is selected");
        Assert.AreEqual((0, 1), (listed.Listing.ElsewhereStart, listed.Listing.ElsewhereCount));
        Assert.IsFalse(listed.Listing.NoMatch, "the stash holds a match");

        await listed.Listing.SetQuery("parx");

        Assert.IsTrue(listed.Listing.NoMatch, "the no-match state once the whole stash holds none (G5)");
        Assert.AreEqual(0, listed.Listing.ElsewhereCount);
    }

    [TestMethod]
    public async Task InFavoritesAFavoriteMatchingMidWordIsListedBeforeAnotherMatchingAtAWordsStartAndSelected()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var other = await stash.Import("cat");
        var favorite = await stash.Import("bobcat");
        await stash.Store!.SetFavorite([favorite], true);
        await listed.Listing.ShowScope(Scope.Favorites);

        await listed.Listing.SetQuery("cat");

        CollectionAssert.AreEqual(new[] { favorite.Id, other.Id }, Ids(listed));
        CollectionAssert.AreEqual(new[] { favorite.Id }, listed.Listing.Selection.ToList(), "the scope's first is selected");
        Assert.AreEqual(Scope.Favorites, listed.Listing.LitChip, "Favorites lit, not All (G5)");

        await listed.Listing.SetQuery("");

        Assert.AreEqual(Scope.Favorites, listed.Listing.LitChip, "the search cleared returns to Favorites (G5)");
        Assert.IsNull(listed.Listing.ElsewhereStart, "no search, one list");
    }

    [TestMethod]
    public async Task AScopesKeyKeepsTheWordsAndListsThatScopesMatchesFirstAndTheSameKeyAgainClearsTheSearch()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var used = await stash.Import("cat used");
        var favorite = await stash.Import("cat favorite");
        await stash.Store!.SetFavorite([favorite], true);
        Assert.IsTrue((await stash.Store.RecordUses([used], stash.Clock.Now)).Succeeded);
        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.SetQuery("ca");
        var queryChanges = 0;
        listed.Listing.QueryChangedByWindow += () => queryChanges++;
        CollectionAssert.AreEqual(new[] { used.Id, favorite.Id }, Ids(listed));

        await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox);

        Assert.AreEqual(("ca", Scope.Favorites, 0), (listed.Listing.Query, listed.Listing.Scope, queryChanges), "the words kept in the box (G4)");
        CollectionAssert.AreEqual(new[] { favorite.Id, used.Id }, Ids(listed), "the favorite first now");
        CollectionAssert.AreEqual(new[] { favorite.Id }, listed.Listing.Selection.ToList());
        Assert.AreEqual(Scope.Favorites, listed.Listing.LitChip);

        await listed.Press(Key.D4, KeyModifiers.Control, KeyPlace.Grid);

        Assert.AreEqual(("ca", Scope.All), (listed.Listing.Query, listed.Listing.Scope), "All keeps the words too");
        CollectionAssert.AreEqual(new[] { used.Id, favorite.Id }, Ids(listed), "All's one list, in the search's order");
        Assert.IsNull(listed.Listing.ElsewhereStart, "in All there are no others");

        await listed.Press(Key.D4, KeyModifiers.Control, KeyPlace.Grid);

        Assert.AreEqual(("", Scope.All, 1), (listed.Listing.Query, listed.Listing.Scope, queryChanges), "the scope already lit clears the search");
        Assert.HasCount(2, listed.Listing.Items);
    }

    [TestMethod]
    public async Task InRecentASearchMatchingAPastedUnusedPictureListsItAboveElsewhereInYourStash()
    {
        using var listed = await ListedStash.Open(SetClock.Ahead);
        var imported = await listed.Stash.Import("Pasted older import");
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], MediaFixtures.Bytes("transparent.png"), null, false));
        await listed.Paste.Paste();
        var pasted = (await listed.Stash.All()).Single(item => item.Id != imported.Id);
        await listed.Listing.ShowScope(Scope.Recent);

        await listed.Listing.SetQuery("Pasted");

        CollectionAssert.AreEqual(new[] { pasted.Id, imported.Id }, Ids(listed),
            "G4: the unused pasted picture is in Recent's matches above Elsewhere in your stash");
        Assert.AreEqual((1, 1), (listed.Listing.ElsewhereStart, listed.Listing.ElsewhereCount));
    }

    [TestMethod]
    public async Task EnterPressedBeforeTheChosenScopesRowsHaveComeHandsOverItsFirstMatchNotTheFirstOfTheScopeLeft()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var used = await stash.ImportFixture("cat used", "still.png");
        var favorite = await stash.ImportFixture("cat favorite", "photo.jpg");
        await stash.Store!.SetFavorite([favorite], true);
        Assert.IsTrue((await stash.Store.RecordUses([used], stash.Clock.Now)).Succeeded);
        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.SetQuery("ca");
        CollectionAssert.AreEqual(new[] { used.Id }, listed.Listing.Selection.ToList());

        var changes = 0;
        listed.Listing.Changed += () => changes++;
        Task choosing, handing;
        using (listed.Stash.HoldStore())
        {
            choosing = listed.Listing.ChooseScope(Scope.Favorites);
            Assert.IsFalse(listed.Listing.Settled, "Favorites' rows have not come");
            Assert.AreEqual((Scope.Favorites, 1), (listed.Listing.LitChip, changes), "the chip row is told at once, so Favorites shows lit while its rows come");
            listed.Keys.Released(Key.Enter);
            handing = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
        }

        await Task.WhenAll(choosing, handing);

        CollectionAssert.AreEqual(new[] { favorite.Id }, listed.Clipboard.LastWritten.ToList(), "the key waited for Favorites' rows (G8)");
    }

    [TestMethod]
    public async Task WhenFavoritesRowsForASearchCannotBeReadADownAndACopyNameTheFailedListInsteadOfActingOnTheRowsLeft()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var stash = listed.Stash;
        await stash.Import("cat older", MediaFixtures.DistinctPng(1));
        await stash.Import("cat newer", MediaFixtures.DistinctPng(2));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("cat");
        using (stash.HoldStore())
        {
            await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.Grid);
        }

        Assert.IsNotEmpty(listed.Failures, "Favorites' rows could not be read");
        Assert.AreEqual(("cat", Scope.Favorites), (listed.Listing.Query, listed.Listing.Scope));

        await listed.Press(Key.Down, KeyModifiers.None, KeyPlace.Grid);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);

        Assert.IsEmpty(listed.Clipboard.Written, "All's rows still showing are not Favorites' (G8)");
        StringAssert.Contains(listed.Notices.Shown.Single().Text, "the requested list could not be read");
    }

    [TestMethod]
    public async Task APastesReturnAndAnImportsEndStillClearAWordedSearch()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var favorite = await stash.ImportFixture("cat favorite", "still.png");
        await stash.Store!.SetFavorite([favorite], true);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("cat");
        listed.PasteTarget.FromPress(new ForegroundReading(false, RecordingTarget.Relay));

        Assert.IsTrue((await listed.PasteIntoTarget([favorite])).Succeeded);
        await listed.Summon();

        Assert.AreEqual((Scope.Favorites, ""), (listed.Listing.Scope, listed.Listing.Query), "a paste's clean start keeps its scope with no search (G1)");

        await listed.Listing.SetQuery("cat");
        await listed.Listing.ChooseScope(Scope.Recent);
        await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("transparent.png")]));
        await listed.Listing.Settle();

        Assert.AreEqual((Scope.All, ""), (listed.Listing.Scope, listed.Listing.Query), "an import's end shows All with no search (G12)");
    }

    [TestMethod]
    public async Task LookingInTheWholeStashAWordListsEveryMatchInOneListWithAllLitAndAScopesKeyClearsTheSearch()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var other = await stash.Import("cat");
        var favorite = await stash.Import("bobcat");
        await stash.Store!.SetFavorite([favorite], true);
        listed.Settings.Change(settings => settings with { SearchLooksIn = SearchLooksIn.WholeStash });
        await listed.Listing.ShowScope(Scope.Favorites);

        await listed.Listing.SetQuery("cat");

        CollectionAssert.AreEqual(new[] { other.Id, favorite.Id }, Ids(listed), "today's order: the word's start first");
        Assert.AreEqual((Scope.All, (int?)null, 0), (listed.Listing.LitChip, listed.Listing.ElsewhereStart, listed.Listing.ElsewhereCount), "All lit, one list");
        CollectionAssert.AreEqual(new[] { other.Id }, listed.Listing.Selection.ToList());

        await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox);

        Assert.AreEqual(("", Scope.Favorites), (listed.Listing.Query, listed.Listing.Scope), "Favorites' key clears the search and shows Favorites");
        CollectionAssert.AreEqual(new[] { favorite.Id }, Ids(listed));
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();
}
