using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Hot in the window (G4): it lists the hot items, hottest first, and holds that order while shown, as Recent does, until
/// the next summon or choice of a scope; an empty Hot has words of its own (G2); <c>Ctrl+1</c> to <c>Ctrl+4</c> show Recent,
/// Hot, Favorites and All (G7); and Hot is neither the first show nor a paste's return (G1).
/// </summary>
[TestClass]
public sealed class ListingHotTests
{
    [TestMethod]
    public async Task ACopyOnHotMovesNothingTheNextSummonOrChoiceOfHotShowsTheNewOrderAndANewlyHotPictureWaitsAtTheEnd()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var now = stash.Clock.Now;
        var first = await stash.Import("first");
        var second = await stash.Import("second");
        var third = await stash.ImportFixture("third", "still.png");
        var usedOnce = await stash.ImportFixture("used once", "photo.jpg");
        await UsedHoursAgo(stash, first, 4, 3, 2);
        await UsedHoursAgo(stash, second, 5, 4);
        await UsedHoursAgo(stash, third, 30, 29);
        await UsedHoursAgo(stash, usedOnce, 1);
        await listed.Press(Key.D2, KeyModifiers.Control, KeyPlace.SearchBox);
        CollectionAssert.AreEqual(new[] { first.Id, second.Id, third.Id }, Ids(listed), "Hot's items, hottest first: not Recent's, which leads with the picture used once");

        // The third picture copied, then the one used once, each an act of its own at its own time.
        listed.Listing.Select([third.Id], third.Id);
        stash.Clock.Now = now.AddMinutes(1);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        await listed.Listing.Settle();
        CollectionAssert.AreEqual(new[] { first.Id, second.Id, third.Id }, Ids(listed), "the copy moves nothing under the pointer");
        var hotAfterCopy = await HotIds(stash);
        Assert.IsLessThan(hotAfterCopy.IndexOf(second.Id), hotAfterCopy.IndexOf(third.Id), "though the third is now hotter than the second");

        // Not listed on Hot, the picture used once is used again from elsewhere (from Recent before Hot was chosen, say),
        // and the listing refreshes as a use's end refreshes it.
        stash.Clock.Now = now.AddMinutes(2);
        Assert.IsTrue((await stash.Store!.RecordUses([usedOnce], stash.Clock.Now)).Succeeded);
        await listed.Listing.Refresh();

        CollectionAssert.AreEqual(new[] { first.Id, second.Id, third.Id, usedOnce.Id }, Ids(listed), "the picture its copy made hot waits at the end");

        await listed.Summon();
        var summoned = Ids(listed);
        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.ShowScope(Scope.Hot);

        var hottest = await HotIds(stash);
        CollectionAssert.AreNotEqual(new[] { first.Id, second.Id, third.Id, usedOnce.Id }, hottest, "the copies changed Hot's order");
        CollectionAssert.AreEqual(hottest, summoned, "the next summon shows Hot's order now");
        CollectionAssert.AreEqual(hottest, Ids(listed), "and so does choosing Hot again");
    }

    [TestMethod]
    public async Task AfterAPasteFromHotTheNextSummonStaysOnHotWhileTheFirstShowIsStillRecentThoughHotHoldsItems()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var hot = await stash.Import("hot");
        var pasted = await stash.ImportFixture("pasted", "still.png");
        await UsedHoursAgo(stash, hot, 3, 2, 1);
        var opened = new Listing(_ => { });
        await opened.StashOpened(stash.Store!);
        await opened.Summoned(flyout: true);
        Assert.AreEqual(Scope.Recent, opened.Scope, "the first show after start is Recent, Hot holding an item (G1)");

        await listed.Press(Key.D2, KeyModifiers.Control, KeyPlace.SearchBox);
        Assert.AreEqual(Scope.Hot, listed.Listing.Scope);
        await listed.Listing.SetQuery("pasted");
        listed.PasteTarget.FromPress(new ForegroundReading(false, RecordingTarget.Relay));
        var paste = await listed.PasteIntoTarget([pasted]);
        Assert.IsTrue(paste.Succeeded, paste.Failure?.Sentence);
        await listed.Summon();

        Assert.AreEqual(Scope.Hot, listed.Listing.Scope, "a paste that hid the flyout keeps Hot with no search (G1)");
        Assert.AreEqual("", listed.Listing.Query);
        Assert.AreEqual(hot.Id, listed.Listing.Items[0].Id, "Hot's hottest picture first");
        CollectionAssert.AreEqual(new[] { hot.Id }, listed.Listing.Selection.ToList(), "and selected alone");
    }

    [TestMethod]
    public async Task AnEmptyHotSaysWhatBringsPicturesThereAndOverAnEmptyStashIsTheEmptyStash()
    {
        using var listed = await ListedStash.Open();
        var shown = EmptyStashShown.Over(listed);
        await listed.Press(Key.D2, KeyModifiers.Control, KeyPlace.SearchBox);
        shown.ShowListing();
        Assert.IsTrue(shown.Showing, "no item at all: the empty stash, not an empty Hot");

        var used = await listed.Stash.Import("used once");
        await UsedHoursAgo(listed.Stash, used, 1);
        await listed.Listing.Refresh();
        shown.ShowListing();

        Assert.AreEqual(Scope.Hot, listed.Listing.Scope);
        Assert.IsEmpty(listed.Listing.Items, "a picture used once is not hot");
        CollectionAssert.AreEqual(new[] { StashStateView.NothingHotHeading, StashStateView.NothingHotLine }, shown.ReadLines().ToList(), "Hot's own words, not Recent's");
        Assert.AreEqual("nothing hot", StashStateView.Key(listed.Listing));
        await listed.Press(Key.D1, KeyModifiers.Control, KeyPlace.SearchBox);
        Assert.AreEqual(used.Id, listed.Listing.Items.Single().Id, "Recent lists it");
    }

    [TestMethod]
    [DataRow(KeyPlace.SearchBox)]
    [DataRow(KeyPlace.Grid)]
    public async Task CtrlOneToFourShowRecentHotFavoritesAndAll(KeyPlace place)
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.Import("picture");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("pic");

        foreach (var (key, scope) in new[] { (Key.D1, Scope.Recent), (Key.D2, Scope.Hot), (Key.D3, Scope.Favorites), (Key.D4, Scope.All) })
        {
            await listed.Press(key, KeyModifiers.Control, place);
            Assert.AreEqual(scope, listed.Listing.Scope, key.ToString());
            Assert.AreEqual(scope, listed.Listing.LitChip, key.ToString());
            Assert.AreEqual("pic", listed.Listing.Query, $"{key} keeps the search, as that scope's chip does (G4)");
        }

        await listed.Press(Key.D4, KeyModifiers.Control, place);

        Assert.AreEqual((Scope.All, ""), (listed.Listing.Scope, listed.Listing.Query), "the lit scope's key clears it");
    }

    private static async Task UsedHoursAgo(TestStash stash, StashItem item, params int[] hours)
    {
        foreach (var hour in hours)
        {
            Assert.IsTrue((await stash.Store!.RecordUses([item], stash.Clock.Now.AddHours(-hour).AddSeconds(item.Id))).Succeeded);
        }
    }

    private static async Task<List<long>> HotIds(TestStash stash)
    {
        var hot = await stash.Store!.Hot();
        Assert.IsTrue(hot.Succeeded, hot.Failure?.ToString());
        return hot.Value!.Select(item => item.Id).ToList();
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();
}
