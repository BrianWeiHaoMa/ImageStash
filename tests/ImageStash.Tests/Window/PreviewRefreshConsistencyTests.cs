using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using Microsoft.Data.Sqlite;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="PreviewPicture.Show"/> path and failure-mark invalidation, and <see cref="Preview.Refresh"/>
/// partial-failure isolation and revision-consistent facts (G6, G19, G24, G30, G35).
/// </summary>
[TestClass]
public sealed class PreviewRefreshConsistencyTests
{
    [TestMethod]
    public async Task PreviewPictureReloadsStillWhenFilePathChangesOnSameRenderedRevision()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportFixture("a", "still.png");
        var missingPathB = Path.Combine(stash.Folder.Root, "moved-b.png");

        // Same Id and RenderedRevision, different FilePath (as Rename or Move… produces).
        var itemB = itemA with { Name = "moved-b", FileName = "moved-b.png", FilePath = missingPathB };

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var failures = new List<Failure>();
            var picture = new PreviewPicture(failures.Add);
            try
            {
                // Initial Show starts on itemA's valid path (couldNotRead is false).
                picture.Show(itemA);
                // Immediately switch to itemB (same ThumbnailKey, different FilePath): must not early-return.
                picture.Show(itemB);
                await picture.Idle();
                await EditorSessions.Until(() => failures.Count == 1, "reloaded from the new FilePath");
                StringAssert.Contains(failures[0].Subject, "moved-b", "decoded the new FilePath rather than deduplicating on ThumbnailKey");
            }
            finally
            {
                picture.Clear();
                await picture.Idle();
            }
        }));
    }

    [TestMethod]
    public async Task PreviewPictureReloadsAfterCouldNotReadOnSameKeyAndPath()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var item = await stash.ImportFixture("recover", "still.png");
        File.Delete(item.FilePath);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var failures = new List<Failure>();
            var picture = new PreviewPicture(failures.Add);
            try
            {
                // First Show fails because the file is missing (sets couldNotRead).
                picture.Show(item);
                await picture.Idle();
                await EditorSessions.Until(() => failures.Count == 1, "initial read failed");
                Assert.IsNull(picture.Image);

                // Calling Show again on the same ThumbnailKey and FilePath while couldNotRead is set must retry.
                picture.Show(item);
                await picture.Idle();
                await EditorSessions.Until(() => failures.Count == 2, "retried instead of staying stuck on couldNotRead");
            }
            finally
            {
                picture.Clear();
                await picture.Idle();
            }
        }));
    }

    [TestMethod]
    public async Task PreviewRefreshUpdatesItemNameStarAndClearsIncompatibleFactsWhenUseHistoryFails()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var item = await listed.Stash.ImportFixture("before", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(item);
                Assert.IsNotEmpty(host.Preview.Facts, "initial facts populated");

                // Save an edit (bumps RenderedRevision), rename, favorite, and tag the item.
                var forEdit = (await listed.Stash.Store!.ForEdit(item.Id)).Value!;
                var layers = new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]);
                var edited = await ImageStash.Editor.SavedEdit.Save(listed.Stash.Store, forEdit.Item, forEdit, layers, FinishedPicture.Render, TestStash.ShortRetry);
                Assert.IsTrue(edited.Succeeded, edited.Failure?.Sentence);
                Assert.IsTrue((await listed.Stash.Store.Rename(edited.Value!, "after")).Succeeded);
                var current = (await listed.Stash.Store.Item(item.Id)).Value!;
                Assert.IsTrue((await listed.Stash.Store.SetFavorite([current], true)).All(o => o.Succeeded));
                Assert.IsTrue((await listed.Stash.Store.AddTag([current], "fresh")).All(o => o.Succeeded));

                // Break UseHistory deterministically while ItemWithTagCounts still succeeds.
                RunSql(listed.Stash.Folder.StoreFile, "ALTER TABLE uses RENAME TO uses_hidden;");
                try
                {
                    await host.Preview.Refresh();
                }
                finally
                {
                    RunSql(listed.Stash.Folder.StoreFile, "ALTER TABLE uses_hidden RENAME TO uses;");
                }

                Assert.AreEqual("after", host.Preview.Item?.Name, "Item updated despite UseHistory failure");
                Assert.AreEqual("after", host.NameField.Shown, "NameField updated despite UseHistory failure");
                Assert.IsTrue(host.Preview.Item?.Favorite, "star/favorite updated despite UseHistory failure");
                Assert.AreEqual(current.RenderedRevision, host.Preview.Item?.RenderedRevision);
                Assert.IsEmpty(host.Preview.Facts, "incompatible stated facts cleared across RenderedRevision change");
                Assert.IsTrue(listed.Notices.Shown.Any(n => n.NamesAProblem), "UseHistory failure is named");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task PreviewRefreshUpdatesItemNameStarAndClearsIncompatibleFactsWhenEditedLayersFails()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        var item = await listed.Stash.ImportFixture("before", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(item);
                Assert.IsNotEmpty(host.Preview.Facts);

                var forEdit = (await listed.Stash.Store!.ForEdit(item.Id)).Value!;
                var layers = new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]);
                var edited = await ImageStash.Editor.SavedEdit.Save(listed.Stash.Store, forEdit.Item, forEdit, layers, FinishedPicture.Render, TestStash.ShortRetry);
                Assert.IsTrue(edited.Succeeded, edited.Failure?.Sentence);
                Assert.IsTrue((await listed.Stash.Store.Rename(edited.Value!, "after-edit")).Succeeded);
                var current = (await listed.Stash.Store.Item(item.Id)).Value!;
                Assert.IsTrue((await listed.Stash.Store.SetFavorite([current], true)).All(o => o.Succeeded));

                // Corrupt layers JSON so ForEdit/EditedLayers fails while ItemWithTagCounts and UseHistory succeed.
                RunSql(listed.Stash.Folder.StoreFile, $"UPDATE items SET layers = 'not-json' WHERE id = {item.Id};");

                await host.Preview.Refresh();

                Assert.AreEqual("after-edit", host.Preview.Item?.Name, "Item updated despite EditedLayers failure");
                Assert.AreEqual("after-edit", host.NameField.Shown, "NameField updated despite EditedLayers failure");
                Assert.IsTrue(host.Preview.Item?.Favorite, "favorite updated despite EditedLayers failure");
                Assert.IsEmpty(host.Preview.Facts, "incompatible stated facts cleared across RenderedRevision change");
                Assert.IsTrue(listed.Notices.Shown.Any(n => n.NamesAProblem), "EditedLayers failure is named");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    private static void RunSql(string storePath, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={storePath};Pooling=False");
        connection.Open();
        SavedLayerText.RegisterProjection(connection);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
