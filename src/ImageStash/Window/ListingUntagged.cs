using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The Untagged filter beside the search (G4, G5): one piece of listing state, never a tag, never a word of the query,
/// and never stored (G31, G36). While it is on, the listing behaves as a search listing only items that carry no tag
/// (narrowed by any words in the box), and <see cref="UntaggedCount"/> carries the stash-wide count read with the tag
/// catalogue in the listing's one store read.
/// </summary>
public sealed partial class Listing
{
    /// <summary>The label for the Untagged filter, defined once for the no-match state, its entry, and its chip (G4, G5).</summary>
    public const string UntaggedLabel = "Untagged";

    /// <summary>Whether the listing is filtered to pictures that carry no tag (G5).</summary>
    public bool UntaggedOnly { get; private set; }

    /// <summary>How many listed items in the whole stash carry no tag, read with the tag catalogue (G4).</summary>
    public int UntaggedCount { get; private set; }

    /// <summary>Whether the listing is a search's: the search box has words, or Untagged is on (G4, G5).</summary>
    public bool ShowingSearch => IsSearchOrUntagged(Query, UntaggedOnly);

    /// <summary>Changes whenever the chip row next takes its order (summon, scope choice, search edit, clear or stash replace).</summary>
    internal (object Owner, int Revision) ChipOrderKey => (order.Tags, order.Tags.OrderRevision);

    /// <summary>Whether there is a search to clear: any text in the box (spaces included) or Untagged on (G2, G5).</summary>
    public static bool HasClearableSearch(string searchText, bool untaggedOnly) =>
        searchText.Length > 0 || untaggedOnly;

    /// <summary>
    /// The tags an import, drop, paste or drop card gives new items (G5, G11): the lit chips' tags, or none while
    /// Untagged is on so new pictures come in untagged and nothing says anything about tags.
    /// </summary>
    public IReadOnlyList<string> ImportTags => UntaggedOnly ? [] : LitTags;

    /// <summary>Turns the Untagged filter on or off, counting the change at once as the person's (G5, G8, G12).</summary>
    public Task SetUntaggedOnly(bool on) => SetUntaggedOnly(on, input: null);

    /// <summary>Toggles the Untagged filter on or off (G5).</summary>
    public Task ToggleUntagged() => SetUntaggedOnly(!UntaggedOnly, input: null);

    /// <summary>
    /// Clears the search box's words and turns Untagged off together (G2, G5): the one operation Esc's clear and the
    /// no-match state's Clear call, counting as the person's change and returning to the chosen scope.
    /// </summary>
    public Task ClearSearch()
    {
        using var acting = UserAct.Begin(SearchAct);
        lock (gate)
        {
            if (!HasClearableSearch())
            {
                return Task.CompletedTask;
            }

            ClearSearchState();
            order.Tags.Edited();
        }

        CountChange(true);
        QueryChangedByWindow?.Invoke();
        return Load(keepSelection: false, showPendingQuery: true);
    }

    internal Task SetUntaggedOnly(bool on, long? input)
    {
        using var acting = UserAct.Begin(SearchAct);
        lock (gate)
        {
            if (UntaggedOnly == on)
            {
                return Task.CompletedTask;
            }

            UntaggedOnly = on;
            order.Tags.CancelPendingChoices();
        }

        CountChange(true, input);
        return Load(keepSelection: false, showPendingQuery: true, selectionAt: input);
    }

    /// <summary>The one place that clears both query words and Untagged together (G1, G2, G4, G5, G12).</summary>
    private void ClearSearchState()
    {
        Query = "";
        UntaggedOnly = false;
    }

    private bool HasClearableSearch() => HasClearableSearch(Query, UntaggedOnly);

    private static bool IsSearchOrUntagged(string query, bool untaggedOnly) =>
        ItemSearch.IsSearch(query) || untaggedOnly;

    private void ClearUntaggedCount() => UntaggedCount = 0;

    private void ApplyUntaggedCount(int count) => UntaggedCount = count;
}
