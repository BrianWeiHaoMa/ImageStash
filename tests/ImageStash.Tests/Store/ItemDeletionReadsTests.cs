using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// The reads answered while a Delete of many items, or its Undo, works through their files (G18, E4): one asked partway
/// is answered after a few files' work, however many the batch holds, and lists the whole batch or none of it (G28); no
/// change runs in between, and the Recycle Bin is asked for each file once.
/// <see cref="AskedAllAlong"/> asks each read from the one before it, on the store's thread, so what is counted between
/// two answers is the work itself and never time: none counted would be a wait for reads rather than an answer to them.
/// </summary>
[TestClass]
public sealed class ItemDeletionReadsTests
{
    [TestMethod]
    public async Task AReadAskedInAnyFilePhaseIsAnsweredWithinAFewFilesAtFiftyItemsAndAtFiveThousand()
    {
        var fifty = await DeletedAndUndone(50);
        var fiveThousand = await DeletedAndUndone(5000);

        Assert.AreEqual(fifty, fiveThousand, "what a read waits behind does not grow with the batch");
        // Never none: a removal that waited for reads would answer one after another with nothing worked in between.
        Assert.AreEqual((1, 1), fifty.Holding, "one item's file between two answers while the copies are made");
        Assert.AreEqual((5, 5), fifty.Recycling, "five files between two answers while they are recycled");
        Assert.AreEqual((1, 1), fifty.PuttingBack, "one item's file between two answers while the copies go back");
        Assert.AreEqual((5, 5), fifty.Removing, "five entries between two answers while the bin's entries go");
    }

    [TestMethod]
    public async Task AChangeAskedWhileADeleteWorksRunsOnlyOnceTheWholeDeleteHasEnded()
    {
        using var stash = await TestStashOf(30);
        using var opened = await OpenedStore.Open(stash);
        var ids = (await opened.Thread.Run(opened.Listed)).Skip(1).ToList();
        var order = new List<string>();
        Task<bool>? change = null;

        await opened.Asking(
            () => { ItemDeletion.Delete(opened.Store, ids); order.Add("the delete ends"); return true; },
            () => change ??= opened.Thread.Run(() => { order.Add("the change"); return true; }));
        await change!;

        CollectionAssert.AreEqual(new[] { "the delete ends", "the change" }, order);
    }

    [TestMethod]
    public async Task ABatchTheStoreRefusesToMarkIsListedWholeByEveryReadAndLeavesNoCopy()
    {
        using var stash = await TestStashOf(12);
        using var opened = await OpenedStore.Open(stash);
        var all = await opened.Thread.Run(opened.Listed);
        var listed = new List<int>();
        var copies = new List<int>();

        IReadOnlyList<Outcome<DeletedItem>> refused;
        using (stash.HoldWrites())
        {
            refused = await opened.Asking(() => ItemDeletion.Delete(opened.Store, all), () =>
            {
                listed.Add(opened.Listed().Count);
                copies.Add(stash.WorkFiles().Length);
            });
        }

        Assert.IsTrue(refused.All(o => !o.Succeeded && o.Value is null));
        Assert.IsTrue(listed.All(count => count == 12), string.Join(" ", listed));
        CollectionAssert.IsSubsetOf(new[] { 1, 11, 12, 6 }, copies, "answered while the copies are made and while they are discarded");
        Assert.IsTrue(copies.SkipWhile(c => c < 12).Contains(6), "answered partway through the discards");
        Assert.IsEmpty(stash.WorkFiles());
        Assert.IsEmpty(stash.RecycleBin.Asked);
    }

    [TestMethod]
    public async Task FilesTheBinTookAndYetRefusedArePutBackWithReadsAnsweredPartwayThatListNoneOfThem()
    {
        using var stash = await TestStashOf(30);
        using var opened = await OpenedStore.Open(stash);
        var all = await opened.Thread.Run(opened.Listed);
        stash.RecycleBin.BeforeEach = File.Delete;
        stash.RecycleBin.Refusing = _ => true;
        var looks = new List<(int Asked, int InPlace, int Listed)>();

        var refused = await opened.Asking(
            () => ItemDeletion.Delete(opened.Store, all),
            () => looks.Add((stash.RecycleBin.Asked.Count, stash.RootFiles().Length, opened.Listed().Count)));

        Assert.IsTrue(refused.All(o => !o.Succeeded && o.Value is not null), "each refused, and marked for Undo");
        Assert.HasCount(30, stash.RootFiles(), "each file back from its copy");
        var puttingBack = looks.Where(look => look.Asked == 30).ToList();
        CollectionAssert.AreEqual(Enumerable.Range(0, 30).ToList(), puttingBack.Select(look => look.InPlace).ToList(), "answered before each file is put back");
        Assert.IsTrue(looks.Where(look => look.Asked > 0).All(look => look.Listed == 0));
    }

    [TestMethod]
    public async Task ARecycleRefusedPartwayLeavesTheRestAskedOnceAndUndoBringsTheWholeBatchBack()
    {
        using var stash = await TestStashOf(17);
        var store = await stash.OpenCleanly();
        var items = await stash.All();
        var bytes = items.Select(i => File.ReadAllBytes(i.FilePath)).ToList();
        stash.RecycleBin.Refusing = path => path == items[7].FilePath;

        var deleted = await store.Delete([.. items.Select(i => i.Id)]);

        CollectionAssert.AreEqual(items.Select(i => i.FilePath).ToList(), stash.RecycleBin.Asked, "each file asked once, in order, those after the refused one too");
        for (var i = 0; i < items.Count; i++)
        {
            Assert.AreEqual(i != 7, deleted[i].Succeeded, items[i].Name);
            Assert.AreEqual(items[i].Id, deleted[i].Value!.Id, "marked, so Undo is offered for it");
            Assert.AreEqual(i == 7 ? "" : items[i].FileName, string.Concat(deleted[i].Value!.RecycledIdentities.Select(id => Path.GetFileName(id)[33..])), "its own entry");
            CollectionAssert.AreEqual(bytes[i], File.ReadAllBytes(stash.HeldCopy(items[i].Id)));
        }

        Assert.IsEmpty(await stash.All());

        var restored = await store.UndoDelete([.. deleted.Select(o => o.Value!)]);

        Assert.IsTrue(restored.All(o => o.Succeeded && o.Value!.Named.Count == 0), TestStash.Failures(restored));
        CollectionAssert.AreEqual(deleted.SelectMany(o => o.Value!.RecycledIdentities).ToList(), stash.RecycleBin.Removed, "each entry asked once");
        CollectionAssert.AreEqual(items.Select(i => i.Id).ToList(), (await stash.All()).Select(i => i.Id).ToList());
        Assert.IsTrue(items.Zip(bytes).All(pair => File.ReadAllBytes(pair.First.FilePath).SequenceEqual(pair.Second)));
        Assert.IsEmpty(stash.WorkFiles());
    }

    [TestMethod]
    public async Task AFileHeldPartwayIsTheOnlyOneAskedAgainAndGoesWithTheRest()
    {
        using var stash = await TestStashOf(17);
        var store = await stash.OpenCleanly();
        var items = await stash.All();
        using var hold = TestStash.Hold(items[7].FilePath);
        stash.RecycleBin.BeforeEach = path =>
        {
            if (path == items[16].FilePath)
            {
                hold.Dispose();
            }
        };

        var deleted = await store.Delete([.. items.Select(i => i.Id)]);

        Assert.IsTrue(deleted.All(o => o.Succeeded), TestStash.Failures(deleted));
        CollectionAssert.AreEqual(items.Select(i => i.FilePath).Append(items[7].FilePath).ToList(), stash.RecycleBin.Asked);
        CollectionAssert.AreEqual(items.Select(i => i.FileName).ToList(), deleted.Select(o => Path.GetFileName(o.Value!.RecycledIdentities.Single())[33..]).ToList());
    }

    /// <summary>
    /// Deletes all but one of <paramref name="count"/> items and undoes it, a read asked all along: requires each read's
    /// listing whole and each file asked of the bin once, and answers, for each file phase, the fewest and the most files
    /// worked between a read's asking and its answer.
    /// </summary>
    private static async Task<Work> DeletedAndUndone(int count)
    {
        using var stash = await TestStashOf(count);
        using var opened = await OpenedStore.Open(stash);
        var all = await opened.Thread.Run(opened.Listed);
        var paths = stash.RootFiles().Length;
        var batch = all.Skip(1).ToList();
        var survivor = all[0];

        // Listing the stash and its folders at every answer would take minutes at 5,000 items: fifty pairs of answers
        // spread over each run are looked at whole, and of every answer what the bin was asked until then.
        var every = Math.Max(1, count / 50);
        var deleting = new AskedAllAlong(every, () => stash.RecycleBin.Asked.Count, () => (stash.WorkFiles().Length, opened.Listed()));
        var deleted = await opened.Asking(() => ItemDeletion.Delete(opened.Store, batch), deleting.Answer);

        Assert.IsTrue(deleted.All(o => o.Succeeded), TestStash.Failures(deleted));
        Assert.AreEqual(batch.Count, stash.RecycleBin.Asked.Distinct().Count());
        Assert.HasCount(batch.Count, stash.RecycleBin.Asked);
        foreach (var (held, recycled, listed) in deleting.Seen)
        {
            // The marks are set once every copy is held, before the first recycle.
            CollectionAssert.AreEqual(recycled == 0 ? all : [survivor], listed, $"{held} held, {recycled} recycled: all of the batch or none of it");
        }

        var undoing = new AskedAllAlong(every, () => stash.RecycleBin.Removed.Count, () => (stash.RootFiles().Length - (paths - batch.Count), opened.Listed()));
        var restored = await opened.Asking(() => ItemDeletion.Undo(opened.Store, [.. deleted.Select(o => o.Value!)]), undoing.Answer);

        Assert.IsTrue(restored.All(o => o.Succeeded && o.Value!.Named.Count == 0), TestStash.Failures(restored));
        Assert.HasCount(batch.Count, stash.RecycleBin.Removed);
        Assert.IsTrue(undoing.Seen.All(seen => seen.Listed.SequenceEqual([survivor])), "none of the batch until it is all back");
        CollectionAssert.AreEqual(all, await opened.Thread.Run(opened.Listed));
        return new Work(deleting.First(batch.Count), deleting.Second(batch.Count), undoing.First(batch.Count), undoing.Second(batch.Count));
    }

    private static async Task<TestStash> TestStashOf(int count)
    {
        var stash = new TestStash();
        await stash.OpenCleanly();
        stash.Close();
        stash.AddPictures(count);
        return stash;
    }

    /// <summary>For each file phase, the fewest and the most files worked between two answers inside it.</summary>
    private sealed record Work((int Fewest, int Most) Holding, (int Fewest, int Most) Recycling, (int Fewest, int Most) PuttingBack, (int Fewest, int Most) Removing);

    /// <summary>
    /// What was done of a removal's two file phases at each answer: the second's files, counted at every one, and the
    /// first's, with what the stash listed, at one answer in each <c>every</c> and at the next.
    /// </summary>
    private sealed class AskedAllAlong(int every, Func<int> second, Func<(int First, List<long> Listed)> look)
    {
        private readonly List<int> seconds = [];
        private readonly List<(int Answer, int First)> firsts = [];

        public List<(int First, int Second, List<long> Listed)> Seen { get; } = [];

        public void Answer()
        {
            var (answer, done) = (seconds.Count, second());
            seconds.Add(done);
            if (answer % every < 2)
            {
                var (first, listed) = look();
                Seen.Add((first, done, listed));
                if (done == 0)
                {
                    firsts.Add((answer, first));
                }
            }
        }

        /// <summary>Between two answers in turn while the first phase worked, one answered between any two of its files.</summary>
        public (int Fewest, int Most) First(int files)
        {
            Assert.AreEqual(files - 1, seconds.Count(done => done == 0), "a read answered between any two items' files");
            return Extremes([.. firsts.Zip(firsts.Skip(1)).Where(pair => pair.Second.Answer == pair.First.Answer + 1).Select(pair => pair.Second.First - pair.First.First)]);
        }

        /// <summary>Between any two answers in turn while the second phase worked, its beginning counted as one.</summary>
        public (int Fewest, int Most) Second(int files)
        {
            // The last files, after the last answer, may be fewer than the others: no more than those is asked of them.
            List<int> during = [0, .. seconds.Where(done => done > 0)];
            Assert.IsLessThanOrEqualTo(during[1], files - during[^1], "the last files");
            return Extremes([.. during.Zip(during.Skip(1)).Select(pair => pair.Second - pair.First)]);
        }

        private static (int Fewest, int Most) Extremes(List<int> worked)
        {
            Assert.IsNotEmpty(worked, "no read was answered partway through the phase");
            return (worked.Min(), worked.Max());
        }
    }

    /// <summary>The stash's store with its thread in hand, so a check's read can look, and ask the next, on that thread.</summary>
    private sealed class OpenedStore : IDisposable
    {
        private OpenedStore(StoreThread thread, StoreContext store) => (Thread, Store) = (thread, store);

        public StoreThread Thread { get; }

        public StoreContext Store { get; }

        public static async Task<OpenedStore> Open(TestStash stash)
        {
            var thread = new StoreThread();
            try
            {
                var opened = await thread.Run(() => StoreOpen.Open(
                    stash.Folder, stash.RecycleBin, stash.Retry, stash.Clock, FinishedPicture.Render, null, MediaDecoder.ReadPicture, thread));
                Assert.IsTrue(opened.Succeeded, opened.Failure?.ToString());
                return new OpenedStore(thread, opened.Value.Store);
            }
            catch
            {
                thread.Dispose();
                throw;
            }
        }

        /// <summary>Every item listed, asked on the store's thread.</summary>
        public List<long> Listed()
        {
            var all = ItemQueries.All(Store);
            Assert.IsTrue(all.Succeeded, all.Failure?.ToString());
            return [.. all.Value!.Select(item => item.Id).Order()];
        }

        /// <summary>
        /// Runs <paramref name="change"/> with one read always queued behind it: each runs <paramref name="answer"/> and
        /// asks the next, until the change has ended.
        /// </summary>
        public async Task<T> Asking<T>(Func<T> change, Action answer)
        {
            var ended = false;
            var failed = default(Exception);
            void Read()
            {
                if (ended || failed is not null)
                {
                    return;
                }

                try
                {
                    answer();
                }
                catch (Exception e)
                {
                    failed = e;
                }

                Ask();
            }

            void Ask() => Thread.Read(() => { Read(); return true; });

            var result = await Thread.Run(() =>
            {
                Ask();
                var changed = change();
                ended = true;
                return changed;
            });
            return failed is null ? result : throw new AssertFailedException("A read asked while the change ran failed.", failed);
        }

        public void Dispose()
        {
            Thread.Run(() => { Store.Connection.Dispose(); return true; });
            Thread.Dispose();
        }
    }
}
