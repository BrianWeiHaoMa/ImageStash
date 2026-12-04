using Avalonia.Input;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// What an import's end shows (G12), through the window's import and listing as the window wires them, each batch held
/// back by a dropped picture whose bytes the check releases: a person who, since their act began the import, changed the
/// search, the scope or the selection, or opened the preview, finds them kept over what the stash now holds (G5) and the
/// notice offering Show; anyone else finds the search cleared and All with the new items first and selected, or, when
/// the import added none, the items its files already were in the stash as. Only the person's acts count, and from the
/// act on: an earlier import's end, a summon and a paste's clean start are the window's own.
/// </summary>
[TestClass]
public sealed class ImportEndTests
{
    [TestMethod]
    public async Task TwoDropsInARowWithNothingTouchedEachEndOnAllWithTheirOwnItemsSelectedASummonBetweenCountingForNothing()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("older", "still.png");
        await listed.Listing.SetQuery("older");
        var first = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var second = new HeldBackFile(MediaFixtures.Path("photo.jpg"));

        var firstRunning = listed.Import.Drop(first.Drop);
        var secondRunning = listed.Import.Drop(second.Drop);
        await listed.Summon();
        first.Release();
        var firstAdded = (await firstRunning).Single().Item!;

        AssertShown(listed, [firstAdded.Id], "the first ends as if nothing was touched: its earlier search was typed before the drop");
        Assert.IsNull(listed.Notices.Shown.Single().Button, "and its notice offers no Show");

        second.Release();
        var secondAdded = (await secondRunning).Single().Item!;

        AssertShown(listed, [secondAdded.Id], "the first's end is the window's, not the person's: the second shows its own (G12)");
        Assert.IsTrue(listed.Notices.Shown.All(notice => notice.Button is null));
        Assert.IsEmpty(listed.Failures);
    }

    [TestMethod]
    public async Task ASearchTypedAfterTheSecondDropIsKeptAtBothEndsOneTypedBeforeItIsClearedAtTheSecondsEnd()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("older", "still.png");
        var first = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var second = new HeldBackFile(MediaFixtures.Path("photo.jpg"));
        var firstRunning = listed.Import.Drop(first.Drop);
        var secondRunning = listed.Import.Drop(second.Drop);

        await listed.Listing.SetQuery("old");
        first.Release();
        await firstRunning;
        Assert.AreEqual("old", listed.Listing.Query, "kept at the first's end");
        second.Release();
        await secondRunning;

        Assert.AreEqual("old", listed.Listing.Query, "the second's count began at its drop, not at its turn: the search typed after it stays (G12)");
        Assert.IsTrue(listed.Notices.Shown.All(notice => notice.Button?.Label == ImportEnd.Show), "both notices offer Show");

        var third = new HeldBackFile(MediaFixtures.Path("animated.gif"));
        var fourth = new HeldBackFile(MediaFixtures.Path("animated.webp"));
        var thirdRunning = listed.Import.Drop(third.Drop);
        await listed.Listing.SetQuery("ol");
        var fourthRunning = listed.Import.Drop(fourth.Drop);
        third.Release();
        await thirdRunning;
        fourth.Release();
        var fourthAdded = (await fourthRunning).Single().Item!;

        AssertShown(listed, [fourthAdded.Id], "a search typed before the fourth drop is not a change since it began");
    }

    [TestMethod]
    [DataRow("an arrow")]
    [DataRow("a page key")]
    [DataRow("a click")]
    [DataRow("a scope chip")]
    [DataRow("a scope key")]
    [DataRow("a tag chip")]
    [DataRow("Space")]
    public async Task EachActAloneLeavesTheWindowAsThePersonLeftItAndTheNoticeOffersShow(string act)
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        var newer = await listed.Stash.ImportFixture("newer", "animated.gif");
        listed.Stash.Tag(older.Id, "cat");
        await listed.Organising.ToggleFavorite([older]);
        await listed.Listing.ShowScope(Scope.All);
        Assert.AreEqual(newer.Id, listed.Listing.Focused);
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);

        switch (act)
        {
            case "an arrow":
                // Right, as the grid's keys move the selection (PendingQueryKeys).
                listed.Listing.MoveFocus(Direction.Right, []);
                break;
            case "a page key":
                await listed.Press(Key.PageDown, KeyModifiers.None, KeyPlace.Grid);
                Assert.AreEqual(older.Id, listed.Listing.Focused);
                break;
            case "a click":
                listed.Listing.Focus(older.Id);
                break;
            case "a scope chip":
                await listed.Listing.ShowScope(Scope.Favorites);
                break;
            case "a scope key":
                await listed.Press(Key.D3, KeyModifiers.Control, KeyPlace.SearchBox);
                break;
            case "a tag chip":
                await listed.Listing.ChooseTag("cat");
                break;
            case "Space":
                Assert.AreEqual(KeyAction.TogglePreview, await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid));
                break;
        }

        var left = (listed.Listing.Query, listed.Listing.LitChip, listed.Listing.Focused, listed.PreviewOpen);
        var selected = listed.Listing.Selection.ToList();
        held.Release();
        var added = (await running).Single().Item!;

        Assert.AreEqual(left, (listed.Listing.Query, listed.Listing.LitChip, listed.Listing.Focused, listed.PreviewOpen), $"{act} alone keeps search, scope, focus and preview (G12)");
        CollectionAssert.AreEquivalent(selected, listed.Listing.Selection.ToList(), "and the selection");
        Assert.DoesNotContain(added.Id, listed.Listing.Selection.ToList());
        var notice = listed.Notices.Shown.Single();
        Assert.AreEqual(ImportEnd.Show, notice.Button?.Label, "its notice offers Show");
        Assert.AreEqual("Undo", notice.UndoLabel, "beside its Undo");
        Assert.IsEmpty(listed.Failures);
    }

    [TestMethod]
    public async Task TheKeptWindowListsWhatTheStashNowHoldsTheNewItemAtAllsHeadUnselected()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        var newer = await listed.Stash.ImportFixture("newer", "animated.gif");
        await listed.Listing.ShowScope(Scope.All);
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);
        listed.Listing.Focus(older.Id);

        held.Release();
        var added = (await running).Single().Item!;

        CollectionAssert.AreEqual(new[] { added.Id, newer.Id, older.Id }, listed.Listing.Items.Select(item => item.Id).ToList(), "All lists the new item at its head (G4)");
        CollectionAssert.AreEqual(new[] { older.Id }, listed.Listing.Selection.ToList(), "the selection where the person put it");
        Assert.AreEqual(older.Id, listed.Listing.Focused);
    }

    [TestMethod]
    public async Task AnImportThatLeavesAnEmptyQueryAndAllInPlaceKeepsTheUnfilteredRow()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("one", "still.png");
        var dog = await listed.Stash.ImportFixture("two", "photo.jpg");
        listed.Stash.Tag(cat.Id, "cat");
        listed.Stash.Tag(dog.Id, "dog");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("cat");
        await listed.Listing.ChooseTag("cat");
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { "cat", "dog" }, listed.Listing.Chips.Select(chip => chip.Tag).ToArray());

        var imported = await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("transparent.png")]));

        Assert.AreEqual(Scope.All, listed.Listing.Scope);
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { "cat", "dog" }, listed.Listing.Chips.Select(chip => chip.Tag).ToArray());
        Assert.AreEqual(imported.Single().Item!.Id, listed.Listing.Focused);
    }

    [TestMethod]
    public async Task AChipClickedBeforeTheDropDoesNotCountAsMovingOnWhileTheImportRuns()
    {
        using var listed = await ListedStash.Open();
        var carrier = await listed.Stash.ImportFixture("carrier", "still.png");
        Assert.IsTrue((await listed.Stash.Store!.AddTag([carrier], "cat dog")).Single().Succeeded);
        var listing = listed.Listing;
        await listing.ShowScope(Scope.All);
        var file = new HeldBackFile(MediaFixtures.Path("photo.jpg"));
        Task cat, dog;
        Task<IReadOnlyList<ImportedFile>> importing;
        using (listed.Stash.HoldStore())
        {
            cat = listing.ChooseTag("cat");
            dog = listing.ChooseTag("dog");
            CollectionAssert.AreEqual(new[] { "cat" }, listing.LitTags.ToArray(), "only cat is lit when the file is dropped");
            importing = listed.Import.Drop(file.Drop);
        }

        try
        {
            await Task.WhenAll(cat, dog);
            Assert.AreEqual("cat dog", listing.Query);
        }
        finally
        {
            file.Release();
        }

        var item = (await importing).Single().Item!;
        Assert.AreEqual("", listing.Query, "the import selects its result when the person did not move on after dropping");
        Assert.AreEqual(item.Id, listing.Focused);
        CollectionAssert.AreEqual(new[] { "cat" }, item.Tags.ToArray(), "the drop uses the tags lit at the drop");
    }

    [TestMethod]
    public async Task AKeptSearchListsANewItemAndAnItemJustTaggedThatMatchItTheSelectionStaying()
    {
        using var listed = await ListedStash.Open();
        var held = await listed.Stash.ImportFixture("held", "still.png");
        var cat = await listed.Stash.ImportFixture("cat one", "animated.gif");
        var other = await listed.Stash.ImportFixture("cat three", "animated.webp");
        listed.Stash.Tag(cat.Id, "cat");
        await listed.Listing.Refresh();
        await listed.Listing.ChooseTag("cat");
        Assert.AreEqual(other.Id, listed.Listing.Focused, "the newest match first");
        var arriving = new HeldBackFile(MediaFixtures.Path("transparent.png"), "cat two.png");
        var again = new HeldBackFile(MediaFixtures.Path("still.png"));
        var running = listed.Import.Drop(new([arriving.Item, again.Item], false, false, []));
        listed.Listing.Focus(cat.Id);

        arriving.Release();
        again.Release();
        var results = await running;

        var added = results.Single(file => file.Result == ImportResultKind.Added).Item!;
        Assert.AreEqual("cat", listed.Listing.Query.Trim(), "the search kept");
        CollectionAssert.AreEquivalent(new[] { added.Id, held.Id, cat.Id, other.Id }, listed.Listing.Items.Select(item => item.Id).ToList(),
            "its matches as the stash now holds them: the new picture, and the one the lit chip just tagged (G5, G11)");
        CollectionAssert.AreEqual(new[] { cat.Id }, listed.Listing.Selection.ToList(), "the selection stays");
    }

    [TestMethod]
    public async Task AnImportThatAddedNoneSelectsEachItemItsFilesAlreadyWereInTheStashAsOnceEach()
    {
        using var listed = await ListedStash.Open();
        var still = await listed.Stash.ImportFixture("still", "still.png");
        await listed.Stash.ImportFixture("between", "transparent.png");
        var gif = await listed.Stash.ImportFixture("gif", "animated.gif");
        await listed.Stash.ImportFixture("newest", "photo.jpg");
        await listed.Listing.SetQuery("newest");

        await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("still.png"), MediaFixtures.Path("animated.gif"), MediaFixtures.Path("still.png")]));

        Assert.AreEqual("", listed.Listing.Query);
        Assert.AreEqual(Scope.All, listed.Listing.LitChip);
        CollectionAssert.AreEquivalent(new[] { still.Id, gif.Id }, listed.Listing.Selection.ToList(), "the items its files already were (G12)");
        Assert.AreEqual(gif.Id, listed.Listing.Focused, "the first of them in All's order focused, so it is brought into view");

        var some = await listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("still.png"), MediaFixtures.Path("animated.webp")]));
        var added = some.Single(file => file.Result == ImportResultKind.Added).Item!;
        CollectionAssert.AreEqual(new[] { added.Id }, listed.Listing.Selection.ToList(), "one that added any selects only what it added");

        await listed.Listing.SetQuery("newest");
        await listed.Import.Drop(ListedStash.Contents([listed.Stash.Source("clip.mp4", TestStash.Bytes(1))]));
        Assert.AreEqual(("", Scope.All), (listed.Listing.Query, listed.Listing.LitChip), "one that added and found none still ends on All, the search cleared");
    }

    [TestMethod]
    public async Task APersonWhoTouchedNothingFindsThePreviewOpenedBeforeTheDropClosedAndTheNewItemSelected()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid);
        Assert.IsTrue(listed.PreviewOpen);
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);

        held.Release();
        var added = (await running).Single().Item!;

        Assert.IsFalse(listed.PreviewOpen, "the preview closed, as an import's end closes it (G12)");
        AssertShown(listed, [added.Id], "the new item selected");
        Assert.AreNotEqual(older.Id, listed.Listing.Focused);
    }

    [TestMethod]
    public async Task AnImportEndingInAHiddenFlyoutShowsItsItemsWhichTheSummonCutsToTheFirst()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("older", "still.png");
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var also = new HeldBackFile(MediaFixtures.Path("photo.jpg"));
        var running = listed.Import.Drop(new([held.Item, also.Item], false, false, []));
        listed.WindowShowing.Seen(visible: false, minimised: false);

        held.Release();
        also.Release();
        var added = (await running).Select(file => file.Item!.Id).ToList();

        AssertShown(listed, added, "a hide is no change of the person's: hidden, it ends as before (G12)");
        listed.WindowShowing.Seen(visible: true, minimised: false);
        await listed.Summon();
        CollectionAssert.AreEqual(new[] { listed.Listing.Items[0].Id }, listed.Listing.Selection.ToList(), "the summon keeps the first alone (G1)");
    }

    [TestMethod]
    public async Task APastesCleanStartWhileTheImportRunsIsTheWindowsOwn()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("older");
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);
        var pasted = await listed.PasteIntoTarget([older]);
        Assert.IsTrue(pasted.Succeeded, pasted.Failure?.Sentence);
        Assert.AreEqual((Scope.Favorites, ""), (listed.Listing.Scope, listed.Listing.Query), "the hidden flyout starts clean in its scope with no search");

        held.Release();
        var added = (await running).Single().Item!;

        AssertShown(listed, [added.Id], "the paste's clean start is not the person's change (G1, G12)");
    }

    [TestMethod]
    public async Task AClickOnTheTileAlreadyAloneSelectedOrAnArrowAtTheGridsEndIsNoChange()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        var newer = await listed.Stash.ImportFixture("newer", "animated.gif");
        await listed.Listing.ShowScope(Scope.All);
        Assert.AreEqual(newer.Id, listed.Listing.Focused);
        var held = new HeldBackFile(MediaFixtures.Path("transparent.png"));
        var running = listed.Import.Drop(held.Drop);

        listed.Listing.Focus(newer.Id);
        listed.Listing.MoveFocus(Direction.Left, []);
        held.Release();
        var added = (await running).Single().Item!;

        AssertShown(listed, [added.Id], "the selection never changed: the import shows its result (G12)");
        Assert.AreNotEqual(older.Id, listed.Listing.Focused);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AClickDuringTheFinalAllReadKeepsTheOlderTileAndItsView(bool search)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var older = await listed.Stash.ImportFixture("cat older", "still.png");
        await listed.Stash.ImportFixture("cat newer", "animated.gif");
        await listed.Listing.ShowScope(Scope.All);
        if (search)
        {
            await listed.Listing.SetQuery("cat");
        }

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var added = await DuringFinalAllRead(listed, () => listed.Listing.Focus(older.Id));
            Assert.AreEqual(search ? "cat" : "", listed.Listing.Query);
            CollectionAssert.AreEqual(new[] { older.Id }, listed.Listing.Selection.ToArray());
            Assert.AreEqual(older.Id, listed.Listing.Focused);
            var notice = listed.Notices.Shown.Single();
            Assert.AreEqual(ImportEnd.Show, notice.Button?.Label);
            await NoticeButton.Press(listed.Notices, notice);
            AssertShown(listed, [added.Id], "Show selects the batch");
        }));
        Assert.IsEmpty(listed.Failures);
    }

    [TestMethod]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(false, true, false)]
    [DataRow(true, false, true)]
    public async Task AnArrowDuringTheFinalAllReadKeepsAChangedSelectionAndAnEdgeLeavesTheImportFreeToSelect(bool edge, bool summon, bool shift)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var older = await listed.Stash.ImportFixture("cat older", "still.png");
        var newer = await listed.Stash.ImportFixture("cat newer", "animated.gif");
        await listed.Listing.SetQuery("cat");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            Task<KeyAction>? moved = null;
            var refreshed = Task.CompletedTask;
            var immediate = false;
            var added = await DuringFinalAllRead(listed, () =>
            {
                if (summon)
                {
                    refreshed = listed.Summon(pinned: true);
                    Assert.IsFalse(refreshed.IsCompleted, "the summon has a same-view read behind the held All read");
                }

                moved = listed.Press(edge ? Key.Up : Key.Down, shift ? KeyModifiers.Shift : KeyModifiers.None, KeyPlace.SearchBox);
                immediate = moved.IsCompletedSuccessfully && listed.Listing.Focused == (edge ? newer.Id : older.Id);
            });
            await refreshed;
            await moved!;
            Assert.IsTrue(immediate, "the key uses the view still on screen while the batch reads All");
            var notice = listed.Notices.Shown.Single();
            if (edge)
            {
                Assert.IsNull(notice.Button, "a boundary key changed no selection");
                AssertShown(listed, [added.Id], "the import selects its result");
            }
            else
            {
                Assert.AreEqual("cat", listed.Listing.Query);
                CollectionAssert.AreEqual(shift ? new[] { newer.Id, older.Id } : new[] { older.Id },
                    listed.Listing.SelectedItems.Select(item => item.Id).ToArray());
                Assert.AreEqual(older.Id, listed.Listing.Focused);
                Assert.AreEqual(ImportEnd.Show, notice.Button?.Label);
                await NoticeButton.Press(listed.Notices, notice);
                AssertShown(listed, [added.Id], "Show selects the batch");
            }
        }));
        Assert.IsEmpty(listed.Failures);
    }

    private static async Task<StashItem> DuringFinalAllRead(ListedStash listed, Action choose)
    {
        var held = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The first file has committed. The skipped second file needs no store operation before the final All read.
        listed.Import.Changed += HoldAfterTheAddition;
        var clip = listed.Stash.Source("clip.mp4", TestStash.Bytes(1));
        var importing = listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("transparent.png"), clip]));
        IDisposable? holder = null;
        try
        {
            holder = await held.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.IsFalse(importing.IsCompleted);
            choose();
        }
        finally
        {
            listed.Import.Changed -= HoldAfterTheAddition;
            (holder ?? (held.Task.IsCompletedSuccessfully ? held.Task.Result : null))?.Dispose();
        }

        return (await importing).Single(file => file.PutInStash).Item!;

        void HoldAfterTheAddition()
        {
            if (listed.Import.Busy == "Adding 2 of 2 to your stash…")
            {
                listed.Import.Changed -= HoldAfterTheAddition;
                held.SetResult(listed.Stash.HoldStore());
            }
        }
    }

    [TestMethod]
    public async Task ANameCommittedAsTheEndClosesThePreviewIsKeptAndTheEndStillSelectsTheNewItems()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var older = await listed.Stash.ImportFixture("older", "still.png");
        await listed.Listing.SetQuery("older");
        await listed.Press(Key.Space, KeyModifiers.None, KeyPlace.Grid);
        Assert.IsTrue(listed.PreviewOpen, "opened before the drop: no change since the import began");
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            // The draft's rename and its listing refresh must both finish before the import shows its result.
            var closing = new TaskCompletionSource<Task<Outcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
            listed.Import.FinishPreview = () =>
            {
                var renamed = listed.Renaming.Rename(older, "typed name");
                closing.SetResult(renamed);
                return renamed;
            };
            Task<IReadOnlyList<ImportedFile>> running;
            Task<Outcome> commit;
            using (new FileStream(older.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                running = listed.Import.Drop(ListedStash.Contents([MediaFixtures.Path("transparent.png"), MediaFixtures.Path("photo.jpg")]));
                commit = await closing.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.IsFalse(running.IsCompleted, "the held draft keeps the import from taking over the view");
                Assert.AreEqual("older", listed.Listing.Query);
            }

            var added = (await running).Select(file => file.Item!.Id).ToList();
            Assert.IsTrue(commit.IsCompletedSuccessfully);
            Assert.IsTrue((await commit).Succeeded);
            Assert.AreEqual("typed name", (await listed.Stash.Store!.Item(older.Id)).Value!.Name, "the name typed is kept (G19)");
            Assert.IsFalse(listed.PreviewOpen);
            AssertShown(listed, added, "the refreshed result follows the draft's commit (G12)");
            Assert.IsNull(listed.Notices.Shown.Single().Button);
            Assert.IsEmpty(listed.Failures);
        }));
    }

    /// <summary>The import's result as shown: no search, All lit, exactly <paramref name="items"/> selected, the first of them in order focused.</summary>
    [TestMethod]
    public async Task AFilePastedFromTheBoxGivesTheGridFocusWhereCtrlZRunsTheNoticesUndoAndAPastedImageOpensItsName()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("older", "still.png");
        await listed.Summon();
        Assert.AreEqual(KeyAction.None, StashKeys.Route(Key.Z, KeyModifiers.Control, KeyPlace.SearchBox), "in the box Ctrl+Z is the box's own (G7)");
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([ListedStash.File(MediaFixtures.Path("photo.jpg"))], null, null, false));

        await listed.Press(Key.V, KeyModifiers.Control, listed.FocusedAt);
        await listed.Listing.Settle();

        var added = (await listed.Stash.All()).Single(item => item.Name != "older");
        AssertShown(listed, [added.Id], "a file paste from the box");
        Assert.AreEqual((1, KeyPlace.Grid), (listed.GridFocusRequests, listed.FocusedAt), "focus moved to the grid, as Tab moves it");
        Assert.IsFalse(listed.PreviewOpen, "a file paste does not open the name");
        Assert.AreEqual(KeyAction.UndoNotice, await listed.Press(Key.Z, KeyModifiers.Control, listed.FocusedAt));
        Assert.IsFalse((await listed.Stash.All()).Any(item => item.Id == added.Id), "the batch is gone");
        Assert.IsTrue(StashKeys.TypesIntoSearch("c"), "a letter typed in the grid still goes to the box and searches (G7)");

        listed.Keys.Released(Key.V);
        listed.FocusedAt = KeyPlace.SearchBox;
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], MediaFixtures.Bytes("transparent.png"), null, false));
        await listed.Press(Key.V, KeyModifiers.Control, listed.FocusedAt);
        await listed.Listing.Settle();
        var pasted = (await listed.Stash.All()).Single(item => item.Name != "older");
        AssertShown(listed, [pasted.Id], "a pasted image from the box");
        Assert.IsTrue(listed.PreviewOpen, "a pasted image opens its name in edit (G13)");
        Assert.AreEqual(KeyPlace.PreviewName, listed.FocusedAt);
        Assert.AreEqual(1, listed.GridFocusRequests, "the pasted image opened the name instead of focusing the grid");
    }

    [TestMethod]
    public async Task ASearchChangedWhileTheImportRanKeepsFocusInTheBoxAndShowMovesIt()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("older", "still.png");
        var dropped = new HeldBackFile(MediaFixtures.Path("photo.jpg"));
        var running = listed.Import.Drop(dropped.Drop);
        await listed.Listing.SetQuery("old");
        dropped.Release();
        var added = (await running).Single().Item!;

        Assert.AreEqual("old", listed.Listing.Query, "the person moved on (G12)");
        Assert.AreEqual((0, KeyPlace.SearchBox), (listed.GridFocusRequests, listed.FocusedAt));
        var notice = listed.Notices.Shown.Single();
        Assert.AreEqual(ImportEnd.Show, notice.Button?.Label);

        await NoticeButton.Press(listed.Notices, notice);

        AssertShown(listed, [added.Id], "Show");
        Assert.AreEqual((1, KeyPlace.Grid), (listed.GridFocusRequests, listed.FocusedAt), "Show moves focus the same way");
    }

    [TestMethod]
    public async Task AFieldBeingTypedInAndTheEditorKeepFocusAtTheImportsEnd()
    {
        using var listed = await ListedStash.Open();
        var older = await listed.Stash.ImportFixture("older", "still.png");
        listed.FocusedAt = KeyPlace.Field;
        var first = new HeldBackFile(MediaFixtures.Path("photo.jpg"));
        first.Release();
        AssertShown(listed, [(await listed.Import.Drop(first.Drop)).Single().Item!.Id], "a field's typing changes no view");
        Assert.AreEqual((0, KeyPlace.Field), (listed.GridFocusRequests, listed.FocusedAt), "a name or tag field keeps focus");

        listed.Keys.Released(Key.V);
        listed.FocusedAt = KeyPlace.SearchBox;
        await listed.Editing.Open(older, EditOrigin.Grid);
        var second = new HeldBackFile(MediaFixtures.Path("animated.gif"));
        second.Release();
        await listed.Import.Drop(second.Drop);

        Assert.IsTrue(listed.Editing.IsOpen);
        Assert.AreEqual(0, listed.GridFocusRequests, "the open edit keeps focus");
    }

    internal static void AssertShown(ListedStash listed, IReadOnlyList<long> items, string because)
    {
        Assert.AreEqual("", listed.Listing.Query, because + ": the search cleared");
        Assert.AreEqual(Scope.All, listed.Listing.LitChip, because + ": All lit");
        CollectionAssert.AreEquivalent(items.ToList(), listed.Listing.Selection.ToList(), because + ": its items selected");
        Assert.AreEqual(listed.Listing.Items.First(item => items.Contains(item.Id)).Id, listed.Listing.Focused, because + ": the first of them focused");
    }
}
