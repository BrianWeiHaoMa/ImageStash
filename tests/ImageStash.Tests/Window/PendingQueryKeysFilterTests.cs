using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

public sealed partial class PendingQueryKeysTests
{
    [TestMethod]
    [DataRow(Key.Enter, false)]
    [DataRow(Key.Delete, false)]
    [DataRow(Key.D, false)]
    [DataRow(Key.Enter, true)]
    [DataRow(Key.Delete, true)]
    [DataRow(Key.D, true)]
    public async Task ActionsAfterBlueExplicitSelectionAndQueuedRedTargetOnlySurvivingCat(Key key, bool multiSelect)
    {
        using var listed = await Listed();
        var cat = await listed.Stash.Import("cat", MediaFixtures.DistinctPng(1));
        var dog = await listed.Stash.Import("dog", MediaFixtures.DistinctPng(2));
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([cat], "red blue")).All(outcome => outcome.Succeeded));
        Assert.IsTrue((await store.AddTag([dog], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);
        Assert.AreEqual(dog.Id, listed.Listing.Focused, "newer dog starts selected in All");

        Task blue, red, acted;
        using (listed.Stash.HoldStore())
        {
            blue = listed.Listing.ChooseTag("blue");
            if (multiSelect)
            {
                listed.Listing.Toggle(cat.Id);
                CollectionAssert.AreEquivalent(new[] { dog.Id, cat.Id }, listed.Listing.Selection.ToArray());
            }
            else
            {
                listed.Listing.Focus(dog.Id);
                CollectionAssert.AreEqual(new[] { dog.Id }, listed.Listing.Selection.ToArray());
            }

            red = listed.Listing.ChooseTag("red");
            var modifiers = key == Key.D ? KeyModifiers.Control : KeyModifiers.None;
            acted = listed.Press(key, modifiers, KeyPlace.Grid);
            if (key == Key.Enter)
            {
                listed.Keys.Released(Key.Enter);
            }
        }

        await Task.WhenAll(blue, red, acted);
        await listed.Listing.Settle();

        Assert.AreEqual("blue red", listed.Listing.Query);
        if (key == Key.Enter)
        {
            CollectionAssert.AreEqual(new[] { cat.Id }, listed.Listing.Items.Select(item => item.Id).ToArray());
            Assert.AreEqual(cat.Id, listed.Listing.Focused);
            CollectionAssert.AreEqual(new[] { cat.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
                "Enter must send only surviving cat, never excluded dog (G5, G7, G8)");
        }
        else if (key == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { cat.FilePath }, listed.Stash.RecycleBin.Asked.ToArray(),
                "Delete must recycle only surviving cat, leaving excluded dog intact (G5, G7, G18)");
            Assert.IsTrue(File.Exists(dog.FilePath));
        }
        else
        {
            var favorites = (await store.Favorites()).Value!;
            CollectionAssert.AreEqual(new[] { cat.Id }, favorites.Select(item => item.Id).ToArray(),
                "Ctrl+D must favorite only surviving cat, never excluded dog (G5, G7, G17)");
        }
    }

    [TestMethod]
    [DataRow(Key.Enter)]
    [DataRow(Key.Delete)]
    [DataRow(Key.D)]
    public async Task ExplicitTileClickAfterQueuedRedStillStands(Key key)
    {
        using var listed = await Listed();
        var cat = await listed.Stash.Import("cat", MediaFixtures.DistinctPng(1));
        var dog = await listed.Stash.Import("dog", MediaFixtures.DistinctPng(2));
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([cat], "red blue")).All(outcome => outcome.Succeeded));
        Assert.IsTrue((await store.AddTag([dog], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);

        Task blue, red, acted;
        using (listed.Stash.HoldStore())
        {
            blue = listed.Listing.ChooseTag("blue");
            red = listed.Listing.ChooseTag("red");
            listed.Listing.Focus(dog.Id);
            var modifiers = key == Key.D ? KeyModifiers.Control : KeyModifiers.None;
            acted = listed.Press(key, modifiers, KeyPlace.Grid);
            if (key == Key.Enter)
            {
                listed.Keys.Released(Key.Enter);
            }
        }

        await Task.WhenAll(blue, red, acted);
        await listed.Listing.Settle();

        if (key == Key.Enter)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
                "explicit click after red must stand for Enter");
        }
        else if (key == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Stash.RecycleBin.Asked.ToArray(),
                "explicit click after red must stand for Delete");
            Assert.IsTrue(File.Exists(cat.FilePath));
        }
        else
        {
            var favorites = (await store.Favorites()).Value!;
            CollectionAssert.AreEqual(new[] { dog.Id }, favorites.Select(item => item.Id).ToArray(),
                "explicit click after red must stand for Ctrl+D");
        }
    }

    [TestMethod]
    [DataRow(Key.Enter)]
    [DataRow(Key.Delete)]
    [DataRow(Key.D)]
    public async Task ExplicitTileChoiceStandsWhenQueuedRedChipIsRefusedAsUnavailable(Key key)
    {
        using var listed = await Listed();
        var other = await listed.Stash.Import("other", MediaFixtures.DistinctPng(3));
        var cat = await listed.Stash.Import("cat", MediaFixtures.DistinctPng(1));
        var dog = await listed.Stash.Import("dog", MediaFixtures.DistinctPng(2));
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([other], "red")).All(outcome => outcome.Succeeded));
        Assert.IsTrue((await store.AddTag([cat, dog], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);

        Task blue, red, acted;
        using (listed.Stash.HoldStore())
        {
            blue = listed.Listing.ChooseTag("blue");
            listed.Listing.Focus(dog.Id);
            red = listed.Listing.ChooseTag("red");
            var modifiers = key == Key.D ? KeyModifiers.Control : KeyModifiers.None;
            acted = listed.Press(key, modifiers, KeyPlace.Grid);
            if (key == Key.Enter)
            {
                listed.Keys.Released(Key.Enter);
            }
        }

        await Task.WhenAll(blue, red, acted);
        await listed.Listing.Settle();

        Assert.AreEqual("blue", listed.Listing.Query, "unavailable red chip is rejected");
        if (key == Key.Enter)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());
        }
        else if (key == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Stash.RecycleBin.Asked.ToArray());
        }
        else
        {
            var favorites = (await store.Favorites()).Value!;
            CollectionAssert.AreEqual(new[] { dog.Id }, favorites.Select(item => item.Id).ToArray());
        }
    }

    [TestMethod]
    [DataRow(Key.Enter)]
    [DataRow(Key.Delete)]
    [DataRow(Key.D)]
    public async Task ExplicitTileChoiceStandsWhenQueuedRedReadFails(Key key)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromMilliseconds(200));
        var cat = await listed.Stash.Import("cat", MediaFixtures.DistinctPng(1));
        var dog = await listed.Stash.Import("dog", MediaFixtures.DistinctPng(2));
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([cat], "red blue")).All(outcome => outcome.Succeeded));
        Assert.IsTrue((await store.AddTag([dog], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);

        // Hold the store once red's ApplyTagChoice fires QueryChangedByWindow so blue succeeds and red's read fails,
        // then release synchronously inside Listing.Changed (before EndSettling wakes PendingQueryKeys) so Delete/Ctrl+D
        // runs deterministically without racing against the hold.
        IDisposable? redHold = null;
        var redStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var redFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnQueryChanged()
        {
            if (listed.Listing.Query == "blue red")
            {
                redHold = listed.Stash.HoldStore();
                redStarted.TrySetResult();
            }
        }

        void OnListingChanged()
        {
            if (redHold is not null && listed.Failures.Count > 0)
            {
                redHold.Dispose();
                redHold = null;
                redFailed.TrySetResult();
            }
        }

        listed.Listing.QueryChangedByWindow += OnQueryChanged;
        listed.Listing.Changed += OnListingChanged;

        Task blue, red, acted;
        using (listed.Stash.HoldStore())
        {
            blue = listed.Listing.ChooseTag("blue");
            listed.Listing.Focus(dog.Id);
            red = listed.Listing.ChooseTag("red");
            var modifiers = key == Key.D ? KeyModifiers.Control : KeyModifiers.None;
            acted = listed.Press(key, modifiers, KeyPlace.Grid);
            if (key == Key.Enter)
            {
                listed.Keys.Released(Key.Enter);
            }
        }

        try
        {
            await blue;
            await redStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await redFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listed.Listing.QueryChangedByWindow -= OnQueryChanged;
            listed.Listing.Changed -= OnListingChanged;
            redHold?.Dispose();
        }

        await Task.WhenAll(red, acted);

        Assert.IsNotEmpty(listed.Failures, "red's filter read failed");
        if (key == Key.Enter)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
                "explicit dog choice survives a refused red filter read for Enter");
        }
        else if (key == Key.Delete)
        {
            CollectionAssert.AreEqual(new[] { dog.FilePath }, listed.Stash.RecycleBin.Asked.ToArray(),
                "explicit dog choice survives a refused red filter read for Delete");
            Assert.IsTrue(File.Exists(cat.FilePath));
        }
        else
        {
            var favorites = (await store.Favorites()).Value!;
            CollectionAssert.AreEqual(new[] { dog.Id }, favorites.Select(item => item.Id).ToArray(),
                "explicit dog choice survives a refused red filter read for Ctrl+D");
        }
    }

    [TestMethod]
    public async Task CtrlDOnVisibleTileAfterFailedFavoritesReadNamesRefusalWritesNothingPreservesCopyAndRecoversOnAll()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var (newer, older) = await DogAndTwoCats(listed);
        var store = listed.Stash.Store!;

        using (listed.Stash.HoldStore())
        {
            await listed.Listing.ShowScope(Scope.Favorites);
        }

        Assert.IsNotEmpty(listed.Failures, "Favorites read failed");
        listed.Listing.Focus(older.Id);
        await listed.Press(Key.D, KeyModifiers.Control, KeyPlace.Grid);

        Assert.IsEmpty((await store.Favorites()).Value!, "no stale favorite write on a blocked view (G17)");
        var refusal = listed.Notices.Shown.Single();
        Assert.IsTrue(refusal.NamesAProblem, "blocked-view Ctrl+D names its refusal (G35)");
        StringAssert.Contains(refusal.Text, "the requested list could not be read");

        // Explicit Copy still works on the visible tile while the view is blocked (G8).
        await listed.Press(Key.C, KeyModifiers.Control, KeyPlace.Grid);
        CollectionAssert.AreEqual(new[] { older.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray());

        // Selecting All recovers normal Ctrl+D behavior.
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(newer.Id);
        await listed.Press(Key.D, KeyModifiers.Control, KeyPlace.Grid);
        CollectionAssert.AreEqual(new[] { newer.Id }, (await store.Favorites()).Value!.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public async Task FailedSearchSnapshotIsInvalidatedWhenQueuedChipSucceeds()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromMilliseconds(150));
        var blueItem = await listed.Stash.Import("target", MediaFixtures.DistinctPng(1));
        var other = await listed.Stash.Import("other", MediaFixtures.DistinctPng(2));
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([blueItem], "blue")).All(outcome => outcome.Succeeded));
        await listed.Listing.ShowScope(Scope.All);
        Assert.AreEqual(other.Id, listed.Listing.Focused);

        // Press Enter synchronously when the partial search fails (before EndSettling resumes the queued chip),
        // then release the hold immediately so the queued chip succeeds deterministically.
        IDisposable? hold = listed.Stash.HoldStore();
        Task? entered = null;
        var chipWasPending = false;
        var enterQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (entered is null && listed.Listing.ShowsPriorViewAfterFailure)
            {
                chipWasPending = listed.Listing.TagChoicePending;
                entered = listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.Grid);
                listed.Keys.Released(Key.Enter);
                hold?.Dispose();
                hold = null;
                enterQueued.TrySetResult();
            }
        }

        listed.Listing.Changed += OnChanged;
        Task typed, chip;
        try
        {
            typed = listed.Listing.SetQuery("bl");
            chip = listed.Listing.ChooseTag("blue");
            await enterQueued.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(typed, chip, entered!);
        }
        finally
        {
            listed.Listing.Changed -= OnChanged;
            hold?.Dispose();
        }

        await listed.Listing.Settle();

        Assert.IsTrue(chipWasPending, "queued live chip was still pending when Enter arrived on the failed view");
        Assert.AreEqual("blue", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { blueItem.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(),
            "failed-view snapshot must yield to the queued chip once it publishes (G5, G8)");
    }
}
