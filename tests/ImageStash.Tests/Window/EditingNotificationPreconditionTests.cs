using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="Editing.OpenFromNotification"/> checks issuing <see cref="Listing.Replacements"/>,
/// <see cref="Listing.WholeStashActAsked"/>, busy Save, and item existence before resetting <see cref="Listing"/>
/// to <c>All</c> (G16, G20, G35), while preserving G20's Cancel-and-open when another edit is open in the same stash.
/// </summary>
[TestClass]
public sealed class EditingNotificationPreconditionTests
{
    [TestMethod]
    public async Task RefusedOrStaleOpenFromNotificationPreservesListingScopeQueryAndSelection()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var dog = await listed.Stash.ImportFixture("dog", "transparent.png");
        await listed.Organising.SetFavorite([dog], true);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("dog");
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("dog", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { dog.Id }, listed.Listing.Selection.ToList());

        // 1. Stale Replacements
        var staleReplacements = listed.Listing.Replacements - 1;
        var stale = await listed.Editing.OpenFromNotification(new CaptureEdit(cat, Trim: false, staleReplacements));
        Assert.IsTrue(stale.Succeeded);
        Assert.IsFalse(listed.Editing.IsOpen);
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("dog", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { dog.Id }, listed.Listing.Selection.ToList());

        // 2. WholeStashActAsked
        listed.Listing.WholeStashActAsked = "the stash is being exported";
        var transferRefused = await listed.Editing.OpenFromNotification(new CaptureEdit(cat, Trim: false, listed.Listing.Replacements));
        Assert.IsFalse(transferRefused.Succeeded);
        Assert.IsFalse(listed.Editing.IsOpen);
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("dog", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { dog.Id }, listed.Listing.Selection.ToList());
        listed.Listing.WholeStashActAsked = null;

        // 3. Missing / deleted item (also must not discard an unrelated open edit draft).
        await listed.Deletion.Delete([cat]);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("dog");
        await listed.Editing.Open(dog, EditOrigin.Grid);
        var openDraft = listed.Editing.Session!;
        openDraft.Tool = openDraft.Hide();
        openDraft.DragThrough((1, 1), (4, 3));
        var missing = await listed.Editing.OpenFromNotification(new CaptureEdit(cat, Trim: false, listed.Listing.Replacements));
        Assert.IsFalse(missing.Succeeded);
        Assert.AreSame(openDraft, listed.Editing.Session, "missing notification item must not discard an unrelated open edit (G20)");
        Assert.IsTrue(openDraft.IsOpen);
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("dog", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { dog.Id }, listed.Listing.Selection.ToList());
        listed.Editing.Cancel();
    }

    [TestMethod]
    public async Task BusySaveRefusesOpenFromNotificationWithoutResettingListingAndIdleEditStillCancelsAndOpens()
    {
        using var rendering = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var listed = await ListedStash.Open();
        listed.Renderer = (original, name, layers, format, work, retry) =>
        {
            rendering.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return FinishedPicture.Render(original, name, layers, format, work, retry);
        };
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var dog = await listed.Stash.ImportFixture("dog", "transparent.png");
        await listed.Organising.SetFavorite([dog], true);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("dog");

        // Start a Save on dog so it is busy.
        await listed.Editing.Open(dog, EditOrigin.Grid);
        var dogSession = listed.Editing.Session!;
        dogSession.Tool = dogSession.Hide();
        dogSession.DragThrough((1, 1), (4, 3));
        var saving = listed.Editing.Save();
        Assert.IsTrue(rendering.Wait(TimeSpan.FromSeconds(10)));

        var busyRefused = await listed.Editing.OpenFromNotification(new CaptureEdit(cat, Trim: false, listed.Listing.Replacements));
        Assert.IsFalse(busyRefused.Succeeded);
        Assert.AreSame(dogSession, listed.Editing.Session);
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope, "busy Save refusal must preserve scope");
        Assert.AreEqual("dog", listed.Listing.Query, "busy Save refusal must preserve search query");

        release.Set();
        await saving;

        // Now open an idle (dirty, not saving) edit on dog in the same stash: G20 Cancel-and-open must still work.
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("dog");
        await listed.Editing.Open(dog, EditOrigin.Grid);
        var openDog = listed.Editing.Session!;
        openDog.Tool = openDog.Hide();
        openDog.DragThrough((2, 2), (5, 4));
        listed.Notices.Shown.ToList().ForEach(listed.Notices.Close);

        var opened = await listed.Editing.OpenFromNotification(new CaptureEdit(cat, Trim: false, listed.Listing.Replacements));
        Assert.IsTrue(opened.Succeeded);
        Assert.IsFalse(openDog.IsOpen, "previous edit left as Cancel would (G20)");
        Assert.AreEqual(cat.Id, listed.Editing.Session!.Item.Id);
        Assert.AreEqual(Scope.All, listed.Listing.Scope, "Listing resets to All once notification edit opens");
        Assert.AreEqual("", listed.Listing.Query);
        CollectionAssert.AreEqual(new[] { cat.Id }, listed.Listing.Selection.ToList());
        Assert.IsTrue(listed.Notices.Shown.Any(notice => notice.Text.Contains("Discarded the edit of")), "Cancel notice with Undo offered (G20)");
    }
}
