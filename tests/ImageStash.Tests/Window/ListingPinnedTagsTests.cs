using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ListedStash;

namespace ImageStash.Tests.Window;

/// <summary>
/// Pinned tag chips in the listing and organising path (G4, G5, G11, G17, G35, G36): pin order, exclusion from
/// <see cref="Listing.Chips"/> while staying live everywhere else, filter availability through
/// <see cref="Listing.CanFilterTag"/>, zero-carrier dead places and order resets, steady chip places on pin and unpin,
/// rename/case/merge/Undo coherence, Import stash… replacement, and organising guards and notices.
/// </summary>
[TestClass]
public sealed class ListingPinnedTagsTests
{
    [TestMethod]
    public async Task PinnedPlacesHoldPinOrderAndCountsAndStayEmptyWhenNothingIsPinned()
    {
        using var listed = await ListedStash.Open();
        var items = new[] { await listed.Stash.Import("one"), await listed.Stash.Import("two"), await listed.Stash.Import("three") };
        listed.Stash.Tag(items[0].Id, "zebra");
        foreach (var item in items)
        {
            listed.Stash.Tag(item.Id, "dog");
        }

        listed.Stash.Tag(items[0].Id, "cat");
        listed.Stash.Tag(items[1].Id, "cat");
        listed.Stash.Tag(items[0].Id, "alpha");

        await listed.Listing.ShowScope(Scope.All);
        Assert.IsEmpty(listed.Listing.PinnedChips);
        Assert.IsFalse(listed.Listing.IsPinned("zebra"));

        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "zebra")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "dog")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "cat")).Succeeded);

        Assert.IsEmpty(listed.Notices.Shown, "a pin that lands raises no notice and offers no Undo");
        CollectionAssert.AreEqual(new[] { ("zebra", 1), ("dog", 3), ("cat", 2) }, Pinned(listed.Listing), "pinned places follow pin order, not count or spelling");
        CollectionAssert.AreEqual(new[] { ("alpha", 1) }, Chips(listed.Listing), "pinned tags leave the other chips");
        CollectionAssert.AreEqual(new[] { ("dog", 3), ("cat", 2), ("alpha", 1), ("zebra", 1) },
            listed.Listing.Tags.Select(t => (t.Tag, t.Items)).ToArray(), "Every tag still lists every live tag by count");
        Assert.IsTrue(listed.Listing.IsPinned("ZEBRA"), "pin membership ignores case");
        Assert.IsFalse(listed.Listing.IsPinned("alpha"));

        Assert.IsTrue((await listed.Organising.PinTag(store, "zebra")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("zebra", 1), ("dog", 3), ("cat", 2) }, Pinned(listed.Listing), "re-pinning keeps its place");
        Assert.IsEmpty(listed.Notices.Shown);

        Assert.IsTrue((await listed.Organising.UnpinTag(store, "dog")).Succeeded);
        Assert.IsEmpty(listed.Notices.Shown, "an unpin that lands raises no notice and offers no Undo");
        CollectionAssert.AreEqual(new[] { ("zebra", 1), ("cat", 2) }, Pinned(listed.Listing));
        Assert.IsFalse(listed.Listing.IsPinned("dog"));
    }

    [TestMethod]
    public async Task PinnedTagNeverAppearsInOtherChipsDuringSearchLitCompletingOrNarrowing()
    {
        using var listed = await ListedStash.Open();
        foreach (var (name, tags) in new[] { ("p1", new[] { "joy", "joyous", "alpha" }), ("p2", ["joy", "alpha"]), ("p3", ["alpha", "work"]), ("p4", ["work"]) })
        {
            var item = await listed.Stash.Import(name);
            foreach (var tag in tags)
            {
                listed.Stash.Tag(item.Id, tag);
            }
        }

        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "joy")).Succeeded);

        CollectionAssert.AreEqual(new[] { ("joy", 2) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "joy");

        // Lit pinned tag
        await listed.Listing.SetQuery("joy");
        CollectionAssert.AreEqual(new[] { ("joy", 2) }, Pinned(listed.Listing));
        CollectionAssert.AreEqual(new[] { "joy" }, listed.Listing.LitTags.ToList());
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "joy", "lit pinned tag stays out of Chips");

        // Completing typed fragment
        await listed.Listing.SetQuery("jo");
        CollectionAssert.AreEqual(new[] { ("joy", 2) }, Pinned(listed.Listing));
        CollectionAssert.Contains(ChipTags(listed.Listing), "joyous");
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "joy", "completing pinned tag stays out of Chips");

        // Narrowing matches
        await listed.Listing.SetQuery("alpha");
        CollectionAssert.AreEqual(new[] { ("joy", 2) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "joy", "narrowing pinned tag stays out of Chips");
    }

    [TestMethod]
    public async Task PinnedTagStaysLiveForLitTagsCompletionImportTagsAndEveryTag()
    {
        using var listed = await ListedStash.Open();
        var existing = await listed.Stash.ImportFixture("existing", "still.png");
        listed.Stash.Tag(existing.Id, "cat");
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "cat")).Succeeded);

        await listed.Listing.SetQuery("ca");
        Assert.IsTrue(listed.Listing.CanFilterTag("cat", searching: true, lit: false));
        await listed.Listing.ChooseTag("cat");
        Assert.AreEqual("cat", listed.Listing.Query, "choosing a pinned tag completes the word being typed (G5)");
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.LitTags.ToList());
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.ImportTags.ToList());
        Assert.AreEqual(new TagCount("cat", 1), listed.Listing.Tags.Single());

        var dropped = await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("photo.jpg")]));
        var added = dropped.Single().Item!;
        var stored = (await listed.Listing.Store!.Item(added.Id)).Value!;
        CollectionAssert.AreEqual(new[] { "cat" }, stored.Tags.ToList(), "an import while a pinned tag is lit gets that tag (G11)");
        CollectionAssert.AreEqual(new[] { ("cat", 2) }, Pinned(listed.Listing));
        Assert.AreEqual(new TagCount("cat", 2), listed.Listing.Tags.Single());
    }

    [TestMethod]
    public async Task PinnedTagFilterAvailabilityUsesCanFilterTagAcrossScopesSearchElsewhereUntaggedAndLit()
    {
        using var listed = await ListedStash.Open();
        var fav = await listed.Stash.Import("in favorites");
        var elsewhere = await listed.Stash.Import("elsewhere match");
        var other = await listed.Stash.Import("unrelated");
        listed.Stash.Tag(fav.Id, "alpha");
        listed.Stash.Tag(elsewhere.Id, "alpha");
        listed.Stash.Tag(elsewhere.Id, "elsewherepin");
        listed.Stash.Tag(other.Id, "zeropin");
        Assert.IsTrue((await listed.Listing.Store!.SetFavorite([fav], true)).Single().Succeeded);

        await listed.Listing.ShowScope(Scope.Favorites);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "elsewherepin")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "zeropin")).Succeeded);

        // No search: every live pinned tag can filter regardless of what the scope lists.
        Assert.IsTrue(listed.Listing.CanFilterTag("elsewherepin", searching: false, lit: false));
        Assert.IsTrue(listed.Listing.CanFilterTag("zeropin", searching: false, lit: false));

        // Search in Favorites: alpha matches fav (in Favorites) and elsewhere (Elsewhere in your stash).
        await listed.Listing.SetQuery("alpha");
        Assert.AreEqual(1, listed.Listing.ElsewhereStart);
        Assert.IsTrue(listed.Listing.CanFilterTag("elsewherepin", searching: true, lit: false), "carried by an Elsewhere match");
        Assert.IsFalse(listed.Listing.CanFilterTag("zeropin", searching: true, lit: false), "carried by no match anywhere");

        // Choosing a greyed-out pinned tag changes nothing.
        await listed.Listing.ChooseTag("zeropin");
        Assert.AreEqual("alpha", listed.Listing.Query);

        // Choosing an available pinned tag adds it, and while lit it can always be removed.
        await listed.Listing.ChooseTag("elsewherepin");
        Assert.AreEqual("alpha elsewherepin", listed.Listing.Query);
        Assert.IsTrue(listed.Listing.CanFilterTag("elsewherepin", searching: true, lit: true));
        await listed.Listing.ChooseTag("elsewherepin");
        Assert.AreEqual("alpha", listed.Listing.Query);

        // Untagged on: unlit pinned tags cannot filter; lit pinned tag can still be removed.
        await listed.Listing.ClearSearch();
        await listed.Listing.SetUntaggedOnly(true);
        Assert.IsFalse(listed.Listing.CanFilterTag("elsewherepin", searching: false, lit: false));
        await listed.Listing.ChooseTag("elsewherepin");
        Assert.AreEqual("", listed.Listing.Query);

        await listed.Listing.SetQuery("elsewherepin");
        Assert.IsTrue(listed.Listing.CanFilterTag("elsewherepin", searching: true, lit: true));
        await listed.Listing.ChooseTag("elsewherepin");
        Assert.AreEqual("", listed.Listing.Query);
    }

    [TestMethod]
    public async Task ZeroCarrierPinnedTagKeepsDeadPlaceUntilOrderResetAndUndoRestoresInPlace()
    {
        using var listed = await ListedStash.Open();
        var solo = await listed.Stash.Import("solo");
        await listed.Stash.Import("plain");
        listed.Stash.Tag(solo.Id, "onlypin");
        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "onlypin")).Succeeded);

        // Remove from all leaves a zero-count dead place; Undo before order reset restores it in place.
        Assert.IsTrue((await listed.Organising.RemoveTagFromAll(store, new TagCount("onlypin", 1))).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 0) }, Pinned(listed.Listing));
        Assert.IsFalse(listed.Listing.IsPinned("onlypin"));
        Assert.IsFalse(listed.Listing.CanFilterTag("onlypin", searching: false, lit: false));
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1) }, Pinned(listed.Listing));

        // 1. Summon (in All, taking the no-read fast path) ends the dead place; Undo afterwards brings it back pinned.
        var changedCount = 0;
        listed.Listing.Changed += () => changedCount++;
        Assert.IsTrue((await listed.Organising.RemoveTagFromAll(store, new TagCount("onlypin", 1))).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 0) }, Pinned(listed.Listing));
        var beforeSummon = changedCount;
        await listed.Summon(pinned: true);
        Assert.IsEmpty(listed.Listing.PinnedChips, "summon ends the dead pinned place");
        Assert.IsGreaterThan(beforeSummon, changedCount, "no-read summon raises Changed when dead pinned place drops");
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1) }, Pinned(listed.Listing));

        // 2. Choosing a scope ends the dead place.
        Assert.IsTrue((await listed.Organising.RemoveTagFromAll(store, new TagCount("onlypin", 1))).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 0) }, Pinned(listed.Listing));
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsEmpty(listed.Listing.PinnedChips, "scope choice ends the dead pinned place");
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1) }, Pinned(listed.Listing));

        // 3. Editing the query's words ends the dead place.
        Assert.IsTrue((await listed.Organising.RemoveTagFromAll(store, new TagCount("onlypin", 1))).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 0) }, Pinned(listed.Listing));
        await listed.Listing.SetQuery("plain");
        Assert.IsEmpty(listed.Listing.PinnedChips, "editing query words ends the dead pinned place");
        await listed.Listing.ClearSearch();
        Assert.IsEmpty(listed.Listing.PinnedChips);
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1) }, Pinned(listed.Listing));

        // Deleting the middle of three pinned tags, resetting order, then undoing restores it in its original middle slot.
        var mid = await listed.Stash.Import("mid");
        var last = await listed.Stash.Import("last");
        listed.Stash.Tag(mid.Id, "middle");
        listed.Stash.Tag(last.Id, "tail");
        await listed.Listing.Refresh();
        Assert.IsTrue((await listed.Organising.PinTag(store, "middle")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "tail")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1), ("middle", 1), ("tail", 1) }, Pinned(listed.Listing));

        Assert.IsTrue((await listed.Deletion.Delete([mid])).Succeeded);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1), ("middle", 0), ("tail", 1) }, Pinned(listed.Listing));
        await listed.Summon(pinned: true);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1), ("tail", 1) }, Pinned(listed.Listing));
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("onlypin", 1), ("middle", 1), ("tail", 1) }, Pinned(listed.Listing));
    }

    [TestMethod]
    public async Task PinAndUnpinKeepOtherChipsSteadyWithAndWithoutSearch()
    {
        using var listed = await ListedStash.Open();
        var items = new[] { await listed.Stash.Import("i1"), await listed.Stash.Import("i2"), await listed.Stash.Import("i3"), await listed.Stash.Import("i4"), await listed.Stash.Import("i5") };
        listed.Stash.Tag(items[0].Id, "cat");
        listed.Stash.Tag(items[1].Id, "cat");
        listed.Stash.Tag(items[2].Id, "cat");
        listed.Stash.Tag(items[0].Id, "dog");
        listed.Stash.Tag(items[1].Id, "dog");
        listed.Stash.Tag(items[0].Id, "zebra");
        listed.Stash.Tag(items[3].Id, "quiet");

        await listed.Listing.ShowScope(Scope.All);
        CollectionAssert.AreEqual(new[] { ("cat", 3), ("dog", 2), ("quiet", 1), ("zebra", 1) }, Chips(listed.Listing));

        // Give dog to two non-cat items so counts (dog=4 > cat=3) no longer match held order, while dog still narrows "cat" (2 of 3).
        Assert.IsTrue((await listed.Organising.AddTag([items[3], items[4]], "dog")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("cat", 3), ("dog", 4), ("quiet", 1), ("zebra", 1) }, Chips(listed.Listing));

        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "dog")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("cat", 3), ("quiet", 1), ("zebra", 1) }, Chips(listed.Listing), "pin removes dog without reordering others");
        CollectionAssert.AreEqual(new[] { ("dog", 4) }, Pinned(listed.Listing));

        Assert.IsTrue((await listed.Organising.UnpinTag(store, "dog")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("cat", 3), ("quiet", 1), ("zebra", 1), ("dog", 4) }, Chips(listed.Listing), "unpin appends dog at end, others unmoved");
        Assert.IsEmpty(listed.Listing.PinnedChips);

        // During a search: pin takes its tag out of search chips; unpin of a lit tag adds it lit at their end;
        // unpin of an unrelated tag stays out of search chips; clearing search leaves unpinned tags at unfiltered row's end.
        await listed.Listing.SetQuery("cat");
        CollectionAssert.AreEqual(new[] { "cat", "dog", "zebra" }, ChipTags(listed.Listing));

        Assert.IsTrue((await listed.Organising.PinTag(store, "dog")).Succeeded);
        CollectionAssert.AreEqual(new[] { "cat", "zebra" }, ChipTags(listed.Listing), "pin removes dog from search chips");

        Assert.IsTrue((await listed.Organising.PinTag(store, "cat")).Succeeded);
        CollectionAssert.AreEqual(new[] { "zebra" }, ChipTags(listed.Listing), "pin removes lit cat from search chips");
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.LitTags.ToList());

        Assert.IsTrue((await listed.Organising.PinTag(store, "quiet")).Succeeded);
        Assert.IsTrue((await listed.Organising.UnpinTag(store, "quiet")).Succeeded);
        CollectionAssert.AreEqual(new[] { "zebra" }, ChipTags(listed.Listing), "unpinning a tag that does not belong in the search row does not add it there");

        Assert.IsTrue((await listed.Organising.UnpinTag(store, "cat")).Succeeded);
        CollectionAssert.AreEqual(new[] { "zebra", "cat" }, ChipTags(listed.Listing), "unpinning lit cat adds it lit at the end of search chips, zebra unmoved");
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.LitTags.ToList());

        await listed.Listing.ChooseTag("cat");
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { "zebra", "quiet", "cat" }, ChipTags(listed.Listing), "clearing search shows unpinned tags at the unfiltered row's end");
        CollectionAssert.AreEqual(new[] { ("dog", 4) }, Pinned(listed.Listing));
    }

    [TestMethod]
    public async Task UnpinWhoseRefreshWasWithdrawnReappearsLitInSearchRowAfterReopen()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("cat pic");
        listed.Stash.Tag(item.Id, "cat");
        listed.Stash.Tag(item.Id, "other");
        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "cat")).Succeeded);
        await listed.Listing.SetQuery("cat");
        CollectionAssert.AreEqual(new[] { ("cat", 1) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "cat");

        // Commit unpin directly in store, then Withdraw and reopen the same store (as Move or a pre-record failed import does).
        Assert.IsTrue((await store.UnpinTag("cat")).Succeeded);
        await listed.Listing.Withdraw();
        await listed.Listing.StashMoved(store);

        Assert.IsEmpty(listed.Listing.PinnedChips);
        CollectionAssert.Contains(ChipTags(listed.Listing), "cat", "lit tag unpinned before ForgetRead reappears in search chips");
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Listing.LitTags.ToList());
    }

    [TestMethod]
    public async Task RenameCaseCorrectionMergeAndUndoKeepPinnedPlacesCoherent()
    {
        using var listed = await ListedStash.Open();
        var i1 = await listed.Stash.Import("one");
        var i2 = await listed.Stash.Import("two");
        var i3 = await listed.Stash.Import("three");
        var i4 = await listed.Stash.Import("four");
        var i5 = await listed.Stash.Import("five");
        listed.Stash.Tag(i1.Id, "first");
        listed.Stash.Tag(i2.Id, "middle");
        listed.Stash.Tag(i3.Id, "third");
        listed.Stash.Tag(i4.Id, "unpinned");
        listed.Stash.Tag(i5.Id, "extra");
        listed.Stash.Tag(i1.Id, "école");

        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "first")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "middle")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "third")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "école")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 1), ("école", 1) }, Pinned(listed.Listing));

        // 1. Plain rename of middle pinned tag stays middle, and Undo restores old word in middle.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "middle", "renamed")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("renamed", 1), ("third", 1), ("école", 1) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "renamed");
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 1), ("école", 1) }, Pinned(listed.Listing));

        // 2. Non-ASCII case correction keeps pinned place under new spelling.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "école", "École")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 1), ("École", 1) }, Pinned(listed.Listing));

        // 3. Merge pinned middle into unpinned tag: destination takes middle's pinned place and leaves Chips; Undo puts both back.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "middle", "unpinned")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("unpinned", 2), ("third", 1), ("École", 1) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "unpinned");
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "middle");
        await listed.Notices.Undo(listed.Notices.Shown[^1]);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 1), ("École", 1) }, Pinned(listed.Listing));
        CollectionAssert.Contains(ChipTags(listed.Listing), "unpinned");

        // 4. Merge pinned middle into pinned third: middle leaves a dead place in pinned section, third keeps its place; Undo restores.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "middle", "third")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 0), ("third", 2), ("École", 1) }, Pinned(listed.Listing));
        var mergeUndoNotice = listed.Notices.Shown[^1];
        await listed.Summon(pinned: true);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("third", 2), ("École", 1) }, Pinned(listed.Listing));
        await listed.Notices.Undo(mergeUndoNotice);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 1), ("École", 1) }, Pinned(listed.Listing));

        // 5. Merge unpinned extra into pinned third: extra leaves a dead place in Chips, third stays out of Chips.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "extra", "third")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("middle", 1), ("third", 2), ("École", 1) }, Pinned(listed.Listing));
        CollectionAssert.DoesNotContain(ChipTags(listed.Listing), "third", "pinned destination never enters Chips");
        Assert.AreEqual(0, listed.Listing.Chips.Single(c => c.Tag == "extra").Items);
        await listed.Notices.Undo(listed.Notices.Shown[^1]);

        // 6. Rename Undo that reverses no item's tags leaves pinned places as the store answers them.
        Assert.IsTrue((await listed.Organising.RenameTag(store, "middle", "gone")).Succeeded);
        var renameNotice = listed.Notices.Shown[^1];
        Assert.IsTrue((await listed.Deletion.Delete([i2])).Succeeded);
        await listed.Summon(pinned: true);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("third", 1), ("École", 1) }, Pinned(listed.Listing));
        await listed.Notices.Undo(renameNotice);
        CollectionAssert.AreEqual(new[] { ("first", 1), ("third", 1), ("École", 1) }, Pinned(listed.Listing), "no-op Undo keeps store pins");
    }

    [TestMethod]
    public async Task ImportStashReplacesPinnedPlacesWithExportedPinsAlone()
    {
        using var source = await ListedStash.Open();
        var sy = await source.Stash.ImportFixture("pic y", "still.png");
        var sz = await source.Stash.ImportFixture("pic z", "photo.jpg");
        source.Stash.Tag(sy.Id, "y");
        source.Stash.Tag(sz.Id, "z");
        await source.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await source.Organising.PinTag(source.Listing.Store!, "z")).Succeeded);
        Assert.IsTrue((await source.Organising.PinTag(source.Listing.Store!, "y")).Succeeded);

        var archive = source.Stash.Outside("export.imagestash");
        source.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var exported = await source.Transferring.Export(null!);
        Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);

        using var target = await ListedStash.Open();
        var tx = await target.Stash.Import("old x");
        target.Stash.Tag(tx.Id, "x");
        await target.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await target.Organising.PinTag(target.Listing.Store!, "x")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("x", 1) }, Pinned(target.Listing));

        var imported = await target.ImportStash(archive);
        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);

        CollectionAssert.AreEqual(new[] { ("z", 1), ("y", 1) }, Pinned(target.Listing), "imported stash shows its own pins in pin order");
        Assert.IsFalse(target.Listing.IsPinned("x"), "old stash's pin does not survive replacement (G4, G36)");
        CollectionAssert.DoesNotContain(ChipTags(target.Listing), "x");
        CollectionAssert.DoesNotContain(ChipTags(target.Listing), "y");
        CollectionAssert.DoesNotContain(ChipTags(target.Listing), "z");
    }

    [TestMethod]
    public async Task OrganisingPinAndUnpinRespectWholeStashRefusalsReplacementChangingAndStoreErrors()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("pic");
        listed.Stash.Tag(item.Id, "cat");
        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;

        // 1. Refused while a whole-stash act is asked.
        listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
        var refusedPin = await listed.Organising.PinTag(store, "cat");
        Assert.IsFalse(refusedPin.Succeeded);
        StringAssert.Contains(refusedPin.Failure!.Sentence, "#cat");
        StringAssert.Contains(refusedPin.Failure!.Sentence, MoveReasons.InProgress);
        Assert.AreEqual(refusedPin.Failure.Sentence, listed.Notices.Shown[^1].Text);

        var refusedUnpin = await listed.Organising.UnpinTag(store, "cat");
        Assert.IsFalse(refusedUnpin.Succeeded);
        StringAssert.Contains(refusedUnpin.Failure!.Sentence, "#cat");
        StringAssert.Contains(refusedUnpin.Failure!.Sentence, MoveReasons.InProgress);
        listed.Listing.WholeStashActAsked = null;

        // 2. Pin in flight holds Organising.Changing until answered.
        Task<Outcome> inFlight;
        using (listed.Stash.HoldStore())
        {
            inFlight = listed.Organising.PinTag(store, "cat");
            Assert.IsTrue(listed.Organising.Changing, "pin in flight holds Organising.Changing");
        }

        Assert.IsTrue((await inFlight).Succeeded);
        Assert.IsFalse(listed.Organising.Changing);
        CollectionAssert.AreEqual(new[] { ("cat", 1) }, Pinned(listed.Listing));

        // 3. Zero-carrier tag is refused by name and raises a notice without changing pins.
        var missingPin = await listed.Organising.PinTag(store, "ghost");
        Assert.IsFalse(missingPin.Succeeded);
        StringAssert.Contains(missingPin.Failure!.Sentence, "#ghost");
        StringAssert.Contains(listed.Notices.Shown[^1].Text, "#ghost");
        CollectionAssert.AreEqual(new[] { ("cat", 1) }, Pinned(listed.Listing));

        // 4. Store write failure raises a notice naming action, tag, and reason, and keeps store's pins.
        listed.Stash.SqlWhileOpen("CREATE TRIGGER block_unpin BEFORE DELETE ON pinned_tags BEGIN SELECT RAISE(ABORT, 'pins locked'); END");
        var failedUnpin = await listed.Organising.UnpinTag(store, "cat");
        Assert.IsFalse(failedUnpin.Succeeded);
        StringAssert.Contains(failedUnpin.Failure!.Sentence, "#cat");
        StringAssert.Contains(failedUnpin.Failure!.Sentence, "pins locked");
        StringAssert.Contains(listed.Notices.Shown[^1].Text, "#cat");
        StringAssert.Contains(listed.Notices.Shown[^1].Text, "pins locked");
        CollectionAssert.AreEqual(new[] { ("cat", 1) }, Pinned(listed.Listing));

        // 5. Refused by name when asked on a store replaced by Import stash….
        using var replacement = await ListedStash.Open();
        await replacement.Stash.ImportFixture("other", "still.png");
        var archive = replacement.Stash.Outside("replace.imagestash");
        replacement.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await replacement.Transferring.Export(null!)).Succeeded);
        Assert.IsTrue((await listed.ImportStash(archive)).Succeeded);

        var stalePin = await listed.Organising.PinTag(store, "cat");
        Assert.IsFalse(stalePin.Succeeded);
        StringAssert.Contains(stalePin.Failure!.Sentence, "#cat");
        StringAssert.Contains(stalePin.Failure!.Sentence, Listing.ReplacedSinceReason);
        StringAssert.Contains(listed.Notices.Shown[^1].Text, Listing.ReplacedSinceReason);
    }

    [TestMethod]
    public async Task MovePinnedTagUpdatesPinnedOrderDuringSearchGreyChipsAndDeadPlacesWithoutNotice()
    {
        using var listed = await ListedStash.Open();
        var i1 = await listed.Stash.Import("one");
        var i2 = await listed.Stash.Import("two");
        var i3 = await listed.Stash.Import("three");
        listed.Stash.Tag(i1.Id, "alpha");
        listed.Stash.Tag(i1.Id, "other");
        listed.Stash.Tag(i2.Id, "beta");
        listed.Stash.Tag(i3.Id, "gamma");
        listed.Stash.Tag(i3.Id, "dead");
        await listed.Listing.ShowScope(Scope.All);

        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "alpha")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "dead")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "beta")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "gamma")).Succeeded);
        CollectionAssert.AreEqual(new[] { ("alpha", 1), ("dead", 1), ("beta", 1), ("gamma", 1) }, Pinned(listed.Listing));

        // Make #dead a zero-carrier dead pinned place.
        Assert.IsTrue((await listed.Organising.RemoveTagFromAll(store, new TagCount("dead", 1))).Succeeded);
        CollectionAssert.AreEqual(new[] { ("alpha", 1), ("dead", 0), ("beta", 1), ("gamma", 1) }, Pinned(listed.Listing));
        var noticesBefore = listed.Notices.Shown.Count;

        // Move alpha after beta: dead stays in its unmoved slot before beta, no notice raised.
        Assert.IsTrue((await listed.Organising.MovePinnedTag(store, "alpha", "beta", after: true)).Succeeded);
        CollectionAssert.AreEqual(new[] { ("dead", 0), ("beta", 1), ("alpha", 1), ("gamma", 1) }, Pinned(listed.Listing));
        CollectionAssert.AreEqual(new[] { ("other", 1) }, Chips(listed.Listing));
        Assert.HasCount(noticesBefore, listed.Notices.Shown, "successful move raises no notice and offers no Undo");

        // Search active where #gamma and #beta are grey (FilterUnavailable): moving a grey pinned chip works cleanly.
        await listed.Listing.SetQuery("alpha");
        Assert.IsFalse(listed.Listing.CanFilterTag("gamma", searching: true, lit: false));
        Assert.IsTrue((await listed.Organising.MovePinnedTag(store, "gamma", "beta", after: false)).Succeeded);
        CollectionAssert.AreEqual(new[] { ("gamma", 1), ("beta", 1), ("alpha", 1) }, Pinned(listed.Listing));
        Assert.AreEqual("alpha", listed.Listing.Query);
        Assert.IsFalse(listed.Listing.CanFilterTag("gamma", searching: true, lit: false));
        Assert.HasCount(noticesBefore, listed.Notices.Shown);
    }

    [TestMethod]
    public async Task MovePinnedTagRespectsWholeStashRefusalChangingStoreErrorAndStaleStore()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("pic");
        listed.Stash.Tag(item.Id, "alpha");
        listed.Stash.Tag(item.Id, "beta");
        await listed.Listing.ShowScope(Scope.All);
        var store = listed.Listing.Store!;
        Assert.IsTrue((await listed.Organising.PinTag(store, "alpha")).Succeeded);
        Assert.IsTrue((await listed.Organising.PinTag(store, "beta")).Succeeded);

        // 1. Whole-stash act asked refuses and raises notice.
        listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
        var refused = await listed.Organising.MovePinnedTag(store, "beta", "alpha", after: false);
        Assert.IsFalse(refused.Succeeded);
        StringAssert.Contains(refused.Failure!.Sentence, "#beta");
        StringAssert.Contains(refused.Failure.Sentence, MoveReasons.InProgress);
        Assert.AreEqual(refused.Failure.Sentence, listed.Notices.Shown[^1].Text);
        listed.Listing.WholeStashActAsked = null;

        // 2. Move in flight holds Organising.Changing until settled.
        Task<Outcome> inFlight;
        using (listed.Stash.HoldStore())
        {
            inFlight = listed.Organising.MovePinnedTag(store, "beta", "alpha", after: false);
            Assert.IsTrue(listed.Organising.Changing, "move in flight holds Organising.Changing");
        }

        Assert.IsTrue((await inFlight).Succeeded);
        Assert.IsFalse(listed.Organising.Changing);
        CollectionAssert.AreEqual(new[] { ("beta", 1), ("alpha", 1) }, Pinned(listed.Listing));

        // 3. Refusal (missing neighbor) raises notice with Subject = #tag.
        var badNeighbor = await listed.Organising.MovePinnedTag(store, "beta", "ghost", after: true);
        Assert.IsFalse(badNeighbor.Succeeded);
        Assert.AreEqual("#beta", badNeighbor.Failure!.Subject);
        StringAssert.Contains(listed.Notices.Shown[^1].Text, "#beta");
        StringAssert.Contains(listed.Notices.Shown[^1].Text, "#ghost is no longer pinned");

        // 4. Stale store after ImportStash is refused by name.
        using var replacement = await ListedStash.Open();
        await replacement.Stash.ImportFixture("other", "still.png");
        var archive = replacement.Stash.Outside("replace-move.imagestash");
        replacement.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await replacement.Transferring.Export(null!)).Succeeded);
        Assert.IsTrue((await listed.ImportStash(archive)).Succeeded);

        var stale = await listed.Organising.MovePinnedTag(store, "beta", "alpha", after: true);
        Assert.IsFalse(stale.Succeeded);
        Assert.AreEqual("#beta", stale.Failure!.Subject);
        StringAssert.Contains(stale.Failure.Sentence, Listing.ReplacedSinceReason);
        StringAssert.Contains(listed.Notices.Shown[^1].Text, Listing.ReplacedSinceReason);
    }

    private static (string Tag, int Items)[] Pinned(Listing listing) =>
        listing.PinnedChips.Select(chip => (chip.Tag, chip.Items)).ToArray();

    private static (string Tag, int Items)[] Chips(Listing listing) =>
        listing.Chips.Select(chip => (chip.Tag, chip.Items)).ToArray();

    private static string[] ChipTags(Listing listing) =>
        listing.Chips.Select(chip => chip.Tag).ToArray();
}
