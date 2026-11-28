using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Where a search looks (G4, G5, G32), the one rule the Store's search, the lit chip and a scope's choice ask: with the
/// chosen scope first, a search lists that scope's matches and then the rest of the stash's, its chip stays lit and a
/// scope's chip or key keeps the words; with the whole stash, one list, All lit, and a scope's choice clears the search.
/// </summary>
public sealed partial class Listing
{
    private readonly Func<SearchLooksIn> searchLooksIn;

    /// <summary>A search starts in the chosen scope: Settings has it look there first (G4, G32).</summary>
    public bool SearchStartsInScope => searchLooksIn() == SearchLooksIn.ChosenScopeFirst;

    /// <summary>The chip that is lit: the scope, or All while a search or Untagged is active and the search looks in the whole stash (G5).</summary>
    public Scope LitChip => ShowingSearch && !SearchStartsInScope ? Scope.All : Scope;

    /// <summary>
    /// Where in <see cref="Items"/> the matches from elsewhere in the stash begin, after the chosen scope's (G4); null while
    /// the items are one list: no search, a search in All, or one looking in the whole stash.
    /// </summary>
    public int? ElsewhereStart { get; private set; }

    /// <summary>How many of <see cref="Items"/> are matches from elsewhere in the stash (G4); 0 while they are one list.</summary>
    public int ElsewhereCount => ElsewhereStart is { } start ? Items.Count - start : 0;

    /// <summary>The items and where the matches from elsewhere begin among them, as one load left them, read together.</summary>
    internal (IReadOnlyList<StashItem> Items, int? ElsewhereStart) ItemsAndElsewhere
    {
        get
        {
            lock (gate)
            {
                return (Items, ElsewhereStart);
            }
        }
    }

    /// <summary>
    /// A scope's chip or its key, the person's choice (G4, G5): while a search or Untagged is active and starts in the
    /// scope, another scope keeps it and lists that scope's matches first; the scope already lit, or a search looking in
    /// the whole stash, clears the search and Untagged and shows the scope (<see cref="ShowScope(Scope, bool)"/>).
    /// </summary>
    public Task ChooseScope(Scope scope) => ChooseScope(scope, input: null);

    internal Task ChooseScope(Scope scope, long? input)
    {
        if (!ShowingSearch || !SearchStartsInScope || scope == Scope)
        {
            return ShowScope(scope, byPerson: true, input);
        }

        using var acting = UserAct.Begin(ScopeAct);
        CountChange(true, input);
        lock (gate)
        {
            SetScope(scope, byPerson: true, keepSearch: true);
        }

        // Told at once, as a tag chip's choice is, so the chip lit is the scope the next click is judged against.
        return Load(keepSelection: false, showPendingQuery: true, selectionAt: input);
    }

    /// <summary>
    /// Settings changed where a search looks (G32): a search or Untagged filter showing is listed again at once under the
    /// choice in effect, its order, where the matches from elsewhere begin, its lit chip and its chips, a row a chip's use
    /// holds keeping its places; the selection kept where it is still listed, as the window left it (G1); with no search
    /// and Untagged off, nothing shown depends on it.
    /// </summary>
    public Task SearchLooksInChanged()
    {
        using var acting = UserAct.Begin(SearchAct);
        lock (gate)
        {
            if (!ShowingSearch)
            {
                return Task.CompletedTask;
            }

            order.Tags.Rerank();
        }

        return Load(keepSelection: true, showPendingQuery: true);
    }

    /// <summary>The scope a search in <paramref name="scope"/> lists first: none in All or when it looks in the whole stash.</summary>
    private SearchFirst SearchFirstIn(Scope scope) => !SearchStartsInScope ? SearchFirst.WholeStash : scope switch
    {
        Scope.Hot => SearchFirst.Hot,
        Scope.Recent => SearchFirst.Recent,
        Scope.Favorites => SearchFirst.Favorites,
        _ => SearchFirst.WholeStash,
    };

    /// <summary>
    /// What the rows of <paramref name="scope"/>, <paramref name="query"/> and <paramref name="untaggedOnly"/> are read as:
    /// a search or Untagged filter is one view per scope it lists first, every search in the whole stash one with All's,
    /// so keys wait for the rows asked (G8).
    /// </summary>
    private (Scope Scope, string Query, bool UntaggedOnly) ListingView(Scope scope, string query, bool untaggedOnly) =>
        !IsSearchOrUntagged(query, untaggedOnly)
            ? (scope, "", false)
            : (SearchFirstIn(scope) == SearchFirst.WholeStash ? Scope.All : scope, query, untaggedOnly);
}
