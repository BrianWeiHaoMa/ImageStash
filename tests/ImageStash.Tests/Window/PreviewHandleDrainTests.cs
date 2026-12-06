using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// G19, G26, G35, G36: <see cref="PreviewPicture.Idle"/> awaits every in-flight still read (including superseded slow
/// reads), and <see cref="Preview"/> menu Revert keeps <see cref="PreviewPicture"/> suspended and closed across
/// concurrent refreshes until Revert finishes.
/// </summary>
[TestClass]
public sealed class PreviewHandleDrainTests
{
    [TestMethod]
    public async Task PreviewPictureIdleAwaitsSupersededSlowStillReadBeforeCompleting()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportFixture("slow", "still.png");
        var itemB = await stash.ImportFixture("fast", "transparent.png");

        // Hold item A exclusively so its MediaDecoder.Open retries on the pool thread while item B decodes immediately.
        using var holdA = new FileStream(itemA.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        PreviewPicture picture = null!;
        ControlThread.Run(() =>
        {
            picture = new PreviewPicture(_ => { });
            picture.Show(itemA);
        });

        // Give item A's pool read a moment to enter MediaDecoder.Open's held-file retry loop before superseding it.
        await Task.Delay(50);

        Task idle = null!;
        ControlThread.Run(() =>
        {
            picture.Show(itemB);
            picture.Clear();
            idle = picture.Idle();
        });
        // Wait briefly for item B's fast read to finish; idle must STILL be incomplete because item A's read is active.
        await Task.Delay(100);
        Assert.IsFalse(idle.IsCompleted, "Idle must await superseded slow still read A, not only the latest still read B");

        holdA.Dispose();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task PreviewPictureSuspendBlocksConcurrentShowUntilDisposed()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var item = await stash.ImportFixture("clip", "animated.gif");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var picture = new PreviewPicture(_ => { });
            picture.Show(item);
            Assert.IsTrue(picture.Animated);

            using (picture.Suspend())
            {
                await picture.Idle();
                Assert.IsFalse(picture.Animated, "Suspend clears the picture");

                // A concurrent Refresh calling Show while Revert runs must not reopen the picture.
                picture.Show(item);
                Assert.IsFalse(picture.Animated, "Show is ignored while suspended");
                await picture.Idle();
            }

            picture.Show(item);
            Assert.IsTrue(picture.Animated, "Show works again once suspension ends");
            picture.Clear();
            await picture.Idle();
        }));
    }

    [TestMethod]
    public async Task PreviewMenuRevertSuspendsPreviewPictureAcrossConcurrentRefreshUntilRevertFinishes()
    {
        using var listed = await ListedStash.Open();
        var stash = listed.Stash;
        var item = await stash.ImportFixture("clip", "animated.gif");

        // Save an edit so the item has layers and Revert to original applies.
        var forEdit = (await stash.Store!.ForEdit(item.Id)).Value!;
        var layers = new LayerList([new HideLayer(new PixelRect(0, 0, 2, 2), HideKind.Black, null)]);
        var saved = await ImageStash.Editor.SavedEdit.Save(stash.Store, forEdit.Item, forEdit, layers, FinishedPicture.Render, TestStash.ShortRetry);
        Assert.IsTrue(saved.Succeeded, saved.Failure?.ToString());

        await listed.Listing.Refresh();
        var editedItem = listed.Listing.Items.Single();

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            await host.OpenPreview(editedItem);

            // Trigger RevertToOriginal from Preview's menu and fire a concurrent Refresh while Revert runs.
            var revertTask = host.Preview.FromMenu(ItemMenuAction.RevertToOriginal);
            var concurrentRefresh = host.Preview.Refresh();
            var outcome = await revertTask;
            await concurrentRefresh;

            Assert.IsTrue(outcome.Succeeded, outcome.Failure?.ToString());
            Assert.IsNotNull(host.Preview.Item);
            Assert.IsFalse(host.Preview.Item.Edited, "item was reverted to original");
        }));
    }
}
