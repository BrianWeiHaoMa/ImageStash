using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Finding in the scope, assembled through the window's own entry points over the checks' stash and its clock: Hot and
/// its key (G4), a search that lists the chosen scope's matches first and the rest under the divider (G4, G5), the scope
/// keys keeping the search (G4), a copy's hide starting the next summon clean in its scope (G1), and Settings' "Search looks in"
/// taken at once by the search showing (G32).
/// </summary>
[TestClass]
public sealed class FindingInTheScopeTests
{
    [TestMethod]
    public async Task HotRecentAndFavoritesFindInTheirScopeFirstACopyEndsAsAPasteDoesAndYourWholeStashListsOneList()
    {
        using var listed = await ListedStash.Open();
        var now = listed.Stash.Clock.Now;
        var partyCat = await listed.Stash.ImportFixture("party cat", "photo.jpg");
        var lunch = await listed.Stash.ImportFixture("lunch", "still.png");
        var partyHat = await listed.Stash.ImportFixture("party hat", "transparent.png");
        var partyDog = await listed.Stash.ImportFixture("party dog", "animated.gif");
        await listed.Summon();
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(partyHat.Id);
        Assert.AreEqual(KeyAction.ToggleFavorite, await listed.Press(Key.D, KeyModifiers.Control, KeyPlace.Grid));

        // "party cat" copied on three days of the last four, "lunch" once an hour ago, each at a time of its own.
        foreach (var (item, at) in new[] { (partyCat, now.AddDays(-3)), (partyCat, now.AddDays(-2)), (partyCat, now.AddDays(-1)), (lunch, now.AddHours(-1)) })
        {
            listed.Stash.Clock.Now = at;
            listed.Listing.Focus(item.Id);
            Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        }

        listed.Stash.Clock.Now = now;
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual(KeyAction.ShowHot, await listed.Press(Key.D2, KeyModifiers.Control, KeyPlace.SearchBox));
        Assert.AreEqual(Scope.Hot, listed.Listing.LitChip);
        CollectionAssert.AreEqual(new[] { partyCat.Id }, Ids(listed), "Hot: the picture used again and again lately, alone (G4)");

        Assert.AreEqual(KeyAction.ShowRecent, await listed.Press(Key.D1, KeyModifiers.Control, KeyPlace.SearchBox));
        await listed.Listing.SetQuery("party");
        CollectionAssert.AreEqual(new[] { partyCat.Id }, Ids(listed).Take(1).ToList(), "Recent's match first (G4)");
        CollectionAssert.AreEquivalent(new[] { partyHat.Id, partyDog.Id }, Ids(listed).Skip(1).ToList());
        Assert.AreEqual(1, listed.Listing.ElsewhereStart, "the two never used stand after the place the matches from elsewhere begin");
        CollectionAssert.AreEqual(new[] { partyCat.Id }, listed.Listing.Selection.ToList(), "the first match listed selected (G5)");
        Assert.AreEqual(Scope.Recent, listed.Listing.LitChip, "Recent's chip still lit (G5)");
        var grid = JustifiedRows.Of(listed.Listing, 1000, 96);
        Assert.AreEqual("Elsewhere in your stash · 2", grid.Divider?.Words);
        var firstElsewhere = grid.Rows.First(row => row.Tiles.Any(tile => tile.Id == partyHat.Id || tile.Id == partyDog.Id));
        Assert.IsLessThan(firstElsewhere.Y, grid.Divider!.Y, "the divider before their tiles");

        Assert.AreEqual(KeyAction.ShowFavorites, await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox));
        Assert.AreEqual("party", listed.Listing.Query, "the scope's key keeps the search (G4)");
        Assert.AreEqual(Scope.Favorites, listed.Listing.LitChip);
        Assert.AreEqual(partyHat.Id, listed.Listing.Items[0].Id, "the favorite first");

        listed.Stash.Clock.Now = now.AddMinutes(1);
        listed.Listing.Focus(partyHat.Id);
        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        await listed.HideFlyout();
        await listed.Summon();
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope, "a copy's hide leaves the next summon clean in the scope it was left on (G1)");
        Assert.AreEqual("", listed.Listing.Query);
        Assert.AreEqual(partyHat.Id, listed.Listing.Items[0].Id, "the favorite first");
        CollectionAssert.AreEqual(new[] { partyHat.Id }, listed.Listing.Selection.ToList(), "and selected alone");

        await listed.Listing.SetQuery("party");
        Assert.IsNotNull(listed.Listing.ElsewhereStart);
        await listed.Page().SetSearchLooksIn(SearchLooksIn.WholeStash);
        await listed.Listing.Settle();
        CollectionAssert.AreEquivalent(new[] { partyCat.Id, partyHat.Id, partyDog.Id }, Ids(listed), "listed again at once, with no keystroke (G32)");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip, "one list, All lit (G5)");
        Assert.IsNull(listed.Listing.ElsewhereStart);
        Assert.IsNull(JustifiedRows.Of(listed.Listing, 1000, 96).Divider, "no divider");
        Assert.IsEmpty(listed.Failures);
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();
}
