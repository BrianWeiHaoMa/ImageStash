using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// Untagged in the store (G4, G5, E4): <see cref="ItemQueries.Search(StoreContext, string, SearchFirst, bool)"/> lists
/// only items carrying no tag, narrowed by any words, ordered and split by scope as a search is, while keeping empty-query
/// non-untagged search unchanged; <see cref="ItemTags.Catalogue"/> reads the stash-wide untagged count with the tag counts
/// in a fixed number of statements over the whole stash.
/// </summary>
[TestClass]
public sealed class ItemUntaggedQueriesTests
{
    [TestMethod]
    public async Task UntaggedListsOnlyItemsWithNoTagIgnoringARealTagNamedUntagged()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var bare = await stash.Import("bare picture");
        var realTag = await stash.Import("tagged picture");
        stash.Tag(realTag.Id, "untagged");

        var untagged = await store.ListSearch("", SearchFirst.WholeStash, untaggedOnly: true);

        Assert.IsTrue(untagged.Items.Succeeded, untagged.Items.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { bare.Id }, untagged.Items.Value!.Select(i => i.Id).ToList());
        Assert.IsNull(untagged.ElsewhereStart);
        Assert.AreEqual(1, untagged.Catalogue.Value!.Untagged);

        var byWord = await store.ListSearch("untagged", SearchFirst.WholeStash, untaggedOnly: false);

        Assert.IsTrue(byWord.Items.Succeeded, byWord.Items.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { realTag.Id }, byWord.Items.Value!.Select(i => i.Id).ToList());
    }

    [TestMethod]
    public async Task UntaggedWithWordsListsOnlyUntaggedMatchesAndNoTaggedMatch()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var untaggedMatch = await stash.Import("cat bare");
        var untaggedOther = await stash.Import("dog bare");
        var taggedMatch = await stash.Import("cat tagged");
        stash.Tag(taggedMatch.Id, "funny");
        await store.RecordUses([taggedMatch], stash.Clock.Now);

        var found = await store.ListSearch("cat", SearchFirst.Recent, untaggedOnly: true);

        Assert.IsTrue(found.Items.Succeeded, found.Items.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { untaggedMatch.Id }, found.Items.Value!.Select(i => i.Id).ToList());
        Assert.AreEqual(0, found.ElsewhereStart, "Recent holds no untagged match, so the match is elsewhere");
        Assert.AreEqual(2, found.Catalogue.Value!.Untagged, "N is stash-wide (both bare items)");
        Assert.DoesNotContain(untaggedOther.Id, found.Items.Value!.Select(i => i.Id));
    }

    [TestMethod]
    public async Task UntaggedWithNoWordsListsTheScopesUntaggedItemsFirstAndTheRestAfterElsewhereStart()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var recentUntagged = await stash.Import("recent bare");
        stash.Clock.Now = stash.Clock.Now.AddSeconds(1);
        var unusedUntagged = await stash.Import("unused bare");
        var recentTagged = await stash.Import("recent tagged");
        stash.Tag(recentTagged.Id, "meme");
        await store.RecordUses([recentUntagged, recentTagged], stash.Clock.Now.AddSeconds(2));

        var onRecent = await store.ListSearch("", SearchFirst.Recent, untaggedOnly: true);

        Assert.IsTrue(onRecent.Items.Succeeded, onRecent.Items.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { recentUntagged.Id, unusedUntagged.Id }, onRecent.Items.Value!.Select(i => i.Id).ToList());
        Assert.AreEqual(1, onRecent.ElsewhereStart);

        var wholeStash = await store.ListSearch("", SearchFirst.WholeStash, untaggedOnly: true);

        Assert.IsTrue(wholeStash.Items.Succeeded, wholeStash.Items.Failure?.ToString());
        CollectionAssert.AreEqual(new[] { recentUntagged.Id, unusedUntagged.Id }, wholeStash.Items.Value!.Select(i => i.Id).ToList());
        Assert.IsNull(wholeStash.ElsewhereStart);
    }

    [TestMethod]
    public async Task CatalogueCountsUntaggedStashWideAndExcludesSoftDeletedItems()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var bare1 = await stash.Import("bare one");
        var bare2 = await stash.Import("bare two");
        var tagged = await stash.Import("tagged");
        stash.Tag(tagged.Id, "reaction");
        await store.RecordUses([tagged], stash.Clock.Now);

        var onRecent = await store.ListRecent();

        Assert.IsTrue(onRecent.Catalogue.Succeeded, onRecent.Catalogue.Failure?.ToString());
        Assert.AreEqual(2, onRecent.Catalogue.Value!.Untagged, "stash-wide N even when Recent lists neither bare item");
        CollectionAssert.AreEqual(new[] { tagged.Id }, onRecent.Items.Value!.Select(i => i.Id).ToList());

        var deleted = (await store.Delete([bare1.Id])).Single();
        Assert.IsTrue(deleted.Succeeded, deleted.Failure?.ToString());

        var afterDelete = await store.ListAll();
        Assert.AreEqual(1, afterDelete.Catalogue.Value!.Untagged, "a soft-deleted item awaiting Undo is not counted");

        var undone = (await store.UndoDelete([deleted.Value!])).Single();
        Assert.IsTrue(undone.Succeeded, undone.Failure?.ToString());

        var afterUndo = await store.ListAll();
        Assert.AreEqual(2, afterUndo.Catalogue.Value!.Untagged, "Undo restores the untagged item to N");
        Assert.IsTrue(afterUndo.Items.Value!.Any(i => i.Id == bare2.Id));
    }

    [TestMethod]
    public async Task UntaggedSearchAndCatalogueUseAFixedNumberOfStatementsWhateverTheStashSize()
    {
        var small = await StatementsFor(10);
        var large = await StatementsFor(120);

        Assert.AreEqual(small, large, "untagged search and catalogue add no statement per item (E4)");
    }

    private static async Task<int> StatementsFor(int count)
    {
        var (result, statements) = await StoreStatements.Count(now => $"""
            {CaptionedItems.Fill(now, count)};
            INSERT INTO tags (item_id, tag) SELECT id, 'tag' || (id % 3) FROM items WHERE id % 2 = 0;
            INSERT INTO uses (item_id, used_at) SELECT id, {now} + id FROM items WHERE id % 4 = 1;
            """, store =>
            {
                var found = ItemQueries.Search(store, "", SearchFirst.Recent, untaggedOnly: true);
                var catalogue = ItemTags.Catalogue(store);
                return (found, catalogue);
            });
        Assert.IsTrue(result.found.Succeeded, result.found.Failure?.ToString());
        Assert.IsTrue(result.catalogue.Succeeded, result.catalogue.Failure?.ToString());
        var expectedUntagged = (count + 1) / 2;
        Assert.HasCount(expectedUntagged, result.found.Value!.Items);
        Assert.AreEqual(expectedUntagged, result.catalogue.Value!.Untagged);
        return statements;
    }
}
