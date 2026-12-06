using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>The unfiltered tag order and the ranked search row held across refreshes.</summary>
internal sealed class TagChipOrder
{
    private static readonly StringComparer SameTag = StringComparer.OrdinalIgnoreCase;
    private IReadOnlyList<TagCount> unfiltered = [];
    private IReadOnlyList<TagCount>? typed;
    private IReadOnlyList<TagCount> pinnedPlaces = [];
    private IReadOnlyList<string> livePinned = [];
    private IReadOnlyList<string> storedPinned = [];
    private HashSet<string> pinnedSet = new(SameTag);
    private HashSet<string> storedPinnedSet = new(SameTag);
    private readonly List<string> newlyUnpinned = [];
    private bool takeUnfilteredOrder = true;
    private bool takePinnedOrder = true;
    private Dictionary<string, TagCount> live = new(SameTag);
    private Dictionary<string, int> carried = new(SameTag);
    private readonly HashSet<string> carriedAnywhere = new(SameTag);
    private string? matchedQuery;
    private int matchCount;

    public IReadOnlyList<TagCount> Live { get; private set; } = [];
    public IReadOnlyList<string> LivePinned => livePinned;
    public IReadOnlyList<string> StoredPinned => storedPinned;
    public int Revision { get; private set; }
    public Task PendingChoice { get; set; } = Task.CompletedTask;

    public bool IsPinned(string tag) => pinnedSet.Contains(tag);

    public bool HasPin(string tag) => storedPinnedSet.Contains(tag);

    public IReadOnlyList<TagCount> ShownPinned() => pinnedPlaces;

    public void Edited()
    {
        matchedQuery = null;
        Rerank();
        ClearPendingChoices();
    }

    /// <summary>Invalidates search-row places and matched query on Untagged toggle without discarding dead pinned places (G4, G5).</summary>
    public void UntaggedChanged()
    {
        matchedQuery = null;
        Rerank(resetPinnedPlaces: false);
        ClearPendingChoices();
    }

    /// <summary>Cancels queued tag-chip clicks without discarding held chip places (G5).</summary>
    public void CancelPendingChoices() => ClearPendingChoices();

    public void RequestOrder(bool matchesStillValid = false)
    {
        takeUnfilteredOrder = true;
        if (!matchesStillValid)
        {
            matchedQuery = null;
        }

        Rerank();
        ClearPendingChoices();
    }

    public void ForgetRead()
    {
        Live = [];
        live.Clear();
        livePinned = [];
        storedPinned = [];
        pinnedSet.Clear();
        storedPinnedSet = new(SameTag);
        newlyUnpinned.Clear();
        matchedQuery = null;
        carried.Clear();
        carriedAnywhere.Clear();
        matchCount = 0;
        ClearPendingChoices();
    }

    /// <summary>
    /// A tag renamed to another word (G4, G5): in the unfiltered order and the search row, its place takes
    /// the new name where it stands; a merged tag's place stays, to show grey once it has lost its last item, and the
    /// destination's own place counts, the destination joining the end of a row that had none. A pinned tag keeps its
    /// pinned place under the new word, or takes the source's pinned place when merged from a pinned tag into an
    /// unpinned one, leaving the other chips; merging a pinned tag into a pinned one leaves the source's dead place.
    /// </summary>
    public void Renamed(string from, string to, bool merged)
    {
        var fromPinned = pinnedSet.Contains(from);
        var toPinned = pinnedSet.Contains(to);
        var destinationPinned = fromPinned || toPinned;

        if (fromPinned)
        {
            pinnedSet.Remove(from);
            if (!toPinned || !merged)
            {
                pinnedSet.Add(to);
                pinnedPlaces = HeldOrder.Renamed(pinnedPlaces, place => place.Tag, from, to, (place, tag) => place with { Tag = tag }, SameTag);
            }
        }

        if (storedPinnedSet.Contains(from))
        {
            var nextStored = new HashSet<string>(storedPinnedSet, SameTag);
            nextStored.Remove(from);
            nextStored.Add(to);
            storedPinnedSet = nextStored;
            storedPinned = nextStored.ToList();
        }

        unfiltered = RenamedUnpinned(unfiltered, from, to, merged, destinationPinned);
        typed = typed is null ? null : RenamedUnpinned(typed, from, to, merged, destinationPinned);
    }

    /// <summary>
    /// Reorders <see cref="pinnedPlaces"/> in place before a refresh reconciles live pins, so zero-carrier dead pinned
    /// places stay in their unmoved slots.
    /// </summary>
    public void MovedPinned(string tag, string neighborTag, bool after)
    {
        if (SameTag.Equals(tag, neighborTag) || pinnedPlaces.Count < 2)
        {
            return;
        }

        var list = pinnedPlaces.ToList();
        var movedIndex = list.FindIndex(place => SameTag.Equals(place.Tag, tag));
        if (movedIndex < 0)
        {
            return;
        }

        var moved = list[movedIndex];
        list.RemoveAt(movedIndex);
        var anchorIndex = list.FindIndex(place => SameTag.Equals(place.Tag, neighborTag));
        if (anchorIndex < 0)
        {
            return;
        }

        list.Insert(after ? anchorIndex + 1 : anchorIndex, moved);
        pinnedPlaces = list;
    }

    private static IReadOnlyList<TagCount> RenamedUnpinned(
        IReadOnlyList<TagCount> places, string from, string to, bool merged, bool destinationPinned)
    {
        if (destinationPinned)
        {
            return places.Where(place => !SameTag.Equals(place.Tag, to)).ToList();
        }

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

    public void Counted(IReadOnlyList<TagCount> counts, IReadOnlyList<string>? pinned = null, IReadOnlyList<string>? stored = null)
    {
        Live = counts;
        live = counts.ToDictionary(count => count.Tag, SameTag);
        livePinned = pinned ?? [];
        storedPinned = stored ?? livePinned;
        var livePinnedCounts = livePinned.Where(live.ContainsKey).Select(tag => live[tag]).ToList();
        pinnedSet = livePinnedCounts.Select(tag => tag.Tag).ToHashSet(SameTag);
        storedPinnedSet = storedPinned.ToHashSet(SameTag);

        // Compare against pinnedPlaces (which survives ForgetRead across Move/Withdraw) so an unpin whose refresh failed still reaches the search row.
        foreach (var place in pinnedPlaces)
        {
            if (live.ContainsKey(place.Tag) && !pinnedSet.Contains(place.Tag)
                && !newlyUnpinned.Contains(place.Tag, SameTag))
            {
                newlyUnpinned.Add(place.Tag);
            }
        }

        if (takePinnedOrder)
        {
            pinnedPlaces = livePinnedCounts;
            takePinnedOrder = false;
        }
        else
        {
            pinnedPlaces = ReconcilePinnedPlaces(pinnedPlaces, livePinnedCounts);
        }

        var unpinnedCounts = counts.Where(count => !pinnedSet.Contains(count.Tag)).ToList();
        if (takeUnfilteredOrder)
        {
            unfiltered = unpinnedCounts;
            takeUnfilteredOrder = false;
        }
        else
        {
            unfiltered = KeepPlaces(unfiltered.Where(place => !pinnedSet.Contains(place.Tag)), unpinnedCounts);
        }

        if (typed is not null)
        {
            typed = typed.Where(place => !pinnedSet.Contains(place.Tag)).ToList();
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
    public void Rerank(bool resetPinnedPlaces = true)
    {
        typed = null;
        takePinnedOrder |= resetPinnedPlaces;
        newlyUnpinned.Clear();
    }

    public IReadOnlyList<TagCount> Shown(string query, bool searching, bool rank = true)
    {
        if (!searching)
        {
            newlyUnpinned.Clear();
            return unfiltered;
        }

        if (typed is not null)
        {
            if (newlyUnpinned.Count > 0)
            {
                var rankedNow = Ranked(query);
                var additions = rankedNow.Where(count => newlyUnpinned.Contains(count.Tag, SameTag)).ToList();
                newlyUnpinned.Clear();
                if (additions.Count > 0)
                {
                    typed = KeepPlaces(typed, additions);
                }
            }

            return KeepPlaces(typed);
        }

        newlyUnpinned.Clear();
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

    private IReadOnlyList<TagCount> KeepPlaces(IEnumerable<TagCount> places, IEnumerable<TagCount>? arrivals = null)
    {
        // Keep the old spelling as well as the position, so a revival cannot change the slot's width.
        var kept = places.Select(place => place with { Items = LiveTag(place.Tag)?.Items ?? 0 });
        return HeldOrder.Kept(kept, arrivals ?? [], place => place.Tag, SameTag);
    }

    private IReadOnlyList<TagCount> ReconcilePinnedPlaces(IReadOnlyList<TagCount> held, IReadOnlyList<TagCount> livePinnedCounts)
    {
        List<TagCount>? leadingDead = null;
        Dictionary<string, List<TagCount>>? trailingDead = null;
        string? anchor = null;

        foreach (var place in held)
        {
            if (pinnedSet.Contains(place.Tag))
            {
                anchor = place.Tag;
            }
            else if (!live.ContainsKey(place.Tag))
            {
                var dead = place with { Items = 0 };
                if (anchor is null)
                {
                    (leadingDead ??= []).Add(dead);
                }
                else
                {
                    trailingDead ??= new Dictionary<string, List<TagCount>>(SameTag);
                    if (!trailingDead.TryGetValue(anchor, out var list))
                    {
                        trailingDead[anchor] = list = [];
                    }

                    list.Add(dead);
                }
            }
        }

        if (leadingDead is null && trailingDead is null)
        {
            return livePinnedCounts;
        }

        var result = new List<TagCount>(livePinnedCounts.Count + (leadingDead?.Count ?? 0));
        if (leadingDead is not null)
        {
            result.AddRange(leadingDead);
        }

        foreach (var livePin in livePinnedCounts)
        {
            result.Add(livePin);
            if (trailingDead is not null && trailingDead.TryGetValue(livePin.Tag, out var after))
            {
                result.AddRange(after);
            }
        }

        return result;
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
        return [.. lit.Select(tag => live[tag]).Concat(completing).Concat(narrowing).Where(count => !pinnedSet.Contains(count.Tag))];
    }
}
