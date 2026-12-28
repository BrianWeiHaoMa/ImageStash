using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A search typed while a Delete of many items, or its Undo, is still working (G5, G18, E4): it is answered before the
/// Recycle Bin has taken, or given up, the last files, showing none of the batch, and the notice still waits for the end
/// (R9).
/// </summary>
[TestClass]
public sealed class DeletionSearchTests
{
    private const int Items = 40;

    [TestMethod]
    public async Task ASearchDuringADeleteAndOneDuringItsUndoShowTheSurvivorBeforeTheLastFilesAreWorked()
    {
        using var listed = await ListedStash.Open();
        await listed.Reopen(stash => stash.AddPictures(Items));
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.SelectAll();
        var all = listed.Listing.Items.Select(item => item.Id).ToList();
        var survivor = listed.Listing.SelectedItems[0];
        var batch = listed.Listing.SelectedItems.Skip(1).ToList();
        Assert.IsTrue(survivor.Name.Contains("cat") && batch.Any(item => item.Name.Contains("cat")), "the search would match the batch too");
        using var recycling = new Files(batch.Count);
        listed.Stash.RecycleBin.BeforeEach = _ => recycling.Next();

        var deleting = listed.Deletion.Delete(batch);
        await recycling.Partway;
        var searching = listed.Listing.SetQuery("cat");
        recycling.GoOn();
        await searching;

        Assert.IsFalse(deleting.IsCompleted);
        CollectionAssert.AreEqual(new[] { survivor.Id }, listed.Listing.Items.Select(item => item.Id).ToList());
        Assert.IsEmpty(listed.Notices.Shown, "nothing said before the last file has gone");
        recycling.Finish();
        Assert.IsTrue((await deleting).Succeeded);

        using var removing = new Files(batch.Count);
        listed.Stash.RecycleBin.BeforeEachRemoval = _ => removing.Next();
        var undoing = listed.Notices.Undo(listed.Notices.Shown.Single());
        await removing.Partway;
        var clearing = listed.Listing.SetQuery("");
        removing.GoOn();
        await clearing;

        Assert.IsFalse(undoing.IsCompleted);
        CollectionAssert.AreEqual(new[] { survivor.Id }, listed.Listing.Items.Select(item => item.Id).ToList(), "none of the batch before all of it");
        removing.Finish();
        await undoing;
        CollectionAssert.AreEquivalent(all, listed.Listing.Items.Select(item => item.Id).ToList());
    }

    /// <summary>
    /// The files the Recycle Bin is asked for, on the store's thread: the third waits until the check has asked its search,
    /// and the tenth from the end until that search has been answered, so nothing here depends on time.
    /// </summary>
    private sealed class Files(int count) : IDisposable
    {
        private readonly TaskCompletionSource partway = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim asked = new();
        private readonly ManualResetEventSlim answered = new();
        private int begun;

        public Task Partway => partway.Task;

        public void Next()
        {
            begun++;
            if (begun == 3)
            {
                partway.SetResult();
                asked.Wait(TimeSpan.FromSeconds(60));
            }

            if (begun == count - 10)
            {
                Assert.IsTrue(answered.Wait(TimeSpan.FromSeconds(60)), "the search waited for the last files");
            }
        }

        public void GoOn() => asked.Set();

        public void Finish() => answered.Set();

        /// <summary>Lets the store's thread go, so a failed check's stash closes at once; the events hold no handle.</summary>
        public void Dispose()
        {
            asked.Set();
            answered.Set();
        }
    }
}
