using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>The unfiltered tag order and the ranked search row held across refreshes.</summary>
internal sealed class TagChipOrder
{
    private static readonly StringComparer SameTag = StringComparer.OrdinalIgnoreCase;
    private IReadOnlyList<TagCount> unfiltered = [];
    private IReadOnlyList<TagCount>? typed;
    private bool takeUnfilteredOrder = true;
    private Dictionary<string, TagCount> live = new(SameTag);
    private Dictionary<string, int> carried = new(SameTag);
    private readonly HashSet<string> carriedAnywhere = new(SameTag);
    private string? matchedQuery;
    private int matchCount;

    public IReadOnlyList<TagCount> Live { get; private set; } = [];
    public int Revision { get; private set; }
    public Task PendingChoice { get; set; } = Task.CompletedTask;

    public void Edited()
    {
        typed = null;
        ClearPendingChoices();
    }

    /// <summary>Cancels queued tag-chip clicks without discarding held chip places (G5).</summary>
    public void CancelPendingChoices() => ClearPendingChoices();

    public void RequestOrder()
    {
        takeUnfilteredOrder = true;
        Edited();
    }

    public void ForgetRead()
    {
        Live = [];
        live.Clear();
        matchedQuery = null;
        carried.Clear();
        carriedAnywhere.Clear();
        matchCount = 0;
        ClearPendingChoices();
    }

    /// <summary>
    /// A tag renamed to another word (G4, G5): in the unfiltered order and the search row, its place takes
    /// the new name where it stands; a merged tag's place stays, to show grey once it has lost its last item, and the
    /// destination's own place counts, the destination joining the end of a row that had none.
    /// </summary>
    public void Renamed(string from, string to, bool merged)
    {
        unfiltered = Renamed(unfiltered, from, to, merged);
        typed = typed is null ? null : Renamed(typed, from, to, merged);
    }

    private static IReadOnlyList<TagCount> Renamed(IReadOnlyList<TagCount> places, string from, string to, bool merged)
    {
        if (merged)
        {
            return places.Any(place => SameTag.Equals(place.Tag, to)) ? places : [.. places, new TagCount(to, 0)];
        }

        return HeldOrder.Renamed(places, place => place.Tag, from, to, (place, tag) => place with { Tag = tag }, SameTag);
    }

    public TagCount? LiveTag(string tag) => live.GetValueOrDefault(tag);

    public IReadOnlyList<string> Lit(string query) => ItemSearch.LitTags(query, live.Keys);

    public bool? FilterAvailability(string tag, string query, bool searching, bool lit)
    {
        if (!live.ContainsKey(tag))
        {
            return false;
        }

        if (!searching || lit)
        {
            return true;
        }

        if (ItemSearch.UnfinishedLastWord(query, live.Keys) is { } fragment && ItemSearch.Contains(tag, fragment))
        {
            return true;
        }

        return matchedQuery == query ? carriedAnywhere.Contains(tag) : null;
    }

    public void Counted(IReadOnlyList<TagCount> counts)
    {
        Live = counts;
        live = counts.ToDictionary(count => count.Tag, SameTag);
        if (takeUnfilteredOrder)
        {
            unfiltered = counts;
            takeUnfilteredOrder = false;
        }
        else
        {
            unfiltered = KeepPlaces(unfiltered, counts);
        }
    }

    /// <summary>
    /// A search's matches, read (G5): the narrowing tags are counted over the matches listed first, the chosen scope's
    /// before <paramref name="elsewhereStart"/>, or every match where that scope lists none or the matches are one list;
    /// a chip is grey only for a tag no match anywhere carries.
    /// </summary>
    public void Matched(string query, IReadOnlyList<StashItem> matches, int? elsewhereStart)
    {
        var first = elsewhereStart is > 0 and var start ? matches.Take(start).ToList() : matches;
        matchedQuery = query;
        matchCount = first.Count;
        carried.Clear();
        foreach (var tag in first.SelectMany(item => item.Tags))
        {
            carried[tag] = carried.GetValueOrDefault(tag) + 1;
        }

        carriedAnywhere.Clear();
        carriedAnywhere.UnionWith(matches.SelectMany(item => item.Tags));
    }

    /// <summary>Ranks the search row afresh at its next showing without cancelling queued chip clicks (G5).</summary>
    public void Rerank() => typed = null;

    public IReadOnlyList<TagCount> Shown(string query, bool searching, bool rank = true)
    {
        if (!searching)
        {
            return unfiltered;
        }

        if (typed is not null)
        {
            return KeepPlaces(typed);
        }

        var ranked = Ranked(query);
        if (rank)
        {
            typed = ranked;
        }

        return ranked;
    }

    private void ClearPendingChoices()
    {
        Revision++;
        PendingChoice = Task.CompletedTask;
    }

    private IReadOnlyList<TagCount> KeepPlaces(IReadOnlyList<TagCount> places, IEnumerable<TagCount>? arrivals = null)
    {
        // Keep the old spelling as well as the position, so a revival cannot change the slot's width.
        var kept = places.Select(place => place with { Items = LiveTag(place.Tag)?.Items ?? 0 });
        return HeldOrder.Kept(kept, arrivals ?? [], place => place.Tag, SameTag);
    }

    private IReadOnlyList<TagCount> Ranked(string query)
    {
        var lit = Lit(query);
        var used = lit.ToHashSet(SameTag);
        var fragment = ItemSearch.UnfinishedLastWord(query, live.Keys);
        var completing = fragment is null ? [] : Live.Where(count => ItemSearch.Contains(count.Tag, fragment) && used.Add(count.Tag)).ToList();
        var narrowing = matchedQuery == query
            ? Live.Where(count => !used.Contains(count.Tag) && carried.GetValueOrDefault(count.Tag) is > 0 and var n && n < matchCount)
                .OrderByDescending(count => carried[count.Tag])
                .ThenByDescending(count => count.Items)
                .ThenBy(count => count.Tag, SameTag)
                .Select(count => count with { Items = carried[count.Tag] })
            : Enumerable.Empty<TagCount>();
        return [.. lit.Select(tag => live[tag]), .. completing, .. narrowing];
    }
}
