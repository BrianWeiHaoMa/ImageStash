using ImageStash.Layers;
using ImageStash.Media;

namespace ImageStash.Store;

/// <summary>How many uses an item has recorded and when the latest was, in UTC; 0 and null while it has none (G19, G10).</summary>
public sealed record UseHistory(int Count, DateTimeOffset? Latest);

/// <summary>The scope whose matches a search lists first (G4); the whole stash for one list, as in All.</summary>
public enum SearchFirst
{
    WholeStash,
    Hot,
    Recent,
    Favorites,
}

/// <summary>
/// A search's matches as one list: those the scope it started in lists, then, from <paramref name="ElsewhereStart"/>,
/// the matches from elsewhere in the stash; null while they are one list, the whole stash's (G4).
/// </summary>
public sealed record SearchMatches(IReadOnlyList<StashItem> Items, int? ElsewhereStart);

/// <summary>The stash-wide tag catalogue, untagged item count, live pinned tags in pin order, and every stored pin (including dormant zero-carrier pins), read together (G4, G17).</summary>
internal sealed record TagCatalogue(IReadOnlyList<TagCount> Tags, int Untagged, IReadOnlyList<string> Pinned, IReadOnlyList<string>? StoredPinned = null);

/// <summary>
/// The visible rows and the stash-wide tag catalogue (with the untagged item count) as of the same store read; a search's
/// rows carry where its matches from elsewhere begin (<see cref="SearchMatches"/>), every other read's null.
/// </summary>
internal sealed record StoreListing(Outcome<IReadOnlyList<StashItem>> Items, Outcome<TagCatalogue> Catalogue,
    (long Commits, long FileSteps) Version)
{
    public int? ElsewhereStart { get; init; }
}

/// <summary>
/// What Edit opens on: the item as the stash lists it; its original, where it is now, to be opened read-only (R3), with
/// the original's record; the committed layers; the layers the picture on disk was rendered from, which differ while a
/// Save has not caught up (State: A live failure); the format the finished picture is rendered in (F3); and the
/// original's content hash, which tells the editor's reads of the path whether the file there is still the original.
/// </summary>
public sealed record ItemForEdit(StashItem Item, string OriginalPath, MediaFacts OriginalFacts, LayerList Layers, LayerList RenderedLayers, ImageFormat FinishedFormat, byte[] OriginalSha256);

/// <summary>
/// The scopes, Hot by <see cref="HotScore"/>, and the search in G4's and G5's orders, one item by its identity, a handoff's items confirmed by identity
/// (G8), and the use history Recent is ordered by (G10). Each query is a fixed number of statements over the whole
/// stash, whatever its size (E4); the confirmation, two for each item handed in, each by its identity.
/// </summary>
internal static class ItemQueries
{
    // Newest-added first, equal times the later identity first: All's and Favorites' order, and the search's for its never-used matches (G4).
    private const string NewestAdded = "i.added_at DESC, i.id DESC";

    /// <summary>Every item, newest-added first; equal times put the later identity first.</summary>
    public static Outcome<IReadOnlyList<StashItem>> All(StoreContext store) =>
        Listed(store, "List the stash", $"SELECT {StashItem.Columns} FROM items i WHERE {StashItem.NotDeleted} ORDER BY {NewestAdded}");

    /// <summary>Every favorite, newest-added first, as All orders them (G4).</summary>
    public static Outcome<IReadOnlyList<StashItem>> Favorites(StoreContext store) =>
        Listed(store, "List favorites", $"SELECT {StashItem.Columns} FROM items i WHERE {StashItem.NotDeleted} AND i.favorite = 1 ORDER BY {NewestAdded}");

    /// <summary>
    /// Every item with at least one use, by its latest use, and every unused arrival marked for Recent (a capture,
    /// Stash clipboard image, or a small paste or drop into the window), by when it was added, newest first in one
    /// order; equal times put the later identity first (G4). One statement over the whole stash (E4).
    /// </summary>
    public static Outcome<IReadOnlyList<StashItem>> Recent(StoreContext store) =>
        Listed(store, "List recent items", $"""
            SELECT {StashItem.Columns} FROM items i LEFT JOIN uses u ON u.item_id = i.id
            WHERE {StashItem.NotDeleted} GROUP BY i.id
            HAVING {RecentAt("MAX(u.used_at)")} IS NOT NULL
            ORDER BY {RecentAt("MAX(u.used_at)")} DESC, i.id DESC
            """);

    /// <summary>
    /// The one home of Recent's membership and order (G4), for its list and for a search's matches in it: an item's time
    /// there, given <paramref name="latestUse"/>, the SQL of its latest use, is that use, or, while it has none and it
    /// arrived marked for Recent, when it was added; null while Recent does not list it.
    /// </summary>
    private static string RecentAt(string latestUse) => $"COALESCE({latestUse}, CASE WHEN i.added_by_capture = 1 THEN i.added_at END)";

    /// <summary>
    /// Every item hot at the store clock's moment (<see cref="HotScore"/>), the highest score first; equal scores by the
    /// latest use, newest first, then the later identity first (G4). A fixed number of statements over the whole stash (E4).
    /// </summary>
    public static Outcome<IReadOnlyList<StashItem>> Hot(StoreContext store) =>
        store.Read<IReadOnlyList<StashItem>>("List hot items", () =>
        {
            var scores = HotScore.Read(store, store.Clock.GetUtcNow());
            var used = StashItem.Load(store, $"""
                SELECT {StashItem.Columns} FROM items i JOIN uses u ON u.item_id = i.id
                WHERE {StashItem.NotDeleted} GROUP BY i.id
                ORDER BY MAX(u.used_at) DESC, i.id DESC
                """);
            return HotScore.Hottest(used, scores);
        });

    /// <summary>
    /// The items matching every word of <paramref name="query"/> (G5) as one list over the whole stash, in G4's order for
    /// search results: first those where every word starts a word of the name, of one tag or of one layer's text, then the
    /// others; in each, the items with a use by their latest, newest first, then the never-used ones newest-added first,
    /// equal times putting the later identity first. With no words, every item as <see cref="All"/> lists them.
    /// </summary>
    public static Outcome<IReadOnlyList<StashItem>> Search(StoreContext store, string query)
    {
        var found = Search(store, query, SearchFirst.WholeStash);
        return found.Succeeded ? Outcome<IReadOnlyList<StashItem>>.Of(found.Value!.Items) : found.Failure!;
    }

    /// <summary>
    /// The items matching every word of <paramref name="query"/> (G5), found across the whole stash, restricted to items
    /// carrying no tag when <paramref name="untaggedOnly"/>: those the scope <paramref name="first"/> lists, then the
    /// others, each list ordered as G4 says (<see cref="SearchMatches"/>). With no words and <paramref name="untaggedOnly"/>
    /// false, every item as <see cref="All"/> lists them, as one list.
    /// </summary>
    public static Outcome<SearchMatches> Search(StoreContext store, string query, SearchFirst first, bool untaggedOnly = false)
    {
        var words = ItemSearch.Words(query);
        if (words.Count > 0 || untaggedOnly)
        {
            return store.Read("List the stash", () => SearchListed(store, words, first, untaggedOnly));
        }

        var all = All(store);
        return all.Succeeded ? Outcome<SearchMatches>.Of(new SearchMatches(all.Value!, null)) : all.Failure!;
    }

    private static SearchMatches SearchListed(StoreContext store, IReadOnlyList<string> words, SearchFirst first, bool untaggedOnly)
    {
        var tags = StashItem.AllTags(store);
        const int latestUseColumn = StashItem.ColumnCount;
        const int recentAtColumn = latestUseColumn + 1;
        const int currentTextColumn = recentAtColumn + 1;
        const string latestUse = "(SELECT MAX(used_at) FROM uses WHERE item_id = i.id)";
        // Match each row as it is read and sort only the resulting metadata. Look up use history by item after the deletion filter.
        var matches = store.Query($"""
            SELECT {StashItem.Columns}, {latestUse}, {RecentAt(latestUse)}, {SavedLayerText.Columns}
            FROM items i
            {SavedLayerText.PictureListJoins}
            WHERE {StashItem.NotDeleted}
            """, row =>
            {
                var itemTags = tags.GetValueOrDefault(row.GetInt64(0)) ?? [];
                if (untaggedOnly && itemTags.Count > 0)
                {
                    return null;
                }

                if (StashItem.ListedFromRow(row, store, itemTags) is not { } item)
                {
                    return null;
                }

                var atWordStarts = words.Count == 0 || ItemSearch.MatchesAtWordStarts(item, words);
                if (!atWordStarts)
                {
                    // The text of the picture on disk, which differs from the committed layers while a Save has not caught up:
                    // the displayed revision can advance as soon as a file lands, before its final transaction.
                    var previous = StashItem.RenderedFromPreviousList(item.RenderedRevision, StashItem.RecordedLayerRevision(row));
                    var text = SavedLayerText.Strings(row, previous ? currentTextColumn + 1 : currentTextColumn);
                    if (!ItemSearch.Matches(item, words, text))
                    {
                        return null;
                    }

                    atWordStarts = ItemSearch.MatchesAtWordStarts(item, words, text);
                }

                return new SearchMatch(item, atWordStarts,
                    row.IsDBNull(latestUseColumn) ? null : row.GetInt64(latestUseColumn), row.IsDBNull(recentAtColumn) ? null : row.GetInt64(recentAtColumn));
            })
            .OfType<SearchMatch>()
            .OrderByDescending(match => match.AtWordStarts)
            .ThenByDescending(match => match.LatestUse.HasValue)
            .ThenByDescending(match => match.LatestUse ?? match.Item.AddedAt.ToUnixTimeMilliseconds())
            .ThenByDescending(match => match.Item.Id)
            .ToList();
        if (first == SearchFirst.WholeStash)
        {
            return new SearchMatches(matches.Select(match => match.Item).ToList(), null);
        }

        var listed = first switch
        {
            SearchFirst.Hot => HotMatches(store, matches),
            SearchFirst.Recent => matches.Where(match => match.RecentAt.HasValue)
                .OrderByDescending(match => match.AtWordStarts)
                .ThenByDescending(match => match.RecentAt)
                .ThenByDescending(match => match.Item.Id)
                .Select(match => match.Item)
                .ToList(),
            SearchFirst.Favorites => matches.Where(match => match.Item.Favorite).Select(match => match.Item).ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(first)),
        };
        var inScope = listed.Select(item => item.Id).ToHashSet();
        return new SearchMatches([.. listed, .. matches.Where(match => !inScope.Contains(match.Item.Id)).Select(match => match.Item)], listed.Count);
    }

    /// <summary>
    /// The hot ones of <paramref name="matches"/>, given in the search's order, at the store clock's moment: those where
    /// every word starts a word first, each group the hottest first, equal scores by the latest use (G4).
    /// </summary>
    private static List<StashItem> HotMatches(StoreContext store, IReadOnlyList<SearchMatch> matches)
    {
        var scores = HotScore.Read(store, store.Clock.GetUtcNow());
        return [.. HotScore.Hottest(matches.Where(match => match.AtWordStarts).Select(match => match.Item), scores),
            .. HotScore.Hottest(matches.Where(match => !match.AtWordStarts).Select(match => match.Item), scores)];
    }

    /// <summary>
    /// The item of identity <paramref name="id"/> as <see cref="All"/> lists it, its file where it is; null when the
    /// stash does not list it (gone, marked deleted, or waiting on a step the next start must finish).
    /// </summary>
    public static Outcome<StashItem?> Item(StoreContext store, long id) =>
        store.Read("Read an item", () =>
        {
            var tags = store.Query("SELECT tag FROM tags WHERE item_id = $id ORDER BY rowid", r => r.GetString(0), ("$id", id));
            return store.Query(
                $"SELECT {StashItem.Columns} FROM items i WHERE {StashItem.NotDeleted} AND i.id = $id",
                r => StashItem.ListedFromRow(r, store, tags),
                ("$id", id)).SingleOrDefault();
        });

    /// <summary>
    /// What Edit opens on the item of identity <paramref name="id"/>, read as <see cref="Item"/> reads it; null when the
    /// stash does not list it. A list the store holds that the layer module cannot read is the failure it names, and the
    /// item stays listed: Edit alone is refused (G35). Opens no file.
    /// </summary>
    public static Outcome<ItemForEdit?> ForEdit(StoreContext store, long id)
    {
        var recovered = PendingStepRecovery.RecoverUnlistedAdoption(store, id, "Read an item");
        if (!recovered.Succeeded)
        {
            return recovered.Failure;
        }

        var read = store.Read("Read an item", () =>
        {
            var tags = store.Query("SELECT tag FROM tags WHERE item_id = $id ORDER BY rowid", r => r.GetString(0), ("$id", id));
            return store.Query(
                $"SELECT {StashItem.Columns}, {StoredFiles.Columns}, i.layers, i.previous_layers, i.layer_revision, i.original_sha256 FROM items i WHERE {StashItem.NotDeleted} AND i.id = $id",
                r =>
                {
                    if (StashItem.ListedFromRow(r, store, tags) is not { } item)
                    {
                        return null;
                    }

                    var files = StoredFiles.FromRow(r, StashItem.ColumnCount);
                    // An adopted file that has landed is the original, and so is the previous original once an Undo's picture
                    // has: its step describes it until the last transaction, the columns still the outgoing original's.
                    var adopted = AdoptionSteps.OriginalOnDisk(store.Folder, files.Steps);
                    return new EditRow(
                        item,
                        files.OriginalPath(store.Folder),
                        adopted?.Facts ?? StashItem.OriginalFacts(r),
                        r.GetString(EditRow.LayersColumn),
                        r.IsDBNull(EditRow.LayersColumn + 1) ? null : r.GetString(EditRow.LayersColumn + 1),
                        r.GetInt64(EditRow.LayersColumn + 2),
                        adopted is null ? r.GetFieldValue<byte[]>(EditRow.LayersColumn + 3) : AdoptionSteps.Sha256Of(adopted));
                },
                ("$id", id)).SingleOrDefault();
        });
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        if (read.Value is not { } row)
        {
            return Outcome<ItemForEdit?>.Of(null);
        }

        var subject = Named(row.Item.Name, row.Item.FileName);
        var layers = LayerList.FromJson(row.Layers, subject);
        if (!layers.Succeeded)
        {
            return layers.Failure;
        }

        var rendered = StashItem.RenderedFromPreviousList(row.Item.RenderedRevision, row.LayerRevision) ? LayerList.FromJson(row.PreviousLayers, subject) : layers;
        if (!rendered.Succeeded)
        {
            return rendered.Failure;
        }

        return Outcome<ItemForEdit?>.Of(new ItemForEdit(row.Item, row.OriginalPath, row.OriginalFacts, layers.Value!, rendered.Value!, FinishedFormat.Of(row.OriginalFacts), row.OriginalSha256));
    }

    /// <summary>
    /// The items a caller holds, confirmed by identity in one transaction, since a file name never is one (G8): one
    /// outcome per item, in order, a repeated identity answered as its first. An item the stash lists comes back as it
    /// lists it now, its file where it is; one gone, marked deleted, or waiting on a step the next start must finish is
    /// refused as no longer in the stash, named as <see cref="ItemFactChange.Apply"/> names it. When the store cannot be
    /// read, whatever the reason, an item read since the store's latest commit, and, when its row had steps pending, since
    /// its latest file step that moved a file of the root or <c>originals\</c> (<see cref="StoreContext.FileSteps"/>), comes
    /// back as handed in, its file where it was read; any other is refused naming the item and why the store could not be
    /// read (G35), never guessed at. The file names of the items answered are put in hand in the same call, so none can
    /// come to another item until the caller, its handoff done, disposes the confirmation.
    /// </summary>
    public static Confirmation Confirm(StoreContext store, string action, IReadOnlyList<StashItem> items)
    {
        // Not as handed in either: once a Move copies, the files are about to be another folder's (State: Move); once an
        // import has spent the store, they are the replaced folder's (State: Import stash…).
        if (store.MoveRefusal(action, "") is { } moving)
        {
            return RefuseConfirm(store, action, items, moving.Reason);
        }

        var firsts = items.DistinctBy(item => item.Id).ToList();
        var read = store.Read(action, () => firsts.ToDictionary(item => item.Id, item => ConfirmRow(store, action, item.Id, Named(item.Name, item.FileName))));
        var confirmed = read.Succeeded ? read.Value! : AsHandedIn(store, action, firsts, read.Failure);
        var held = store.InHand.Hold(confirmed.Values.Where(answer => answer.Succeeded).Select(answer => answer.Value!));
        return new Confirmation(items.Select(item => confirmed[item.Id]).ToList(), held);
    }

    /// <summary>Refuses every item in a confirmation with <paramref name="reason"/> without touching SQLite or holding names.</summary>
    public static Confirmation RefuseConfirm(StoreContext store, string action, IReadOnlyList<StashItem> items, string reason) =>
        new([.. items.Select(item => Outcome<StashItem>.Fail(Failure.Refusal(action, Named(item.Name, item.FileName), reason)))], store.InHand.Hold([]));

    /// <summary>
    /// Resolves and confirms <paramref name="ids"/> in one store operation for clipboard refresh (G17, G26, G27, G35):
    /// recovers any undeleted row left unlisted by a stopped Open with… adoption or Undo (failing named if recovery is
    /// still refused, so the caller preserves <c>LastWritten</c>), returns listed items with their file names held in
    /// <see cref="NamesInHand"/>, and marks only genuinely deleted or missing rows as <see cref="ItemFactChange.NotInStash"/>.
    /// </summary>
    public static Confirmation ConfirmByIds(StoreContext store, string action, IReadOnlyList<long> ids, string fallbackSubject)
    {
        if (store.MoveRefusal(action, fallbackSubject) is { } moving)
        {
            return RefuseConfirmByIds(store, action, ids, fallbackSubject, moving.Reason);
        }

        var firsts = ids.Distinct().ToList();
        var answers = new Dictionary<long, Outcome<StashItem>>();
        var toRead = new List<long>();
        foreach (var id in firsts)
        {
            var recovered = PendingStepRecovery.RecoverUnlistedAdoption(store, id, action);
            if (!recovered.Succeeded)
            {
                answers[id] = Outcome<StashItem>.Fail(
                    string.Equals(recovered.Failure.Subject, StashFolder.StoreFileName, StringComparison.OrdinalIgnoreCase)
                        ? new Failure(action, fallbackSubject, Unreadable(recovered.Failure))
                        : recovered.Failure);
            }
            else
            {
                toRead.Add(id);
            }
        }

        if (toRead.Count > 0)
        {
            var read = store.Read(action, () => toRead.ToDictionary(id => id, id => ConfirmRow(store, action, id, id.ToString())));
            if (read.Succeeded)
            {
                foreach (var (id, answer) in read.Value!)
                {
                    answers[id] = answer;
                }
            }
            else
            {
                var unreadable = new Failure(action, fallbackSubject, Unreadable(read.Failure));
                foreach (var id in toRead)
                {
                    answers[id] = Outcome<StashItem>.Fail(unreadable);
                }
            }
        }

        var held = store.InHand.Hold(answers.Values.Where(answer => answer.Succeeded).Select(answer => answer.Value!));
        return new Confirmation(ids.Select(id => answers[id]).ToList(), held);
    }

    private static Outcome<StashItem> ConfirmRow(StoreContext store, string action, long id, string missingSubject)
    {
        var tags = store.Query("SELECT tag FROM tags WHERE item_id = $id ORDER BY rowid", r => r.GetString(0), ("$id", id));
        var rows = store.Query(
            $"SELECT {StashItem.Columns}, i.deleted FROM items i WHERE i.id = $id",
            r => (Listed: r.GetBoolean(StashItem.ColumnCount) ? null : StashItem.ListedFromRow(r, store, tags), Name: r.GetString(1), FinishedFile: r.GetString(4)),
            ("$id", id));
        return rows switch
        {
            [{ Listed: { } now }] => Outcome<StashItem>.Of(now),
            [var row] => Outcome<StashItem>.Fail(Failure.Refusal(action, Named(row.Name, row.FinishedFile), ItemFactChange.NotInStash)),
            // A row that is gone holds no name any more, so the item is named as the caller knew it (G35).
            _ => Outcome<StashItem>.Fail(Failure.Refusal(action, missingSubject, ItemFactChange.NotInStash)),
        };
    }

    /// <summary>Refuses every identity in a clipboard-refresh confirmation with <paramref name="reason"/> without touching SQLite or holding names.</summary>
    public static Confirmation RefuseConfirmByIds(StoreContext store, string action, IReadOnlyList<long> ids, string subject, string reason) =>
        new([.. ids.Select(_ => Outcome<StashItem>.Fail(Failure.Refusal(action, subject, reason)))], store.InHand.Hold([]));

    /// <summary>Why an action on an item failed while the store could not be read, as <paramref name="unread"/> says it (G35).</summary>
    public static string Unreadable(Failure unread) => $"the stash could not be read ({unread.Subject}: {unread.Reason})";

    private static Dictionary<long, Outcome<StashItem>> AsHandedIn(StoreContext store, string action, IReadOnlyList<StashItem> firsts, Failure unread)
    {
        var unreadable = Unreadable(unread);
        return firsts.ToDictionary(item => item.Id, item => item.CommitsWhenRead == store.Commits && (!item.StepsPendingWhenRead || item.FileStepsWhenRead == store.FileSteps)
            ? Outcome<StashItem>.Of(item)
            : Outcome<StashItem>.Fail(new Failure(action, Named(item.Name, item.FileName), unreadable)));
    }

    /// <summary>The uses recorded on the item of identity <paramref name="id"/>, in one statement over its own uses (E4).</summary>
    public static Outcome<UseHistory> UseHistory(StoreContext store, long id) =>
        store.Read("Read an item's uses", () => store.Query(
            "SELECT COUNT(*), MAX(used_at) FROM uses WHERE item_id = $id",
            r => new UseHistory(r.GetInt32(0), r.IsDBNull(1) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1))),
            ("$id", id)).Single());

    /// <summary>
    /// Records one use at <paramref name="at"/> on each item, and nothing else (G10): on an item a Delete holds while its
    /// notice shows too, so its Undo brings it back with the use (G18). Answers the items no longer in the stash at all,
    /// which get none, for the caller to name (the store has no name for a row that is gone); the others keep theirs.
    /// </summary>
    public static Outcome<IReadOnlyList<StashItem>> RecordUses(StoreContext store, IReadOnlyList<StashItem> items, DateTimeOffset at)
    {
        var gone = new List<StashItem>();
        var recorded = store.Change("Record a use", () =>
        {
            // A transaction retried whole counts again.
            gone.Clear();
            foreach (var item in items.DistinctBy(item => item.Id))
            {
                if (store.Query("SELECT 1 FROM items WHERE id = $id", _ => true, ("$id", item.Id)).Count == 0)
                {
                    gone.Add(item);
                    continue;
                }

                store.Execute("INSERT INTO uses (item_id, used_at) VALUES ($id, $at)", ("$id", item.Id), ("$at", at.ToUnixTimeMilliseconds()));
            }
        });

        return recorded.Succeeded ? Outcome<IReadOnlyList<StashItem>>.Of(gone) : recorded.Failure;
    }

    private static Outcome<IReadOnlyList<StashItem>> Listed(StoreContext store, string action, string sql)
    {
        var items = store.Read(action, () => StashItem.Load(store, sql));
        return items.Succeeded ? Outcome<IReadOnlyList<StashItem>>.Of(items.Value!) : items.Failure;
    }

    /// <summary>
    /// After a change's commit: the item as the stash lists it now, its file where it is, or as committed when the store
    /// cannot be read; with the failure that stopped a later step, or that read's, if any.
    /// </summary>
    public static Outcome<StashItem> AfterCommit(StoreContext store, StashItem asCommitted, Failure? failure, string? action = null)
    {
        var read = Item(store, asCommitted.Id);
        if (read.Succeeded && read.Value is null)
        {
            var exists = store.Read("Read an item", () => store.Query("SELECT deleted FROM items WHERE id = $id", r => r.GetBoolean(0), ("$id", asCommitted.Id)));
            if (exists.Succeeded && (exists.Value!.Count == 0 || exists.Value[0]))
            {
                return Failure.Refusal(action ?? failure?.Action ?? "Update the stash", Named(asCommitted.Name, asCommitted.FileName), ItemFactChange.NotInStash);
            }
        }

        var recorded = read.Succeeded && read.Value is { } listed ? listed : asCommitted;
        var named = failure ?? (read.Succeeded ? null : read.Failure);
        return named is null ? Outcome<StashItem>.Of(recorded) : Outcome<StashItem>.FailAfterCommit(named, recorded);
    }

    /// <summary>The name a failure gives an item: its name, or its file's when it has none (G35, G17).</summary>
    public static string Named(string name, string fileName) => name.Length > 0 ? name : fileName;

    private sealed record SearchMatch(StashItem Item, bool AtWordStarts, long? LatestUse, long? RecentAt);

    /// <summary>A row <see cref="ForEdit"/> read, its layer lists still as the store holds them.</summary>
    private sealed record EditRow(StashItem Item, string OriginalPath, MediaFacts OriginalFacts, string Layers, string? PreviousLayers, long LayerRevision, byte[] OriginalSha256)
    {
        /// <summary>Where <c>i.layers</c> is in <see cref="ForEdit"/>'s query, after the item's and the files' columns.</summary>
        public const int LayersColumn = StashItem.ColumnCount + StoredFiles.ColumnCount;
    }
}
