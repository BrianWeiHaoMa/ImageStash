using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Untagged in the listing (G4, G5, G8, G12, G17, G31, G36): one derived filter beside the search, never a tag or a
/// query word and never stored; narrows with typed words; lists the chosen scope's untagged items first with the rest
/// after <see cref="Listing.ElsewhereStart"/>; drops newly tagged items at once while keeping the person's place;
/// shows the no-match state naming Untagged (and the empty stash over an empty stash); disables unlit tag chips while
/// keeping lit chips and drops live; waits pending keys and counts as the person's change immediately; and carries the
/// stash-wide count <see cref="Listing.UntaggedCount"/> through the listing's one store read.
/// </summary>
[TestClass]
public sealed class ListingUntaggedTests
{
    [TestMethod]
    public async Task UntaggedIsNeverATagNeverAQueryWordAndWritesNothingToTheStore()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bare = await stash.Import("bare");
        var tagged = await stash.Import("real tag");
        stash.Tag(tagged.Id, "untagged");
        await listed.Listing.ShowScope(Scope.All);
        var versionBefore = stash.Store!.ListingVersion;

        await listed.Listing.SetUntaggedOnly(true);

        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed), "the item carrying the real tag 'untagged' is omitted");
        Assert.AreEqual("", listed.Listing.Query, "Untagged is never put in the query");
        Assert.IsEmpty(listed.Listing.LitTags, "LitTags never names Untagged");
        Assert.AreEqual(versionBefore, stash.Store.ListingVersion, "turning Untagged on writes nothing to the store");

        await listed.Listing.SetUntaggedOnly(false);
        Assert.AreEqual(versionBefore, stash.Store.ListingVersion, "turning Untagged off writes nothing to the store");

        await listed.Listing.SetQuery("untagged");
        CollectionAssert.AreEqual(new[] { tagged.Id }, Ids(listed), "with Untagged off, typing 'untagged' finds the real tag");
        CollectionAssert.AreEqual(new[] { "untagged" }, listed.Listing.LitTags.ToList());
    }

    [TestMethod]
    public async Task UntaggedNarrowsWithTypedWordsAndStaysOnWhenTheWordsAreEditedAway()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bareCat = await stash.Import("cat bare");
        var bareDog = await stash.Import("dog bare");
        var taggedCat = await stash.Import("cat tagged");
        stash.Tag(taggedCat.Id, "funny");
        await stash.Store!.RecordUses([taggedCat], stash.Clock.Now);
        await listed.Listing.ShowScope(Scope.Recent);

        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("cat");

        CollectionAssert.AreEqual(new[] { bareCat.Id }, Ids(listed), "only the untagged match appears, no tagged match in scope or elsewhere");
        Assert.IsTrue(listed.Listing.UntaggedOnly);

        await listed.Listing.SetQuery("");

        Assert.IsTrue(listed.Listing.UntaggedOnly, "editing the box back to empty leaves Untagged on");
        CollectionAssert.AreEqual(new[] { bareDog.Id, bareCat.Id }, Ids(listed), "every untagged item is listed again");
    }

    [TestMethod]
    public async Task UntaggedListsTheChosenScopesItemsFirstThenElsewhereAndOneListInAllOrWholeStash()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var recentBare = await stash.Import("recent bare");
        stash.Clock.Now = stash.Clock.Now.AddSeconds(1);
        var unusedBare = await stash.Import("unused bare");
        var recentTagged = await stash.Import("recent tagged");
        stash.Tag(recentTagged.Id, "meme");
        await stash.Store!.RecordUses([recentBare, recentTagged], stash.Clock.Now.AddSeconds(2));
        await listed.Listing.ShowScope(Scope.Recent);

        await listed.Listing.SetUntaggedOnly(true);

        CollectionAssert.AreEqual(new[] { recentBare.Id, unusedBare.Id }, Ids(listed));
        Assert.AreEqual((1, 1), (listed.Listing.ElsewhereStart, listed.Listing.ElsewhereCount));
        Assert.AreEqual(Scope.Recent, listed.Listing.LitChip);
        CollectionAssert.AreEqual(new[] { recentBare.Id }, listed.Listing.Selection.ToList());

        await listed.Listing.SetUntaggedOnly(false);
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetUntaggedOnly(true);

        CollectionAssert.AreEqual(new[] { recentBare.Id, unusedBare.Id }, Ids(listed), "All lists in search order: used before unused");
        Assert.IsNull(listed.Listing.ElsewhereStart);
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);

        listed.Settings.Change(settings => settings with { SearchLooksIn = SearchLooksIn.WholeStash });
        await listed.Listing.SetUntaggedOnly(false);
        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.SetUntaggedOnly(true);

        CollectionAssert.AreEqual(new[] { recentBare.Id, unusedBare.Id }, Ids(listed));
        Assert.IsNull(listed.Listing.ElsewhereStart, "WholeStash search gives one list");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
    }

    [TestMethod]
    public async Task TaggingUnderUntaggedRemovesItemsAtOnceKeepingPlaceEvenOnRecentAndRemovingLastTagOrUndoingDeleteBringsThemBack()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var items = new List<StashItem>();
        for (var i = 1; i <= 5; i++)
        {
            stash.Clock.Now = stash.Clock.Now.AddSeconds(1);
            items.Add(await stash.Import($"pic {i}"));
        }

        // Put all five on Recent so held order would apply if Untagged did not bypass it.
        foreach (var item in items)
        {
            stash.Clock.Now = stash.Clock.Now.AddSeconds(1);
            await stash.Store!.RecordUses([item], stash.Clock.Now);
        }

        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.SetUntaggedOnly(true);
        // Listed order is pic 5, pic 4, pic 3, pic 2, pic 1 (latest use first).
        var initial = Ids(listed);
        Assert.HasCount(5, initial);

        var third = listed.Listing.Items[2];
        var fourth = listed.Listing.Items[3];
        listed.Listing.Focus(third.Id);
        var resetsBefore = listed.Listing.FirstItemSelections;

        await listed.Organising.AddTag([third], "funny");
        await listed.Listing.Settle();

        Assert.HasCount(4, listed.Listing.Items, "tagged item leaves immediately even on Recent");
        Assert.DoesNotContain(third.Id, Ids(listed));
        CollectionAssert.AreEqual(new[] { fourth.Id }, listed.Listing.Selection.ToList(), "selection moves to the item that took its place");
        Assert.AreEqual(resetsBefore, listed.Listing.FirstItemSelections, "grid does not jump to the first row");

        // Tag two selected items together: both leave at once.
        var pair = new[] { listed.Listing.Items[0], listed.Listing.Items[1] };
        listed.Listing.Select([pair[0].Id, pair[1].Id], pair[0].Id);
        await listed.Organising.AddTag(pair, "funny");
        await listed.Listing.Settle();

        Assert.HasCount(2, listed.Listing.Items);
        Assert.DoesNotContain(pair[0].Id, Ids(listed));
        Assert.DoesNotContain(pair[1].Id, Ids(listed));

        // Taking the tag off again brings the item back.
        await listed.Organising.RemoveTag([third], "funny");
        await listed.Listing.Settle();

        Assert.Contains(third.Id, Ids(listed));

        // Delete + Undo brings an untagged item back into the list.
        var doomed = listed.Listing.Items[0];
        await listed.Deletion.Delete([doomed]);
        await listed.Listing.Settle();
        Assert.DoesNotContain(doomed.Id, Ids(listed));

        await listed.Notices.Undo(listed.Notices.Shown.Last());
        await listed.Listing.Settle();
        Assert.Contains(doomed.Id, Ids(listed));
    }

    [TestMethod]
    public async Task NothingListedUnderUntaggedNamesUntaggedAndWordsAndAnEmptyStashStillReadsAsEmptyStash()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var tagged = await stash.Import("only tagged");
        stash.Tag(tagged.Id, "meme");
        var shown = EmptyStashShown.Over(listed);
        await listed.Listing.ShowScope(Scope.Recent);
        shown.ShowListing();

        await listed.Listing.SetUntaggedOnly(true);
        shown.ShowListing();

        Assert.IsTrue(listed.Listing.NoMatch);
        Assert.IsFalse(listed.Listing.IsEmptyStash);
        var noMatchLines = shown.ReadLines();
        Assert.IsTrue(noMatchLines.Any(line => line.Contains(Listing.UntaggedLabel, StringComparison.Ordinal)),
            $"expected '{Listing.UntaggedLabel}' in: {string.Join(" | ", noMatchLines)}");

        await listed.Listing.SetQuery("walrus");
        shown.ShowListing();

        var withWordLines = shown.ReadLines();
        Assert.IsTrue(withWordLines.Any(line => line.Contains(Listing.UntaggedLabel, StringComparison.Ordinal) && line.Contains("walrus", StringComparison.Ordinal)),
            $"expected '{Listing.UntaggedLabel}' and 'walrus' in: {string.Join(" | ", withWordLines)}");

        // Deleting the stash's last picture under Untagged shows the empty stash (G2), not no-match.
        await listed.Listing.SetQuery("");
        await listed.Deletion.Delete([tagged]);
        await listed.Listing.Settle();
        shown.ShowListing();

        Assert.IsTrue(listed.Listing.IsEmptyStash, "empty stash shows as the empty stash even with Untagged on (G2)");
        Assert.IsFalse(listed.Listing.NoMatch);
        Assert.IsTrue(shown.Showing, "StashStateView draws the empty stash heading");
    }

    [TestMethod]
    public async Task UnderUntaggedUnlitTagChipsCannotFilterWhileLitChipsStillClearAndDropsStillTag()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bare = await stash.Import("bare");
        var cat = await stash.Import("cat");
        stash.Tag(cat.Id, "funny");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetUntaggedOnly(true);

        Assert.IsFalse(listed.Listing.CanFilterTag("funny", searching: false, lit: false), "unlit chip cannot filter under Untagged");
        await listed.Listing.ChooseTag("funny");
        Assert.AreEqual("", listed.Listing.Query, "clicking an unlit tag chip does nothing");
        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed));

        // Typing a tag word lights its chip; clicking that lit chip removes the word while leaving Untagged on.
        await listed.Listing.SetQuery("funny");
        Assert.IsTrue(listed.Listing.CanFilterTag("funny", searching: true, lit: true), "lit chip can still remove its word");
        await listed.Listing.ChooseTag("funny");
        Assert.AreEqual("", listed.Listing.Query);
        Assert.IsTrue(listed.Listing.UntaggedOnly);
        CollectionAssert.AreEqual(new[] { bare.Id }, Ids(listed));

        // Dropping an untagged tile onto a tag chip tags it and removes it from the list.
        await listed.Organising.AddTag([bare], "funny");
        await listed.Listing.Settle();
        Assert.IsEmpty(listed.Listing.Items);
    }

    [TestMethod]
    public async Task EnterPressedJustAfterTurningUntaggedOnWaitsForUntaggedRowsAndCountsAsPersonsChangeImmediately()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var tagged = await stash.ImportFixture("tagged newer", "still.png");
        stash.Tag(tagged.Id, "meme");
        var bare = await stash.ImportFixture("bare older", "photo.jpg");
        await stash.Store!.RecordUses([tagged], stash.Clock.Now.AddSeconds(5));
        await listed.Listing.ShowScope(Scope.Recent);
        CollectionAssert.AreEqual(new[] { tagged.Id }, listed.Listing.Selection.ToList());

        var changesBefore = listed.Listing.PersonsChanges;
        Task turning, handing;
        using (stash.HoldStore())
        {
            turning = listed.Listing.SetUntaggedOnly(true);
            Assert.IsFalse(listed.Listing.Settled, "Untagged rows have not arrived yet");
            Assert.AreEqual(changesBefore + 1, listed.Listing.PersonsChanges, "turning Untagged on counts as the person's change immediately");
            listed.Keys.Released(Key.Enter);
            handing = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
            listed.Keys.Released(Key.Enter);
        }

        await Task.WhenAll(turning, handing);

        CollectionAssert.AreEqual(new[] { bare.Id }, listed.Clipboard.LastWritten.ToList(), "Enter acted on the Untagged list, not the prior list (G8)");

        var changesBeforeOff = listed.Listing.PersonsChanges;
        Task turningOff;
        using (stash.HoldStore())
        {
            turningOff = listed.Listing.SetUntaggedOnly(false);
            Assert.AreEqual(changesBeforeOff + 1, listed.Listing.PersonsChanges, "turning Untagged off counts as the person's change immediately");
        }

        await turningOff;
    }

    [TestMethod]
    public async Task UntaggedCountIsStashWideUpdatesOnTagAndImportAndStaysStaleAfterAFailedRead()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var stash = listed.Stash;
        var bare = await stash.Import("bare");
        var tagged = await stash.Import("tagged");
        stash.Tag(tagged.Id, "reaction");
        await stash.Store!.RecordUses([tagged], stash.Clock.Now);

        await listed.Listing.ShowScope(Scope.Recent);
        await listed.Listing.SetQuery("tagged");

        Assert.AreEqual(1, listed.Listing.UntaggedCount, "N is stash-wide even when Recent search lists no untagged item");

        // Prepared import adds an untagged item (no lit tag chip) and applies N through ApplyListingTags.
        await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("transparent.png")]));
        await listed.Listing.Settle();
        Assert.AreEqual(2, listed.Listing.UntaggedCount);

        // Tagging an item lowers N at that refresh.
        await listed.Organising.AddTag([bare], "reaction");
        await listed.Listing.Settle();
        Assert.AreEqual(1, listed.Listing.UntaggedCount);

        // A failed read keeps N stale instead of resetting it to 0.
        using (stash.HoldStore())
        {
            await listed.Listing.Refresh();
        }

        Assert.IsNotEmpty(listed.Failures);
        Assert.AreEqual(1, listed.Listing.UntaggedCount, "a failed read never replaces N with an unread 0");
    }

    [TestMethod]
    public async Task WhenUntaggedRowsCannotBeReadKeysRefuseToActOnPriorRowsAndAnEmptyScopeIsNotNoMatch()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var stash = listed.Stash;
        await stash.ImportFixture("bare one", "still.png");
        await stash.ImportFixture("bare two", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);

        using (stash.HoldStore())
        {
            await listed.Listing.SetUntaggedOnly(true);
        }

        Assert.IsNotEmpty(listed.Failures, "Untagged rows could not be read");
        Assert.IsTrue(listed.Listing.UntaggedOnly);
        Assert.IsFalse(listed.Listing.ShowsRequestedView, "the prior All rows are not Untagged's view");

        await listed.Press(Key.Down, KeyModifiers.None, KeyPlace.Grid);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);

        Assert.IsEmpty(listed.Clipboard.Written, "prior rows are not copied when Untagged's read failed (G8)");
        StringAssert.Contains(listed.Notices.Shown.Last().Text, "the requested list could not be read");

        // On an empty Recent scope, a failed Untagged load does not show a false no-match state.
        await listed.Listing.SetUntaggedOnly(false);
        await listed.Listing.ShowScope(Scope.Recent);
        Assert.IsEmpty(listed.Listing.Items);

        using (stash.HoldStore())
        {
            await listed.Listing.SetUntaggedOnly(true);
        }

        Assert.IsFalse(listed.Listing.NoMatch, "a failed load over empty Recent is not a no-match state");
    }

    [TestMethod]
    public async Task TogglingUntaggedKeepsUnfilteredChipPlacesAndDisjointNoMatchStateKey()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var a = await stash.Import("one");
        var b = await stash.Import("two");
        stash.Tag(a.Id, "alpha");
        stash.Tag(b.Id, "beta");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("alpha");
        await listed.Listing.ChooseTag("alpha");
        CollectionAssert.AreEqual(new[] { "alpha", "beta" }, listed.Listing.Chips.Select(c => c.Tag).ToList(), "removing the last lit chip restores the unfiltered row");

        await listed.Listing.SetUntaggedOnly(true);

        CollectionAssert.AreEqual(new[] { "alpha", "beta" }, listed.Listing.Chips.Select(c => c.Tag).ToList(), "toggling Untagged keeps the unfiltered chip places for drops (G5)");

        // No-match key for plain query "untagged walrus" differs from Untagged + "walrus".
        await listed.Listing.SetQuery("walrus");
        var untaggedKey = StashStateView.Key(listed.Listing);
        await listed.Listing.SetUntaggedOnly(false);
        await listed.Listing.SetQuery("untagged walrus");
        var plainKey = StashStateView.Key(listed.Listing);

        Assert.AreNotEqual(untaggedKey, plainKey, "plain query 'untagged walrus' and Untagged + 'walrus' have distinct state-view keys");
    }

    [TestMethod]
    public async Task TurningUntaggedOffWithATypedQueryRestoresNarrowingChipsAndAppliesPinnedChipClickDuringReload()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var bareCat = await stash.Import("cat bare");
        var memeCat = await stash.Import("cat meme");
        var funnyCat = await stash.Import("cat funny");
        var memeDog = await stash.Import("dog other");
        stash.Tag(memeCat.Id, "meme");
        stash.Tag(memeCat.Id, "favpin");
        stash.Tag(funnyCat.Id, "funny");
        stash.Tag(memeDog.Id, "meme");
        Assert.IsTrue((await stash.Store!.PinTag("favpin")).Succeeded);
        await listed.Listing.ShowScope(Scope.All);

        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetQuery("cat");

        CollectionAssert.AreEqual(new[] { bareCat.Id }, Ids(listed));
        Assert.IsEmpty(listed.Listing.Chips, "untagged matches carry no narrowing tags");
        Assert.IsFalse(listed.Listing.CanFilterTag("favpin", searching: true, lit: false),
            "G5: while Untagged is on, no unlit tag chip is available for filtering");
        await listed.Listing.ChooseTag("favpin");
        Assert.AreEqual("cat", listed.Listing.Query, "clicking an unlit pinned chip while Untagged is on adds nothing");

        // Turning Untagged off must clear TagChipOrder's cached empty typed row and stale matchedQuery.
        await listed.Listing.SetUntaggedOnly(false);
        CollectionAssert.AreEquivalent(new[] { "meme", "funny" }, listed.Listing.Chips.Select(c => c.Tag).ToList(),
            "narrowing tag chips are restored once Untagged turns off");

        // Repeat and click the live pinned chip while the reload off Untagged is still pending.
        await listed.Listing.SetUntaggedOnly(true);
        Assert.IsFalse(listed.Listing.CanFilterTag("favpin", searching: true, lit: false));
        var reload = listed.Listing.SetUntaggedOnly(false);
        Assert.IsTrue(listed.Listing.CanFilterTag("favpin", searching: true, lit: false),
            "cleared matchedQuery lets a live pinned chip queue while reload is pending");
        var pick = listed.Listing.ChooseTag("favpin");
        await Task.WhenAll(reload, pick);
        await listed.Listing.Settle();

        Assert.AreEqual("cat favpin", listed.Listing.Query, "pinned-chip click during reload was applied");
        CollectionAssert.AreEqual(new[] { memeCat.Id }, Ids(listed));
    }

    [TestMethod]
    public async Task TogglingUntaggedOnAndOffPreservesDeadPinnedPlaceInUnfilteredRow()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("solo");
        listed.Stash.Tag(item.Id, "solo");
        Assert.IsTrue((await listed.Stash.Store!.PinTag("solo")).Succeeded);
        await listed.Listing.ShowScope(Scope.All);
        Assert.IsTrue((await listed.Organising.RemoveTag([item], "solo")).Succeeded);
        Assert.HasCount(1, listed.Listing.PinnedChips);
        Assert.AreEqual(0, listed.Listing.PinnedChips[0].Items);

        await listed.Listing.SetUntaggedOnly(true);
        await listed.Listing.SetUntaggedOnly(false);

        Assert.HasCount(1, listed.Listing.PinnedChips, "dead pinned place stays held across Untagged round trip (G4)");
        Assert.AreEqual(("solo", 0), (listed.Listing.PinnedChips[0].Tag, listed.Listing.PinnedChips[0].Items));
    }

    private static List<long> Ids(ListedStash listed) => listed.Listing.Items.Select(item => item.Id).ToList();
}
