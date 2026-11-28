using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The tag chips under a search that starts in the chosen scope (G5): the narrowing tags counted over the matches listed
/// first, the scope's, or every match when it lists none or the search is one list; a chip grey only for a tag no match
/// anywhere carries.
/// </summary>
[TestClass]
public sealed class ListingChipsScopeTests
{
    [TestMethod]
    public async Task InFavoritesTheNarrowingTagsAreCountedOverTheFavoritesThatMatch()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var favorites = new List<StashItem>();
        for (var i = 0; i < 3; i++)
        {
            favorites.Add(await stash.Import($"cat favorite {i}"));
            stash.Tag(favorites[i].Id, "kitten");
        }

        stash.Tag(favorites[0].Id, "rare");
        stash.Tag(favorites[1].Id, "rare");
        await stash.Store!.SetFavorite(favorites, true);
        for (var i = 0; i < 10; i++)
        {
            var other = await stash.Import($"cat other {i}");
            stash.Tag(other.Id, "lots");
        }

        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("cat");

        Assert.AreEqual(3, listed.Listing.ElsewhereStart, "the three favorites listed first");
        CollectionAssert.AreEqual(new[] { ("rare", 2) }, Chips(listed.Listing),
            "rare on two of the three favorites; kitten on every one of them narrows nothing; lots, on ten matches from elsewhere, none of them a favorite");
    }

    [TestMethod]
    public async Task WhenTheScopeListsNoMatchTheNarrowingTagsAreCountedOverEveryMatch()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var favorite = await stash.Import("dog");
        await stash.Store!.SetFavorite([favorite], true);
        var one = await stash.Import("cat one");
        var two = await stash.Import("cat two");
        await stash.Import("cat three");
        stash.Tag(one.Id, "striped");
        stash.Tag(two.Id, "striped");
        stash.Tag(two.Id, "grey");
        await listed.Listing.ShowScope(Scope.Favorites);

        await listed.Listing.SetQuery("cat");

        Assert.AreEqual(0, listed.Listing.ElsewhereStart, "Favorites holds no match: every match is from elsewhere");
        CollectionAssert.AreEqual(new[] { ("striped", 2), ("grey", 1) }, Chips(listed.Listing), "counted over the matches listed");
    }

    [TestMethod]
    public async Task ClickingATagInFavoritesRanksNarrowingTagsOverFavoriteMatchesWhileEveryTagCanPickElsewhereTags()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var plain = await stash.Import("one");
        var blue = await stash.Import("two");
        var green = await stash.Import("three");
        var dog = await stash.Import("dog");
        await stash.Store!.SetFavorite([plain, blue], true);
        stash.Tag(plain.Id, "red");
        stash.Tag(blue.Id, "red");
        stash.Tag(blue.Id, "blue");
        stash.Tag(green.Id, "red");
        stash.Tag(green.Id, "green");
        stash.Tag(dog.Id, "gone");
        await listed.Listing.ShowScope(Scope.Favorites);
        var listing = listed.Listing;

        await listing.ChooseTag("red");

        Assert.AreEqual("red", listing.Query);
        Assert.AreEqual(2, listing.ElsewhereStart, "the two favorites, then the third from elsewhere");
        CollectionAssert.AreEqual(new[] { "red", "blue" }, listing.Chips.Select(chip => chip.Tag).ToList(),
            "lit red first, then blue narrowing the two matching favorites; green is only elsewhere and gone on no match (G5)");
        Assert.IsTrue(listing.CanFilterTag("blue", searching: true, lit: false), "a favorite carries blue");
        Assert.IsTrue(listing.CanFilterTag("green", searching: true, lit: false), "the match from elsewhere carries green");
        Assert.IsFalse(listing.CanFilterTag("gone", searching: true, lit: false), "no match carries gone");

        await listing.ChooseTag("green", fromPicker: true);

        Assert.AreEqual("red green", listing.Query, "picking green from Every tag adds its word (G4)");
        CollectionAssert.AreEqual(new[] { green.Id }, listing.Items.Select(item => item.Id).ToList(), "and lists the match from elsewhere");
        CollectionAssert.AreEqual(new[] { "red", "green" }, listing.Chips.Select(chip => chip.Tag).ToList(), "both lit in query order at the front (G5)");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "in All")]
    [DataRow(true, DisplayName = "in Favorites, looking in the whole stash")]
    public async Task WhereTheSearchIsOneListTheNarrowingTagsAreCountedOverEveryMatch(bool wholeStash)
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var favorite = await stash.Import("cat favorite");
        await stash.Store!.SetFavorite([favorite], true);
        stash.Tag(favorite.Id, "rare");
        for (var i = 0; i < 3; i++)
        {
            var other = await stash.Import($"cat other {i}");
            stash.Tag(other.Id, "lots");
        }

        if (wholeStash)
        {
            listed.Settings.Change(settings => settings with { SearchLooksIn = SearchLooksIn.WholeStash });
        }

        await listed.Listing.ShowScope(wholeStash ? Scope.Favorites : Scope.All);
        await listed.Listing.SetQuery("cat");

        Assert.IsNull(listed.Listing.ElsewhereStart, "one list");
        CollectionAssert.AreEqual(new[] { ("lots", 3), ("rare", 1) }, Chips(listed.Listing), "every match counted, as before");
    }

    private static List<(string, int)> Chips(Listing listing) => listing.Chips.Select(chip => (chip.Tag, chip.Items)).ToList();
}
