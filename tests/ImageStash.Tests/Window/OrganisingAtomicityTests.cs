using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Atomic favorite and tag toggles (G17, G35): ToggleFavorite decides direction inside one transaction over listed
/// targets alone, Remove tag ▸ on deleted targets refuses as Remove a tag naming the missing item even after Read
/// empties present, and OpenTagList zero-count tracking is atomic and clears emptiedHere immediately on restore.
/// </summary>
[TestClass]
public sealed class OrganisingAtomicityTests
{
    [TestMethod]
    public async Task ToggleFavoriteOnMixedSelectionWithDeletedUnfavoriteSiblingTogglesSurvivingFavoriteOff()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var fav = await listed.Stash.Import("fav", TestStash.Bytes(1));
        var unfav = await listed.Stash.Import("unfav", TestStash.Bytes(2));
        await store.SetFavorite([fav], true);
        await listed.Listing.ShowScope(Scope.All);
        var selection = listed.Listing.Items.Where(i => i.Id == fav.Id || i.Id == unfav.Id).ToList();

        Assert.IsTrue((await store.Delete([unfav.Id])).Single().Succeeded);

        var outcome = await listed.Organising.ToggleFavorite(selection);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("Can't remove from Favorites: unfav is no longer in the stash.", outcome.Failure?.Sentence);
        Assert.IsFalse((await store.Item(fav.Id)).Value!.Favorite, "surviving favorite item toggled off");
    }

    [TestMethod]
    public async Task ToggleFavoriteRefusesWithoutWrongDirectionWriteWhenStoreIsHeld()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var store = listed.Stash.Store!;
        var item = await listed.Stash.Import("pic");
        await store.SetFavorite([item], true);
        await listed.Listing.ShowScope(Scope.All);
        var staleFavorite = listed.Listing.Items.Single();
        Assert.IsTrue(staleFavorite.Favorite);

        // Unfavorite directly so the stale snapshot disagrees with the store, then hold the store.
        await store.SetFavorite([item], false);
        Outcome outcome;
        using (listed.Stash.HoldStore())
        {
            outcome = await listed.Organising.ToggleFavorite([staleFavorite]);
        }

        Assert.IsFalse(outcome.Succeeded, "held store must report failure rather than falling back to stale snapshot");
        Assert.IsFalse((await store.Item(item.Id)).Value!.Favorite, "store remains unchanged on failed transaction");
    }

    [TestMethod]
    public async Task DeletingSoleTargetAndClickingRemoveTagSubmenuRefusesAsRemoveATagNamingMissingItem()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var solo = await listed.Stash.Import("solo");
        await store.AddTag([solo], "only");
        await listed.Listing.ShowScope(Scope.All);
        var selected = listed.Listing.Items.ToList();
        var lists = new ItemMenuTagLists(listed.Listing, listed.Notices, listed.Organising, selected);
        Assert.IsTrue(await lists.Read());

        Assert.IsTrue((await store.Delete([solo.Id])).Single().Succeeded);
        // Refreshing the menu empties present; clicking Remove tag ▸ must still reach ToggleExistingTag and refuse.
        Assert.IsTrue(await lists.Read());

        var clicked = await lists.Click(ItemMenuAction.RemoveTag, "only");

        Assert.IsFalse(clicked.Succeeded);
        Assert.AreEqual("Can't remove a tag: solo is no longer in the stash.", clicked.Failure?.Sentence);
        Assert.IsEmpty((await store.TagCounts()).Value!, "zero mutations occurred");
    }

    [TestMethod]
    public async Task ToggleExistingTagReportsEmptiedLastCarrierAtomicallyAndRestoringClearsEmptiedHereForRapidDoubleClick()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var a = await listed.Stash.Import("a", TestStash.Bytes(1));
        var b = await listed.Stash.Import("b", TestStash.Bytes(2));
        await store.AddTag([a, b], "cat");
        await listed.Listing.ShowScope(Scope.All);
        var listedA = listed.Listing.Items.Single(i => i.Id == a.Id);

        // Removing from A while B still carries #cat must NOT report EmptiedLastCarrier.
        var stillCarried = await store.ToggleExistingTag([listedA], "cat", whileAnyCarries: false);
        Assert.IsFalse(stillCarried.EmptiedLastCarrier);

        // Removing from B (last carrier) MUST report EmptiedLastCarrier atomically from the same transaction.
        var listedB = (await store.Item(b.Id)).Value!;
        var emptied = await store.ToggleExistingTag([listedB], "cat", whileAnyCarries: false);
        Assert.IsTrue(emptied.EmptiedLastCarrier);

        // Now exercise OpenTagList through Organising.PickTag: empty last carrier, refresh rows to 0,
        // then queue two rapid clicks before Rows() runs again; click 1 restores and clears emptiedHere, click 2 toggles off.
        await store.AddTag([a], "solo");
        await listed.Listing.Refresh();
        var openList = new OpenTagList();
        openList.Rows((await store.TagCounts()).Value!);
        var target = (await store.Item(a.Id)).Value!;

        Assert.IsTrue((await listed.Organising.PickTag([target], "solo", whileAnyCarries: false, openList)).Succeeded);
        openList.Rows((await store.TagCounts()).Value!);
        Assert.IsTrue(openList.GivesBack("solo"));

        var restoreClick = listed.Organising.PickTag([target], "solo", whileAnyCarries: false, openList);
        var toggleOffClick = listed.Organising.PickTag([target], "solo", whileAnyCarries: false, openList);
        await Task.WhenAll(restoreClick, toggleOffClick);

        Assert.IsTrue(restoreClick.Result.Succeeded, restoreClick.Result.Failure?.Sentence);
        Assert.IsTrue(toggleOffClick.Result.Succeeded, toggleOffClick.Result.Failure?.Sentence);
        Assert.IsEmpty((await store.Item(a.Id)).Value!.Tags,
            "second rapid click after restore toggled the tag back off instead of adding again");
        Assert.IsTrue(openList.GivesBack("solo"),
            "second rapid click re-emptied the tag and kept zero-count restore available");
    }

    [TestMethod]
    public async Task StaleZeroCountRowRemovesInsteadOfAddingWhenAnotherWriteRestoredACarrierBeforeRefresh()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var a = await listed.Stash.Import("a", TestStash.Bytes(1));
        var b = await listed.Stash.Import("b", TestStash.Bytes(2));
        await store.AddTag([a], "cat");
        await listed.Listing.ShowScope(Scope.All);
        var selection = listed.Listing.Items.Where(i => i.Id == a.Id || i.Id == b.Id).ToList();
        var openList = new OpenTagList();
        openList.Rows((await store.TagCounts()).Value!);

        // Remove #cat from [a, b] via Remove tag -> empties last carrier, openList marks emptiedHere.
        Assert.IsTrue((await listed.Organising.PickTag(selection, "cat", whileAnyCarries: true, openList)).Succeeded);
        openList.Rows((await store.TagCounts()).Value!);
        Assert.IsTrue(openList.GivesBack("cat"));

        // Another store write restores #cat to a before openList refreshes; clicking Remove tag must remove #cat, not add it to b (G17).
        Assert.IsTrue((await store.AddTag([a], "cat")).Single().Succeeded);
        Assert.IsTrue((await listed.Organising.PickTag(selection, "cat", whileAnyCarries: true, openList)).Succeeded);

        Assert.IsEmpty((await store.Item(a.Id)).Value!.Tags, "a had #cat removed");
        Assert.IsEmpty((await store.Item(b.Id)).Value!.Tags, "b was not erroneously tagged #cat");
    }

    [TestMethod]
    public async Task InFlightSubmenuClickCannotGrantRestorePermissionToLaterSubmenuOpening()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var selected = await listed.Stash.Import("selected");
        await store.AddTag([selected], "solo");
        await listed.Listing.ShowScope(Scope.All);
        var lists = new ItemMenuTagLists(listed.Listing, listed.Notices, listed.Organising, listed.Listing.Items.ToList(), trackSubmenus: true);
        Assert.IsTrue(await lists.Read());

        lists.OpenSubmenu(ItemMenuAction.AddTag);
        Task<Outcome> firstClick;
        using (listed.Stash.HoldStore())
        {
            firstClick = lists.Click(ItemMenuAction.AddTag, "solo");
            // Close and reopen the submenu while the first click is still in flight.
            lists.CloseSubmenu(ItemMenuAction.AddTag);
            lists.OpenSubmenu(ItemMenuAction.AddTag);
        }

        Assert.IsTrue((await firstClick).Succeeded);
        var secondClick = await lists.Click(ItemMenuAction.AddTag, "solo");

        Assert.IsFalse(secondClick.Succeeded, "reopened submenu did not empty #solo and must not inherit restore permission (G17)");
        Assert.AreEqual("Can't add a tag (selected): no item carries #solo any more.", secondClick.Failure?.Sentence);
        Assert.IsEmpty((await store.TagCounts()).Value!);
    }

    [TestMethod]
    public async Task RemoveTagRefusesAsRemoveAfterTaggingAnInitiallyUntaggedTargetThatThenDisappears()
    {
        using var listed = await ListedStash.Open();
        var store = listed.Stash.Store!;
        var target = await listed.Stash.Import("target", TestStash.Bytes(1));
        var other = await listed.Stash.Import("other", TestStash.Bytes(2));
        await store.AddTag([other], "cat");
        await listed.Listing.ShowScope(Scope.All);
        var lists = new ItemMenuTagLists(listed.Listing, listed.Notices, listed.Organising,
            [listed.Listing.Items.Single(i => i.Id == target.Id)], trackSubmenus: true);
        Assert.IsTrue(await lists.Read());

        lists.OpenSubmenu(ItemMenuAction.AddTag);
        Assert.IsTrue((await lists.Click(ItemMenuAction.AddTag, "cat")).Succeeded);
        lists.CloseSubmenu(ItemMenuAction.AddTag);
        lists.OpenSubmenu(ItemMenuAction.RemoveTag);

        Assert.IsTrue((await store.Delete([target.Id])).Single().Succeeded);
        Assert.IsTrue(await lists.Read());

        var refused = await lists.Click(ItemMenuAction.RemoveTag, "cat");
        Assert.AreEqual("Can't remove a tag: target is no longer in the stash.", refused.Failure?.Sentence);
    }
}
