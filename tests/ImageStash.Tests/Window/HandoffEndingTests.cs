using Avalonia.Input;
using ImageStash.Capture;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// How every use made from the flyout ends, over the window's listing, its handoff and its hides as production joins
/// them: the flyout's first hide after a copy, a paste kept up or a landed drag-out leaves the next summon on the scope
/// it was left on with no search and that scope's first item, if any, selected alone, as a paste's hide does, unless the
/// person changed the search, the scope or the selection, or opened the preview, since; a failed use, the pinned window
/// and a capture's hide leave it as it was (G1, G10). A drag-out whose drop landed hides the flyout, unless a hold of G2
/// keeps it (G2).
/// </summary>
[TestClass]
public sealed class HandoffEndingTests
{
    [TestMethod]
    [DataRow("Enter with no paste target")]
    [DataRow("Ctrl+C")]
    [DataRow("the item menu's Copy")]
    [DataRow("the preview's Copy")]
    [DataRow("a drag-out that landed")]
    [DataRow("a paste the flyout stayed up through, which copied instead")]
    public async Task AnyUseThenTheFlyoutsHideStartsTheNextSummonCleanInTheScopeItWasLeftOn(string use)
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, bore) = await Searched(listed);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        bool? hid = null;
        switch (use)
        {
            case "Enter with no paste target":
                var enter = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.SearchBox);
                listed.Keys.Released(Key.Enter);
                Assert.AreEqual(KeyAction.Handoff, await enter);
                break;
            case "Ctrl+C":
                Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
                break;
            case "the item menu's Copy":
                Assert.IsTrue((await listed.ItemMenu.Act(ItemMenuAction.Copy, null!, [myCat], null, new PasteHide(() => throw new AssertFailedException("a copy hides nothing (G9)")), _ => { })).Succeeded);
                break;
            case "the preview's Copy":
                Assert.AreEqual(KeyAction.TogglePreview, await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid));
                Assert.AreEqual(myCat.Id, listed.PreviewItem!.Id);
                // The preview's Copy hands over the item it shows, as Preview.Copy does.
                Assert.IsTrue((await listed.Handoff.Copy(null!, [listed.PreviewItem])).Succeeded);
                break;
            case "a drag-out that landed":
                (_, hid) = await listed.DragOut([myCat]);
                Assert.IsTrue(hid, "G2: a drop that landed hides the flyout");
                break;
            case "a paste the flyout stayed up through, which copied instead":
                listed.PasteTarget.FromPress(new ForegroundReading(false, RecordingTarget.Relay));
                listed.Keys.Pressed(Key.Enter);
                var kept = await listed.PasteIntoTarget([myCat]);
                Assert.AreEqual(PasteFallback.EnterHeld, kept.Failure?.Reason, "Enter held past the bound: copied, the flyout up (G8, N3)");
                Assert.IsEmpty(listed.Target.Pasted);
                listed.Keys.Released(Key.Enter);
                break;
        }

        if (hid is null)
        {
            Assert.AreEqual("my", listed.Listing.Query, "the flyout still showing keeps its search until it hides (G1)");
            Assert.AreEqual(Scope.All, listed.Listing.LitChip);
            CollectionAssert.AreEqual(new[] { myCat.Id }, listed.Listing.Selection.ToList());
        }

        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual(Scope.All, listed.Listing.Scope, "G1: keeps the scope it was left on after any use");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
        Assert.AreEqual("", listed.Listing.Query, "no search");
        CollectionAssert.AreEqual(new[] { myDog.Id, myCat.Id, bore.Id }, listed.Listing.Items.Select(item => item.Id).ToList(), "All lists newest-added first (G4)");
        CollectionAssert.AreEqual(new[] { myDog.Id }, listed.Listing.Selection.ToList(), "that scope's first item selected alone");
        Assert.AreEqual(myDog.Id, listed.Listing.Focused);
        Assert.AreEqual(1, await UsesOf(listed, myCat), "one use, recorded once");
        Assert.IsEmpty(listed.Failures);
    }

    [TestMethod]
    [DataRow(Scope.Recent)]
    [DataRow(Scope.Hot)]
    [DataRow(Scope.Favorites)]
    [DataRow(Scope.All)]
    public async Task AUseThenTheFlyoutsHideKeepsEveryScopeAndSelectsItsFirstItemAlone(Scope scope)
    {
        using var listed = await ListedStash.Open();
        var hotItem = await listed.Stash.ImportFixture("hot item", "still.png");
        var favItem = await listed.Stash.ImportFixture("fav item", "photo.jpg");
        var other = await listed.Stash.ImportFixture("my other", "transparent.png");
        foreach (var hoursAgo in new[] { 3, 2, 1 })
        {
            Assert.IsTrue((await listed.Stash.Store!.RecordUses([hotItem], listed.Stash.Clock.Now.AddHours(-hoursAgo))).Succeeded);
        }

        Assert.IsTrue((await listed.Stash.Store!.SetFavorite([favItem], true)).Single().Succeeded);
        await listed.Summon();
        await listed.Listing.ShowScope(scope);
        await listed.Listing.SetQuery("my");
        listed.Listing.Focus(other.Id);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        await listed.HideFlyout();
        await listed.Summon();

        var expectedFirst = scope switch
        {
            Scope.Recent => other.Id,
            Scope.Hot => hotItem.Id,
            Scope.Favorites => favItem.Id,
            _ => other.Id,
        };
        Assert.AreEqual(scope, listed.Listing.Scope, "G1: keeps the scope the person was on");
        Assert.AreEqual(scope, listed.Listing.LitChip);
        Assert.AreEqual("", listed.Listing.Query, "clears the search");
        Assert.AreEqual(expectedFirst, listed.Listing.Items[0].Id, "lists that scope's items");
        CollectionAssert.AreEqual(new[] { expectedFirst }, listed.Listing.Selection.ToList(), "selects that scope's first item alone");
        Assert.AreEqual(expectedFirst, listed.Listing.Focused);
    }

    [TestMethod]
    public async Task AUseFromAnEmptyScopeSearchedElsewhereKeepsThatEmptyScopeWithNoSelection()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("my cat", "still.png");
        await listed.Summon();
        await listed.Listing.ShowScope(Scope.Favorites);
        Assert.IsEmpty(listed.Listing.Items);
        await listed.Listing.SetQuery("my");
        CollectionAssert.AreEqual(new[] { item.Id }, listed.Listing.Items.Select(shown => shown.Id).ToList());

        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope, "G1: keeps Favorites even when it holds no items");
        Assert.AreEqual("", listed.Listing.Query);
        Assert.IsEmpty(listed.Listing.Items);
        Assert.IsEmpty(listed.Listing.Selection);
    }

    [TestMethod]
    [DataRow("a word typed")]
    [DataRow("a scope chosen")]
    [DataRow("a tile selected")]
    [DataRow("the preview opened")]
    public async Task WhatThePersonDidAfterTheCopyKeepsTheWindowAsTheyLeftItAcrossTheHide(string since)
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, _) = await Searched(listed);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);

        switch (since)
        {
            case "a word typed":
                await listed.Listing.SetQuery("my d");
                break;
            case "a scope chosen":
                Assert.AreEqual(KeyAction.ShowFavorites, await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.Grid));
                break;
            case "a tile selected":
                listed.Listing.Focus(myDog.Id);
                break;
            case "the preview opened":
                Assert.AreEqual(KeyAction.TogglePreview, await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid));
                break;
        }

        var (scope, query, selection) = (listed.Listing.Scope, listed.Listing.Query, listed.Listing.Selection.ToList());
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual(scope, listed.Listing.Scope, "G1: as left, one continuing session");
        Assert.AreEqual(query, listed.Listing.Query);
        Assert.AreNotEqual("", listed.Listing.Query, "the search kept");
        CollectionAssert.AreEqual(selection, listed.Listing.Selection.ToList());
        Assert.IsTrue(since != "a tile selected" || selection.SequenceEqual([myDog.Id]));
        Assert.IsTrue(since == "a tile selected" || selection.SequenceEqual([myCat.Id]) || since == "a word typed");
    }

    [TestMethod]
    [DataRow("a copy the clipboard refused")]
    [DataRow("a drag cancelled, or taken by one of the window's own chips")]
    [DataRow("a drag that failed")]
    public async Task AUseThatFailedLeavesTheNextHideAsAnyOther(string failed)
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, _) = await Searched(listed);
        listed.Listing.Toggle(myDog.Id);

        bool? hid = null;
        switch (failed)
        {
            case "a copy the clipboard refused":
                listed.Clipboard.FailNext = RecordingClipboard.Held;
                Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
                break;
            case "a drag cancelled, or taken by one of the window's own chips":
                listed.Clipboard.DragEnds = Outcome<bool>.Of(false);
                (_, hid) = await listed.DragOut(listed.Listing.SelectedItems);
                break;
            case "a drag that failed":
                listed.Clipboard.DragEnds = new Failure("Drag out", "2 items", "the drag could not start");
                (_, hid) = await listed.DragOut(listed.Listing.SelectedItems);
                break;
        }

        Assert.IsNull(hid, "G2: nothing landed, so nothing hides");
        Assert.AreEqual(0, await UsesOf(listed, myCat), "G10: a use that fails records nothing");
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual("my", listed.Listing.Query, "G1: as left");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
        CollectionAssert.AreEquivalent(new[] { myCat.Id, myDog.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task OnlyTheFirstHideAfterAUseStartsCleanAndASummonBeforeItsStoreAnswersIsNotChangedAgain()
    {
        using var listed = await ListedStash.Open();
        var (myCat, _, bore) = await Searched(listed);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);

        // The hide's listing still being read when the person summons and types.
        var hiding = listed.HideFlyout();
        var summoning = listed.Summon();
        await listed.Listing.SetQuery("b");
        await Task.WhenAll(hiding, summoning);
        await listed.Listing.Settle();

        Assert.AreEqual("b", listed.Listing.Query, "what they typed stands");
        CollectionAssert.AreEqual(new[] { bore.Id }, listed.Listing.Items.Select(item => item.Id).ToList());

        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual("b", listed.Listing.Query, "G1: only the first hide after the copy starts clean");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        Assert.AreNotEqual(myCat.Id, listed.Listing.Selection.Single());
    }

    [TestMethod]
    public async Task ASecondHideAfterTheCleanStartKeepsTheSelectionThoughACaptureNowStandsFirst()
    {
        using var listed = await ListedStash.Open();
        var (myCat, _, _) = await Searched(listed, Scope.Recent);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        await listed.HideFlyout();
        await listed.Summon();
        CollectionAssert.AreEqual(new[] { myCat.Id }, listed.Listing.Selection.ToList());
        listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, new Avalonia.PixelRect(100, 50, 30, 20));
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Screenshot.Take();

        await listed.HideFlyout();
        await listed.Summon();

        var shot = (await listed.Stash.All()).MaxBy(item => item.Id)!;
        Assert.AreEqual(shot.Id, listed.Listing.Items[0].Id, "the capture first in Recent (G4)");
        CollectionAssert.AreEqual(new[] { myCat.Id }, listed.Listing.Selection.ToList(), "G1: only the first hide after the copy starts clean; this one leaves the selection");
    }

    [TestMethod]
    public async Task ACapturesHideLeavesTheCleanStartToTheNextHideWhereTheScreenshotComesFirst()
    {
        using var listed = await ListedStash.Open();
        var (myCat, _, bore) = await Searched(listed, Scope.Recent);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        listed.Selection.Answer = new SelectedRegion(RecordingScreen.Primary, new Avalonia.PixelRect(100, 50, 30, 20));
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        await listed.Screenshot.Take();
        CollectionAssert.AreEqual(new[] { "hide", "restore Flyout" }, listed.WindowSteps, "the capture's own hide, put back (G3)");
        await listed.HideFlyout();
        await listed.Summon();

        var shot = (await listed.Stash.All()).MaxBy(item => item.Id)!;
        Assert.AreEqual(Scope.Recent, listed.Listing.Scope, "G1: the hide after the copy, a capture's apart");
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { shot.Id, myCat.Id, bore.Id }, listed.Listing.Items.Select(item => item.Id).ToList(), "G4: the screenshot, never used, newest");
        CollectionAssert.AreEqual(new[] { shot.Id }, listed.Listing.Selection.ToList(), "G1: Recent's first item, the capture that came since");
    }

    [TestMethod]
    [DataRow("a copy")]
    [DataRow("a drag-out that landed")]
    public async Task ThePinnedWindowKeepsItsScopeSearchAndSelectionAfterAUseAndAcrossItsClose(string use)
    {
        using var listed = await ListedStash.Open();
        var (myCat, _, _) = await Searched(listed);
        // Pinned: the paste's hide hides nothing (G2).
        listed.PasteHidesFlyout = false;
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        if (use == "a copy")
        {
            await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        }
        else
        {
            var (dragged, hid) = await listed.DragOut([myCat]);
            Assert.IsTrue(dragged.Succeeded);
            Assert.IsFalse(hid, "pinned, nothing hides or minimises");
        }

        Assert.AreEqual(1, await UsesOf(listed, myCat));
        Assert.AreEqual("my", listed.Listing.Query, "as a paste leaves it");
        await listed.ClosePinned();
        await listed.Summon();

        Assert.AreEqual("my", listed.Listing.Query, "the pinned window stays as it is after every use");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
        CollectionAssert.AreEqual(new[] { myCat.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task AUseFromTheFlyoutThenThePinStartsNothingCleanAtTheNextHide()
    {
        using var listed = await ListedStash.Open();
        var (myCat, _, _) = await Searched(listed);
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);

        listed.Handoff.WindowPinChanged();
        listed.Handoff.WindowPinChanged();
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual("my", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { myCat.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task ALandedDragOutAFlyoutHoldKeptUpWaitsForItsHideToStartClean()
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, bore) = await Searched(listed);
        // A dialog it opened up, or an edit open: the paste's hide keeps the flyout (G2).
        listed.PasteHidesFlyout = false;
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        var (_, hid) = await listed.DragOut([myCat]);

        Assert.IsFalse(hid);
        Assert.AreEqual("my", listed.Listing.Query, "the flyout up keeps its search");
        await listed.HideFlyout();
        await listed.Summon();
        Assert.AreEqual(Scope.All, listed.Listing.Scope, "G1: keeps the scope it was left on");
        Assert.AreEqual("", listed.Listing.Query, "its later hide starts the next summon clean (G1)");
        CollectionAssert.AreEqual(new[] { myDog.Id, myCat.Id, bore.Id }, listed.Listing.Items.Select(item => item.Id).ToList());
        CollectionAssert.AreEqual(new[] { myDog.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task APasteWhoseClipboardWriteFailsAfterItHidTheFlyoutStillEndsTheCopyBeforeIt()
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, bore) = await Searched(listed);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        listed.Clipboard.FailNext = RecordingClipboard.Held;

        var pasted = await listed.Handoff.Paste(null!, [myCat], RecordingTarget.Relay, listed.FlyoutPasteHide());
        await listed.Summon();

        Assert.IsFalse(pasted.Succeeded, "the paste's write failed: nothing pasted, no use (G10)");
        Assert.AreEqual(1, await UsesOf(listed, myCat), "the copy's use alone");
        Assert.AreEqual("", listed.Listing.Query, "G1: the paste's hide was the first hide after the copy");
        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        CollectionAssert.AreEqual(new[] { myDog.Id, myCat.Id, bore.Id }, listed.Listing.Items.Select(item => item.Id).ToList());
        CollectionAssert.AreEqual(new[] { myDog.Id }, listed.Listing.Selection.ToList());
    }

    [TestMethod]
    public async Task ThreeItemsCopiedTogetherLeaveTheScopesFirstItemSelectedAloneAfterTheHide()
    {
        using var listed = await ListedStash.Open();
        var (myCat, myDog, bore) = await Searched(listed);
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.SelectAll();
        Assert.HasCount(3, listed.Listing.Selection);
        listed.Stash.Clock.Now += TimeSpan.FromSeconds(1);

        Assert.AreEqual(KeyAction.Copy, await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid));
        Assert.HasCount(3, listed.Listing.Selection, "the window as it was until it hides");
        await listed.HideFlyout();
        await listed.Summon();

        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        var selected = listed.Listing.Selection.Single();
        Assert.AreEqual(listed.Listing.Items[0].Id, selected, "the scope's first item, alone (G1)");
        Assert.AreEqual(myDog.Id, selected);
        CollectionAssert.Contains(new[] { myCat.Id, myDog.Id, bore.Id }, selected);
    }

    /// <summary>Three pictures, "bore" used a day ago, "my cat" and "my dog" never; <paramref name="scope"/> chosen, "my" typed, "my cat" selected.</summary>
    private static async Task<(StashItem MyCat, StashItem MyDog, StashItem Bore)> Searched(ListedStash listed, Scope scope = Scope.All)
    {
        var bore = await listed.Stash.ImportFixture("bore", "still.png");
        var myCat = await listed.Stash.ImportFixture("my cat", "photo.jpg");
        var myDog = await listed.Stash.ImportFixture("my dog", "transparent.png");
        Assert.IsTrue((await listed.Stash.Store!.RecordUses([bore], listed.Stash.Clock.Now.AddDays(-1))).Succeeded);
        await listed.Summon();
        await listed.Listing.ShowScope(scope);
        await listed.Listing.SetQuery("my");
        CollectionAssert.AreEqual(new[] { myDog.Id, myCat.Id }, listed.Listing.Items.Select(item => item.Id).ToList());
        listed.Listing.Focus(myCat.Id);
        return (myCat, myDog, bore);
    }

    private static async Task<int> UsesOf(ListedStash listed, StashItem item) => (await listed.Stash.Store!.UseHistory(item.Id)).Value!.Count;
}
