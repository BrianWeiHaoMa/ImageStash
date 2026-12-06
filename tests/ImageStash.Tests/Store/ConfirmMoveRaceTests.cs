using System.Reflection;
using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// <see cref="StashStore.Confirm"/> under concurrent <see cref="MoveStage"/> transitions (G8, G35, Composition: Store):
/// never runs SQLite statements off <see cref="StoreThread"/>, never returns a null-failure <see cref="Outcome{T}"/>,
/// preserves G8's unchanged-item fallback when the open store is unreadable, and refuses when spent or closed.
/// </summary>
[TestClass]
public sealed class ConfirmMoveRaceTests
{
    [TestMethod]
    public async Task FlippingMoveStageConcurrentlyWithConfirmRunsZeroOffThreadReadsAndProducesZeroNullOutcomes()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.Import("cat");
        var context = ContextOf(store);
        var storeThreadId = await context.Thread.Run(() => Environment.CurrentManagedThreadId);
        var offThreadStatements = 0;
        SQLitePCL.raw.sqlite3_trace(
            context.Connection.Handle,
            (SQLitePCL.strdelegate_trace)((_, _) =>
            {
                if (Environment.CurrentManagedThreadId != storeThreadId)
                {
                    Interlocked.Increment(ref offThreadStatements);
                }
            }),
            null);

        using var stop = new CancellationTokenSource();
        var flipper = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await context.Thread.Run(() =>
                {
                    context.MoveStage = MoveStage.Copying;
                    // Hold an active transaction briefly while flipping back to None to catch any off-thread SQLite read.
                    using var tx = context.Connection.BeginTransaction();
                    context.MoveStage = MoveStage.None;
                    tx.Commit();
                    return true;
                });
            }
        });

        try
        {
            for (var i = 0; i < 400; i++)
            {
                using var confirmed = await store.Confirm([cat], "Copy");
                var answer = confirmed.Items.Single();
                if (answer.Succeeded)
                {
                    Assert.IsNotNull(answer.Value, "Succeeded confirmation must never have null Value");
                }
                else
                {
                    Assert.IsNotNull(answer.Failure);
                    Assert.IsTrue(answer.Failure.Refused);
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await flipper;
        }

        Assert.AreEqual(0, offThreadStatements, "Confirm must never execute SQLite statements off StoreThread");
    }

    [TestMethod]
    public async Task UnreadableOpenStorePreservesUnchangedItemFallbackWhileSpentAndClosedStoresRefuse()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var cat = await stash.Import("cat");
        var context = ContextOf(store);

        // Unreadable open store: unchanged item still hands over (G8).
        using (stash.HoldStore())
        {
            using var fallback = await store.Confirm([cat], "Copy");
            Assert.IsTrue(fallback.Items.Single().Succeeded, fallback.Items.Single().Failure?.Sentence);
            Assert.AreEqual(cat.Id, fallback.Items.Single().Value!.Id);
        }

        // Spent store refuses rather than falling back to AsHandedIn.
        await context.Thread.Run(() => { context.ImportSpent = true; return true; });
        using (var spent = await store.Confirm([cat], "Copy"))
        {
            var answer = spent.Items.Single();
            Assert.IsFalse(answer.Succeeded);
            Assert.IsTrue(answer.Failure!.Refused);
            Assert.AreEqual(StashImport.InProgress, answer.Failure.Reason);
        }

        // Reset ImportSpent and dispose: closing/closed store refuses rather than falling back.
        await context.Thread.Run(() => { context.ImportSpent = false; return true; });
        store.Dispose();
        using (var closed = await store.Confirm([cat], "Copy"))
        {
            var answer = closed.Items.Single();
            Assert.IsFalse(answer.Succeeded);
            Assert.IsTrue(answer.Failure!.Refused);
            Assert.AreEqual(StoreThread.ClosedReason, answer.Failure.Reason);
        }
    }

    private static StoreContext ContextOf(StashStore store) =>
        (StoreContext)typeof(StashStore).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(store)!;
}
