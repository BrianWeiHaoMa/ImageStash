using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The listing's pinned tag places (G4, G5): held apart from <see cref="Listing.Chips"/> in pin order, each with its
/// live item count or zero for a dead place that stays until the row next takes an order afresh. A pinned tag stays in
/// <see cref="Listing.Tags"/>, <see cref="Listing.LitTags"/> and <see cref="Listing.ImportTags"/> as a live tag, and
/// its filter availability uses <see cref="Listing.CanFilterTag"/> alone.
/// </summary>
public sealed partial class Listing
{
    /// <summary>
    /// The pinned section's places in pin order; empty while no pinned place exists. A zero count marks a dead place
    /// (a pinned tag that lost its last item or a merged pinned source) until the row next takes an order afresh.
    /// </summary>
    public IReadOnlyList<TagCount> PinnedChips { get; private set; } = [];

    /// <summary>Whether <paramref name="tag"/> is among the live pinned tags read from the stash, ignoring case.</summary>
    public bool IsPinned(string tag) => order.Tags.IsPinned(tag);

    /// <summary>Whether <paramref name="tag"/> is pinned in the stash, including a dormant pin with no live carrier, ignoring case (G17).</summary>
    internal bool HasPin(string tag) => order.Tags.HasPin(tag);

    /// <summary>Reorders held pinned places before <see cref="Refresh"/> reconciles them, keeping dead pinned places in their slots.</summary>
    internal void PinnedTagMoved(string tag, string neighborTag, bool after)
    {
        lock (gate)
        {
            order.Tags.MovedPinned(tag, neighborTag, after);
        }
    }

    private void ClearPinnedChips() => PinnedChips = [];

    /// <summary>Applies a freshly requested chip order in memory on a summon that needed no store read (G4).</summary>
    private bool RefreshShownChips()
    {
        order.Tags.Counted(Tags, order.Tags.LivePinned, order.Tags.StoredPinned);
        var nextChips = order.Tags.Shown(Query, IsSearch);
        var nextPinned = order.Tags.ShownPinned();
        var changed = !Chips.SequenceEqual(nextChips) || !PinnedChips.SequenceEqual(nextPinned);
        if (changed)
        {
            Chips = nextChips;
            PinnedChips = nextPinned;
        }

        return changed;
    }
}
