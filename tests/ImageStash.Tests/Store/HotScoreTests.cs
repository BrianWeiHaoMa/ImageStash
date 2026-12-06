using ImageStash.Store;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Store;

/// <summary>
/// Which items are hot and in what order (G4), read through the store's own query at the checks' clock: the score sums
/// each use halved every three days, a use within ten minutes of the item's previous use adds nothing, a use made with
/// other items counts one divided by their number, and 1.0 or more is hot. A capture's own copy is no use (G10); nothing is
/// stored for it (G28, G31), and the read is a fixed number of statements whatever the stash's size (E4).
/// </summary>
[TestClass]
public sealed class HotScoreTests
{
    [TestMethod]
    public async Task AHabitOverDaysIsHotAboveTwoUsesYesterdayWhileABurstLastWeekAndASingleUseAreNot()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var habit = await stash.Import("habit");
        var yesterday = await stash.Import("yesterday");
        var lastWeek = await stash.Import("last week");
        var once = await stash.Import("once");
        foreach (var daysAgo in new[] { 3, 2, 1 })
        {
            await Use(store, now.AddDays(-daysAgo), habit);
        }

        await Use(store, now.AddDays(-1).AddHours(-3), yesterday);
        await Use(store, now.AddDays(-1).AddHours(-2), yesterday);
        foreach (var hour in new[] { 0, 1, 2 })
        {
            await Use(store, now.AddDays(-7).AddHours(hour), lastWeek);
        }

        await Use(store, now.AddSeconds(-1), once);

        // Three uses a week ago count for less than one fresh use: neither the count nor the latest use decides.
        CollectionAssert.AreEqual(new[] { habit.Id, yesterday.Id }, await HotIds(store), "the habit first, then two uses yesterday; not the week-old burst, nor one use a second ago");
        stash.Clock.Now = now.AddSeconds(-1).AddMilliseconds(1);
        Assert.DoesNotContain(once.Id, await HotIds(store), "a picture used once is not hot a moment after its use");
    }

    [TestMethod]
    public async Task TheSameUsesReadAWeekLaterHaveLeftHot()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var picture = await stash.Import("picture");
        await Use(store, now.AddHours(-3), picture);
        await Use(store, now.AddHours(-2), picture);
        await Use(store, now.AddHours(-1), picture);
        CollectionAssert.AreEqual(new[] { picture.Id }, await HotIds(store), "three uses today");

        stash.Clock.Now = now.AddDays(7);

        Assert.IsEmpty(await HotIds(store), "nothing used since: a week on, its uses have decayed out of Hot");
    }

    [TestMethod]
    public async Task UsesTenMinutesApartCountOnceAndElevenMinutesApartTwice()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var burst = await stash.Import("burst");
        var apart = await stash.Import("apart");
        // Each use 9 minutes after the previous: within ten minutes of it, though the third is 18 after the first.
        foreach (var minute in new[] { 0, 9, 18 })
        {
            await Use(store, now.AddDays(-1).AddMinutes(minute), burst);
        }

        // A second later than the other's, so no use of one shares an act's time with the other (one act of two).
        foreach (var minute in new[] { 0, 11 })
        {
            await Use(store, now.AddDays(-1).AddMinutes(minute).AddSeconds(1), apart);
        }

        CollectionAssert.AreEqual(new[] { apart.Id }, await HotIds(store), "0, 9 and 18 minutes score as one use a day old, under 1.0; 0 and 11 as two");
        foreach (var minute in new[] { 30, 41 })
        {
            await Use(store, now.AddDays(-1).AddMinutes(minute), burst);
        }

        CollectionAssert.AreEqual(new[] { burst.Id, apart.Id }, await HotIds(store), "two more uses apart make the burst three uses, above the other's two");
    }

    [TestMethod]
    public async Task FortyCopiedTogetherOnThreeDaysAreNotHotWhileOneCopiedAloneIs()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var lot = new List<StashItem>();
        for (var i = 0; i < 40; i++)
        {
            lot.Add(await stash.Import($"lot {i}"));
        }

        var alone = await stash.Import("alone");
        foreach (var daysAgo in new[] { 3, 2, 1 })
        {
            await Use(store, now.AddDays(-daysAgo), [.. lot]);
            await Use(store, now.AddDays(-daysAgo).AddHours(1), alone);
        }

        CollectionAssert.AreEqual(new[] { alone.Id }, await HotIds(store), "each of the forty weighs a fortieth of a use each time");
    }

    [TestMethod]
    public async Task ACaptureCopiedOnlyByItsOwnCaptureIsNeverHot()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var capture = await stash.Capture("capture");

        var recent = await store.Recent();

        CollectionAssert.AreEqual(new[] { capture.Id }, recent.Value!.Select(item => item.Id).ToList(), "the capture is in Recent (G4)");
        Assert.IsEmpty(await HotIds(store), "but its own copy recorded no use, so it is not hot");
    }

    [TestMethod]
    public async Task HotReadsAsManyStatementsOverOneItemAsOverAThousand()
    {
        var one = await StatementsOfHot(1);
        var thousand = await StatementsOfHot(1000);

        Assert.AreEqual(one, thousand, "a fixed number of statements whatever the stash's size (E4)");
    }

    [TestMethod]
    public async Task SoftDeletedBatchSiblingDoesNotDepressSurvivingItemsHotScore()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var kept = await stash.Import("kept");
        var deleted = await stash.Import("deleted");
        await Use(store, now.AddDays(-1), kept, deleted);
        await Use(store, now.AddDays(-1).AddMinutes(20), kept, deleted);

        // Two shared uses a day ago score ~0.7937 each while both items are listed.
        Assert.IsEmpty(await HotIds(store));

        var marked = await store.Delete([deleted.Id]);
        Assert.IsTrue(marked.Single().Succeeded);

        // Soft-deleted sibling's uses are excluded immediately, before Delete Undo expires (G4, G18).
        CollectionAssert.AreEqual(new[] { kept.Id }, await HotIds(store));
    }

    [TestMethod]
    public async Task DuplicateSameMillisecondUsesOnOneItemCountAsOneItem()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var item = await stash.Import("dup");
        var t0 = now.AddDays(-2);
        await Use(store, t0, item);
        await Use(store, t0, item);
        await Use(store, t0.AddMinutes(20), item);

        // Distinct item_id per timestamp gives 1 item at t0 (~0.63 + ~0.63 = ~1.26 >= 1.0), not halved to ~0.945.
        CollectionAssert.AreEqual(new[] { item.Id }, await HotIds(store));
    }

    [TestMethod]
    public async Task FutureUseTimestampClampsAgeToZeroInsteadOfInflatingScore()
    {
        using var stash = new TestStash();
        var store = await stash.OpenCleanly();
        var now = stash.Clock.Now;
        var pairA = await stash.Import("pair a");
        var pairB = await stash.Import("pair b");
        var futureSingle = await stash.Import("future single");
        var twoUses = await stash.Import("two uses");

        // A 2-item batch use in the future clamps age to 0 -> weight 0.5 each (not >= 1.0).
        await Use(store, now.AddDays(10), pairA, pairB);
        // A single use far in the future clamps age to 0 -> weight 1.0 (never > 1.0 or +Infinity).
        await Use(store, now.AddDays(10000), futureSingle);
        // Two real uses a day ago score ~1.587, which must outrank the clamped 1.0 future use.
        await Use(store, now.AddDays(-1), twoUses);
        await Use(store, now.AddDays(-1).AddMinutes(20), twoUses);

        CollectionAssert.AreEqual(new[] { twoUses.Id, futureSingle.Id }, await HotIds(store));
    }

    private static async Task<int> StatementsOfHot(int count)
    {
        var (found, statements) = await StoreStatements.Count(now => $"""
            {CaptionedItems.Fill(now, count)};
            INSERT INTO uses (item_id, used_at) SELECT id, {now} - id FROM items;
            INSERT INTO uses (item_id, used_at) SELECT id, {now} - 3600000 - id FROM items;
            """, ItemQueries.Hot);
        Assert.IsTrue(found.Succeeded, found.Failure?.ToString());
        Assert.HasCount(count, found.Value!, "each item, used twice an hour apart, is hot");
        return statements;
    }

    private static async Task Use(StashStore store, DateTimeOffset at, params StashItem[] items) =>
        Assert.IsTrue((await store.RecordUses(items, at)).Succeeded);

    private static async Task<List<long>> HotIds(StashStore store)
    {
        var hot = await store.Hot();
        Assert.IsTrue(hot.Succeeded, hot.Failure?.ToString());
        return hot.Value!.Select(item => item.Id).ToList();
    }
}
