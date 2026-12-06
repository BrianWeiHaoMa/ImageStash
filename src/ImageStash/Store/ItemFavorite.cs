using System.Collections.Immutable;

namespace ImageStash.Store;

/// <summary>
/// The favorite flag (F9, G17). A drop on Favorites or explicit menu entry sets it via <see cref="Set"/>;
/// <c>Ctrl+D</c>'s toggle (a mixed selection becoming all favorites) runs atomically in one transaction via
/// <see cref="Toggle"/> over the currently listed targets.
/// </summary>
internal static class ItemFavorite
{
    public const string AddAction = "Add to Favorites";
    public const string RemoveAction = "Remove from Favorites";
    private const string UndoAddAction = "Undo adding to Favorites";
    private const string UndoRemoveAction = "Undo removing from Favorites";

    /// <summary>Sets the flag on each listed item; an item already so is left as it is.</summary>
    public static ItemFactResult Set(StoreContext store, IReadOnlyList<StashItem> items, bool favorite) =>
        ItemFactChange.Apply(store, ActionFor(favorite), UndoActionFor(favorite), items,
            listed => [.. listed.Select(item => SetFlag(store, item, favorite)).OfType<ItemFactDelta>()]);

    /// <summary>Whether every item is a favorite (G17).</summary>
    public static bool AllFavorites(IReadOnlyList<StashItem> items) => items.Count > 0 && items.All(item => item.Favorite);

    /// <summary>
    /// Toggles the flag atomically inside one transaction over the currently listed targets: while any listed target
    /// is not a favorite, every listed target becomes one; else none stays one (G17). Deleted siblings are refused by
    /// name without biasing the surviving targets' direction (G35).
    /// </summary>
    public static ItemFactResult Toggle(StoreContext store, IReadOnlyList<StashItem> items)
    {
        var fallbackFavorite = !AllFavorites(items);
        var fallbackAction = ActionFor(fallbackFavorite);
        var fallbackUndo = UndoActionFor(fallbackFavorite);
        var attemptedAction = fallbackAction;
        var attemptedUndo = fallbackUndo;
        var distinct = items.Select(item => new ItemFactTarget(item.Id, item.NameOrFileName)).DistinctBy(item => item.Id).ToList();
        var committed = store.Change(fallbackAction, () =>
        {
            var (listed, failures) = ItemFactChange.Listed(store, fallbackAction, distinct);
            var favorite = listed.Count > 0
                ? !listed.All(item => IsFavorite(store, item.Id))
                : fallbackFavorite;
            var action = ActionFor(favorite);
            var undoAction = UndoActionFor(favorite);
            attemptedAction = action;
            attemptedUndo = undoAction;
            if (action != fallbackAction && failures.Count > 0)
            {
                foreach (var id in failures.Keys.ToList())
                {
                    failures[id] = failures[id] with { Action = action };
                }
            }

            var changes = listed.Select(item => SetFlag(store, item, favorite)).OfType<ItemFactDelta>().ToImmutableArray();
            return (Failures: failures, Changes: changes, UndoAction: undoAction);
        });

        if (!committed.Succeeded)
        {
            var failure = committed.Failure with { Action = attemptedAction };
            return new ItemFactResult(store, attemptedUndo, [.. items.Select(_ => Outcome.Fail(failure))], []);
        }

        var (notListed, changes, undoAction) = committed.Value;
        return new ItemFactResult(store, undoAction,
            [.. items.Select(item => notListed.TryGetValue(item.Id, out var failure) ? Outcome.Fail(failure) : Outcome.Done)],
            changes);
    }

    /// <summary>Sets a listed item's flag and reports its previous value only if the write changes it.</summary>
    public static ItemFactDelta? SetFlag(StoreContext store, ItemFactTarget item, bool favorite)
    {
        var changed = store.Execute(
            "UPDATE items SET favorite = $favorite WHERE id = $id AND (favorite <> 0) <> $favorite",
            ("$id", item.Id), ("$favorite", favorite));
        return changed == 0 ? null : new ItemFactDelta(item, [], [], !favorite);
    }

    private static bool IsFavorite(StoreContext store, long id) =>
        store.Query("SELECT favorite FROM items WHERE id = $id", r => r.GetBoolean(0), ("$id", id)).FirstOrDefault();

    private static string ActionFor(bool favorite) => favorite ? AddAction : RemoveAction;

    private static string UndoActionFor(bool favorite) => favorite ? UndoAddAction : UndoRemoveAction;
}
