using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Settings' Search looks in (G32) over the stash window's listing: its row in a group of its own after the shortcuts,
/// its two choices, the choice the settings hold shown, and a search showing in the stash window listed again at once
/// under the choice: its order, where the matches from elsewhere begin, its lit chip and its chips (G4, G5), the
/// selection as the window left it (G1).
/// </summary>
[TestClass]
public sealed class SettingsPageSearchTests
{
    [TestMethod]
    public async Task TheRowStandsInItsOwnGroupAfterTheShortcutsAndShowsTheChoiceTheSettingsHold()
    {
        using var listed = await ListedStash.Open();
        var page = listed.Page();

        var row = page.Rows[4];
        Assert.AreEqual(("Search", "Search looks in"), (row.Group, row.Title), "right after the four shortcuts, in a group of its own");
        Assert.AreEqual("Screenshots and recordings", page.Rows[5].Group, "alone in it");
        Assert.IsNotNull(row.Description);
        CollectionAssert.AreEqual(new[] { (SearchLooksIn.ChosenScopeFirst, "The chosen scope first"), (SearchLooksIn.WholeStash, "Your whole stash") },
            SettingsPage.SearchLooksInChoices.ToList(), "the two choices, the default first");
        Assert.AreEqual(SearchLooksIn.ChosenScopeFirst, page.SearchLooksIn, "a file without the value shows the default (G31)");

        listed.Settings.Change(settings => settings with { SearchLooksIn = SearchLooksIn.WholeStash });

        Assert.AreEqual(SearchLooksIn.WholeStash, listed.Page().SearchLooksIn, "a page opened over settings holding Your whole stash shows it");
    }

    [TestMethod]
    public async Task ASearchShowingIsListedAgainAtOnceUnderEachChoiceWithNoKeystroke()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bobcat = await stash.Import("bobcat");
        var wildcat = await stash.Import("wildcat");
        var cat = await stash.Import("cat");
        var catTwo = await stash.Import("cat two");
        await stash.Store!.SetFavorite([bobcat, wildcat], true);
        stash.Tag(bobcat.Id, "rare");
        stash.Tag(cat.Id, "lots");
        stash.Tag(catTwo.Id, "lots");
        var listing = listed.Listing;
        await listing.ShowScope(Scope.Favorites);
        await listing.SetQuery("cat");
        CollectionAssert.AreEqual(new[] { wildcat.Id, bobcat.Id, catTwo.Id, cat.Id }, Ids(listed), "the favorites first, then the rest");
        var page = listed.Page();

        await page.SetSearchLooksIn(SearchLooksIn.WholeStash);

        Assert.AreEqual("cat", listing.Query, "the words kept");
        CollectionAssert.AreEqual(new[] { catTwo.Id, cat.Id, wildcat.Id, bobcat.Id }, Ids(listed), "one list in today's order, the word's starts first");
        Assert.AreEqual((Scope.All, (int?)null), (listing.LitChip, listing.ElsewhereStart), "All lit, no divider");
        CollectionAssert.AreEqual(new[] { wildcat.Id }, listing.Selection.ToList(), "the selection kept where the window left it (G1)");
        CollectionAssert.AreEqual(new[] { ("lots", 2), ("rare", 1) }, Chips(listed), "every match counted");

        await page.SetSearchLooksIn(SearchLooksIn.ChosenScopeFirst);

        CollectionAssert.AreEqual(new[] { wildcat.Id, bobcat.Id, catTwo.Id, cat.Id }, Ids(listed));
        Assert.AreEqual((Scope.Favorites, (int?)2), (listing.LitChip, listing.ElsewhereStart), "Favorites lit again, the matches from elsewhere after its two");
        CollectionAssert.AreEqual(new[] { wildcat.Id }, listing.Selection.ToList());
        CollectionAssert.AreEqual(new[] { ("rare", 1) }, Chips(listed), "the favorites counted alone");
    }

    [TestMethod]
    public async Task WithNoSearchAChangeOfChoiceChangesNothingShown()
    {
        using var listed = await ListedStash.Open();
        var favorite = await listed.Stash.Import("bobcat");
        await listed.Stash.Import("cat");
        await listed.Stash.Store!.SetFavorite([favorite], true);
        await listed.Listing.ShowScope(Scope.Favorites);
        var changes = 0;
        listed.Listing.Changed += () => changes++;

        await listed.Page().SetSearchLooksIn(SearchLooksIn.WholeStash);

        Assert.AreEqual((Scope.Favorites, Scope.Favorites, ""), (listed.Listing.Scope, listed.Listing.LitChip, listed.Listing.Query));
        CollectionAssert.AreEqual(new[] { favorite.Id }, Ids(listed));
        CollectionAssert.AreEqual(new[] { favorite.Id }, listed.Listing.Selection.ToList());
        Assert.AreEqual(0, changes, "nothing listed again");
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();

    private static List<(string, int)> Chips(ListedStash listed) => listed.Listing.Chips.Select(chip => (chip.Tag, chip.Items)).ToList();

}
