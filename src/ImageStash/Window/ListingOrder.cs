using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>The order of Hot or Recent, whichever shows, and the tag row for this stash.</summary>
internal sealed class ListingOrder
{
    private (Scope Scope, IReadOnlyList<long> Ids) held = (Scope.Recent, []);
    public TagChipOrder Tags { get; } = new();

    /// <summary>Hot and Recent hold their order while shown, taken at a summon and a scope choice (G4).</summary>
    public static bool Holds(Scope scope) => scope is Scope.Hot or Scope.Recent;

    public bool ReorderPending { get; private set; } = true;

    public bool HeldReadPending { get; private set; }

    public void RequestHeldOrder()
    {
        ReorderPending = true;
        HeldChanged();
    }

    public void HeldChanged() => HeldReadPending = true;

    /// <summary><paramref name="current"/>, <paramref name="scope"/>'s items as read, in the order it holds while shown.</summary>
    public IReadOnlyList<StashItem> Held(Scope scope, IReadOnlyList<StashItem> current)
    {
        // Another scope's order is no order for this one: what shows now takes its own.
        if (!ReorderPending && held.Scope == scope)
        {
            var byId = current.ToDictionary(item => item.Id);
            var kept = held.Ids.Where(byId.ContainsKey).Select(id => byId[id]);
            // A refresh can discover several arrivals: Recent appends the older ones first, as they came; Hot, the hottest.
            current = HeldOrder.Kept(kept, scope == Scope.Recent ? current.Reverse() : current, item => item.Id);
        }

        held = (scope, current.Select(item => item.Id).ToArray());
        ReorderPending = false;
        HeldReadPending = false;
        return current;
    }
}
