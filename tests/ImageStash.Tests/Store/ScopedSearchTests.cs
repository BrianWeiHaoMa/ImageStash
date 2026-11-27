using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// A search that starts in a scope (G4, G5), read through the store's own search at the checks' clock: it finds across the
/// whole stash, lists the scope's matches first and then the others, each list putting first the matches in which every
/// word starts a word, Hot's highest score first, Recent's by latest use or a capture's adding, and every other list's
/// by latest use, then never-used newest-added; in the whole stash, one list; a fixed number of statements (E4).
/// </summary>
[TestClass]
public sealed class ScopedSearchTests
{
    [TestMethod]
    public async Task OnRecentAPictureNeverUsedIsListedAfterRecentsMatchesAndFirstWhenRecentHoldsNone()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var used = await stash.Import("pasta later");
        var imported = await stash.Import("party hat");
        await stash.Import("dog");
        await Use(store, now, used);

        var found = await Search(store, "pa", SearchFirst.Recent);

        CollectionAssert.AreEqual(new[] { used.Id, imported.Id }, Ids(found), "the scope is no filter: the never-used picture follows (G5)");
        Assert.AreEqual(1, found.ElsewhereStart, "where the matches from elsewhere begin");

        var none = await Search(store, "par", SearchFirst.Recent);

        CollectionAssert.AreEqual(new[] { imported.Id }, Ids(none));
        Assert.AreEqual(0, none.ElsewhereStart, "Recent holds no match: the matches from elsewhere begin the list");
    }

    [TestMethod]
    public async Task InFavoritesAFavoriteMatchingMidWordStandsBeforeAnotherMatchingAtAWordsStart()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var other = await stash.Import("cat");
        var favorite = await stash.Import("bobcat");
        Assert.IsTrue((await store.SetFavorite([favorite], true)).All(outcome => outcome.Succeeded));

        var found = await Search(store, "cat", SearchFirst.Favorites);

        CollectionAssert.AreEqual(new[] { favorite.Id, other.Id }, Ids(found), "first of the scope, not first of the stash (G4)");
        Assert.AreEqual(1, found.ElsewhereStart);
        CollectionAssert.AreEqual(new[] { other.Id, favorite.Id }, Ids(await Search(store, "cat", SearchFirst.WholeStash)),
            "the whole stash's one list puts the word's start first");
    }

    [TestMethod]
    public async Task HotsMatchesComeHottestFirstThoughTheOtherWasUsedLaterAndWordStartsLead()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var habit = await stash.Import("dance habit");
        var lately = await stash.Import("dance lately");
        var midWord = await stash.Import("breakdance");
        var cold = await stash.Import("dance once");
        foreach (var hoursAgo in new[] { 72, 48, 24, 12 })
        {
            await Use(store, now.AddHours(-hoursAgo), habit);
        }

        // Scores at the clock: habit about 2.8, lately about 2.0, the mid-word one about 3.8, the single use under 1.0.
        await Use(store, now.AddHours(-3), lately);
        await Use(store, now.AddHours(-1), lately);
        foreach (var hours in new[] { 6, 5, 4, 2 })
        {
            await Use(store, now.AddHours(-hours), midWord);
        }

        await Use(store, now.AddMinutes(-1), cold);

        var found = await Search(store, "dance", SearchFirst.Hot);

        CollectionAssert.AreEqual(new[] { habit.Id, lately.Id, midWord.Id, cold.Id }, Ids(found),
            "the hotter first though the other was used later; the hottest, matching mid-word, after both word starts; the cold one elsewhere");
        Assert.AreEqual(3, found.ElsewhereStart);
    }

    [TestMethod]
    public async Task RecentsMatchesPlaceACaptureNeverUsedByWhenItWasAddedAmongTheUsedOnes()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var older = await stash.Import("meme older");
        var newer = await stash.Import("meme newer");
        stash.Clock.Now = now.AddMinutes(10);
        var capture = await stash.Capture("meme capture");
        var neverUsed = await stash.Import("meme never used");
        await Use(store, now.AddMinutes(5), older);
        await Use(store, now.AddMinutes(15), newer);

        var found = await Search(store, "meme", SearchFirst.Recent);

        CollectionAssert.AreEqual(new[] { newer.Id, capture.Id, older.Id, neverUsed.Id }, Ids(found),
            "the capture by when it was added, between uses at 15 and 5 minutes; the import never used elsewhere");
        Assert.AreEqual(3, found.ElsewhereStart);
        CollectionAssert.AreEqual(new[] { newer.Id, older.Id, neverUsed.Id, capture.Id }, Ids(await Search(store, "meme", SearchFirst.WholeStash)),
            "the whole stash's order: used first, then never used newest-added, equal times the later identity first");
    }

    [TestMethod]
    public async Task FavoritesAndAllAndTheMatchesFromElsewherePutOneUsedYesterdayBeforeOneNeverUsedAddedToday()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var usedFavorite = await stash.Import("wave used");
        var usedOther = await stash.Import("wave other used");
        stash.Clock.Now = now.AddDays(1);
        var freshFavorite = await stash.Import("wave fresh");
        var freshOther = await stash.Import("wave other fresh");
        Assert.IsTrue((await store.SetFavorite([usedFavorite, freshFavorite], true)).All(outcome => outcome.Succeeded));
        await Use(store, now.AddHours(1), usedFavorite, usedOther);

        var favorites = await Search(store, "wave", SearchFirst.Favorites);
        var all = await Search(store, "wave", SearchFirst.WholeStash);

        CollectionAssert.AreEqual(new[] { usedFavorite.Id, freshFavorite.Id, usedOther.Id, freshOther.Id }, Ids(favorites));
        Assert.AreEqual(2, favorites.ElsewhereStart);
        CollectionAssert.AreEqual(new[] { usedOther.Id, usedFavorite.Id, freshOther.Id, freshFavorite.Id }, Ids(all),
            "All's one list: by latest use, equal times the later identity first, then never used newest-added");
        Assert.IsNull(all.ElsewhereStart, "one list, no place where others begin");
        CollectionAssert.AreEqual(Ids(all), (await store.Search("wave")).Value!.Select(item => item.Id).ToList(), "the whole stash's search as it is");
    }

    [TestMethod]
    public async Task AScopedSearchReadsAsManyStatementsOverOneItemAsOverAThousand()
    {
        foreach (var first in new[] { SearchFirst.Hot, SearchFirst.Recent, SearchFirst.Favorites })
        {
            Assert.AreEqual(await StatementsOfSearch(1, first), await StatementsOfSearch(1000, first), $"{first}: a fixed number of statements (E4)");
        }
    }

    private static async Task<int> StatementsOfSearch(int count, SearchFirst first)
    {
        var (found, statements) = await StoreStatements.Count(now => $"""
            {CaptionedItems.Fill(now, count)};
            UPDATE items SET favorite = id % 2;
            INSERT INTO uses (item_id, used_at) SELECT id, {now} - id FROM items;
            INSERT INTO uses (item_id, used_at) SELECT id, {now} - 3600000 - id FROM items;
            """, context => ItemQueries.Search(context, "picture", first));
        Assert.IsTrue(found.Succeeded, found.Failure?.ToString());
        Assert.HasCount(count, found.Value!.Items, "every picture matches");
        return statements;
    }

    private static async Task<SearchMatches> Search(StashStore store, string query, SearchFirst first)
    {
        var read = await store.ListSearch(query, first);
        Assert.IsTrue(read.Items.Succeeded, read.Items.Failure?.ToString());
        return new SearchMatches(read.Items.Value!, read.ElsewhereStart);
    }

    private static List<long> Ids(SearchMatches found) => found.Items.Select(item => item.Id).ToList();

    private static async Task Use(StashStore store, DateTimeOffset at, params StashItem[] items) =>
        Assert.IsTrue((await store.RecordUses(items, at)).Succeeded);
}
