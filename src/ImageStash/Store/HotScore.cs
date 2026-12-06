namespace ImageStash.Store;

/// <summary>
/// How hot an item is at a moment, and which items are hot (G4): the score is the sum, over the item's uses (G10), of one
/// half raised to the use's age divided by three days; a use within ten minutes of the item's previous use adds nothing,
/// and a use one handoff, copy or drag-out made on several items counts one divided by their number. An item scoring
/// 1.0 or more is hot. The one home of those numbers: Hot's listing, and anything else asking how hot an item is, reads
/// them here. Nothing is stored: the score is read from the uses the store keeps, the uses of one act being the rows
/// that share its recorded time, counted as the store holds them when the score is read.
/// </summary>
internal static class HotScore
{
    private const double HalfLifeMilliseconds = 3 * 24 * 60 * 60 * 1000.0;
    private const long BurstMilliseconds = 10 * 60 * 1000;
    private const double Hot = 1.0;

    /// <summary>
    /// The score at <paramref name="at"/> of every item with a use, in one statement over every use whatever the stash's
    /// size (E4), inside the caller's read.
    /// </summary>
    public static Dictionary<long, double> Read(StoreContext store, DateTimeOffset at)
    {
        var uses = store.Query(
            $"SELECT u.item_id, u.used_at FROM uses u JOIN items i ON i.id = u.item_id WHERE {StashItem.NotDeleted} ORDER BY u.item_id, u.used_at",
            r => (Item: r.GetInt64(0), At: r.GetInt64(1)));
        var itemsPerAct = new Dictionary<long, int>();
        (long Item, long At)? previous = null;
        foreach (var use in uses)
        {
            if (previous is not { } before || before.Item != use.Item || before.At != use.At)
            {
                itemsPerAct[use.At] = itemsPerAct.GetValueOrDefault(use.At) + 1;
            }

            previous = use;
        }

        // Finer than the stored milliseconds; future timestamps clamp to age zero, worth 1.0.
        var now = (at - DateTimeOffset.UnixEpoch).TotalMilliseconds;
        var scores = new Dictionary<long, double>();
        previous = null;
        foreach (var use in uses)
        {
            var adds = previous is not { } before || before.Item != use.Item || use.At - before.At > BurstMilliseconds;
            var age = Math.Max(0.0, now - use.At);
            var weight = adds ? Math.Pow(0.5, age / HalfLifeMilliseconds) / itemsPerAct[use.At] : 0;
            scores[use.Item] = scores.GetValueOrDefault(use.Item) + weight;
            previous = use;
        }

        return scores;
    }

    /// <summary>
    /// The hot ones of <paramref name="items"/> by <paramref name="scores"/>, the highest score first; equal scores keep
    /// the order <paramref name="items"/> gives.
    /// </summary>
    public static List<StashItem> Hottest(IEnumerable<StashItem> items, IReadOnlyDictionary<long, double> scores) =>
        items.Where(item => scores.GetValueOrDefault(item.Id) >= Hot).OrderByDescending(item => scores[item.Id]).ToList();
}
