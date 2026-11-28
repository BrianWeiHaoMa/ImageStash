using System.Text;

namespace ImageStash.Store;

internal readonly record struct PinSlot(long Id, long Order);

/// <summary>
/// Pre-rename pin state for both words of a tag rename or merge, carried on the rename's Undo receipt so Undo restores
/// both words to their pre-rename pinned state and places regardless of pins or unpins made in between.
/// </summary>
internal sealed record PinRenameUndo(string Source, PinSlot? SourcePin, string Destination, PinSlot? DestinationPin);

/// <summary>
/// Pinned tags in the stash's store (version 6, G28, G31): one row per pinned tag word, compared ignoring case for every
/// script as <see cref="ItemTags"/> compares tags, ordered by when each was pinned. A row stays while its tag has no
/// listed carrier so Undo or re-tagging restores it in place; only Unpin tag and a rename or merge remove a pin.
/// </summary>
internal static class PinnedTags
{
    public const string PinAction = "Pin tag";
    public const string UnpinAction = "Unpin tag";
    public const string MoveAction = "Move pinned tag";

    // This version-6 definition also identifies a readable pinned_tags table in a staged archive. Keep it verbatim.
    private const string CreateTable = """
        CREATE TABLE pinned_tags (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            tag TEXT NOT NULL UNIQUE,
            pin_order INTEGER NOT NULL
        )
        """;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static string Migration => CreateTable + ";";

    /// <summary>
    /// Pins <paramref name="spelling"/> inside the caller's transaction, keeping its place if already pinned ignoring
    /// case and otherwise appending it past every existing pin order. Returns whether any row changed.
    /// </summary>
    public static bool Pin(StoreContext store, string spelling)
    {
        var rows = ReadRows(store);
        var matching = rows.Where(row => SameWord(row.Tag, spelling)).ToList();
        if (matching.Count > 0)
        {
            return DeduplicateAndSpell(store, matching, spelling);
        }

        var maxOrder = rows.Count > 0 ? rows.Max(row => row.Order) : 0;
        store.Execute("INSERT INTO pinned_tags (tag, pin_order) VALUES ($tag, 0)", ("$tag", spelling));
        var id = (long)store.Scalar("SELECT last_insert_rowid()")!;
        var order = id > maxOrder ? id : maxOrder + 1;
        store.Execute("UPDATE pinned_tags SET pin_order = $order WHERE id = $id", ("$order", order), ("$id", id));
        return true;
    }

    /// <summary>Deletes every pinned row matching <paramref name="tag"/> ignoring case inside the caller's transaction.</summary>
    public static bool Unpin(StoreContext store, string tag)
    {
        var matching = ReadRows(store).Where(row => SameWord(row.Tag, tag)).ToList();
        foreach (var row in matching)
        {
            store.Execute("DELETE FROM pinned_tags WHERE id = $id", ("$id", row.Id));
        }

        return matching.Count > 0;
    }

    /// <summary>Whether <paramref name="tag"/> currently has a row in <c>pinned_tags</c>, ignoring case.</summary>
    public static bool HasPin(StoreContext store, string tag) =>
        ReadRows(store).Any(row => SameWord(row.Tag, tag));

    /// <summary>
    /// Places <paramref name="spelling"/> immediately before (<paramref name="after"/> false) or after
    /// (<paramref name="after"/> true) <paramref name="neighborTag"/> in <c>pinned_tags</c> inside the caller's
    /// transaction, keeping row ids intact and preserving dormant rows' relative places.
    /// </summary>
    public static (Outcome Result, bool Wrote) Move(StoreContext store, string spelling, string neighborTag, bool after)
    {
        var rows = ReadRows(store);
        var movedIndex = rows.FindIndex(row => SameWord(row.Tag, spelling));
        if (movedIndex < 0)
        {
            return (Outcome.Fail(Failure.Refusal(MoveAction, $"#{spelling}", "it is no longer pinned")), false);
        }

        var anchorIndex = rows.FindIndex(row => SameWord(row.Tag, neighborTag));
        if (anchorIndex < 0)
        {
            return (Outcome.Fail(Failure.Refusal(MoveAction, $"#{spelling}", $"#{neighborTag} is no longer pinned")), false);
        }

        if (SameWord(spelling, neighborTag))
        {
            return (Outcome.Done, false);
        }

        var reordered = new List<PinnedRow>(rows);
        var movedRow = reordered[movedIndex];
        reordered.RemoveAt(movedIndex);
        var newAnchorIndex = reordered.FindIndex(row => row.Id == rows[anchorIndex].Id);
        reordered.Insert(after ? newAnchorIndex + 1 : newAnchorIndex, movedRow);

        var sameOrder = true;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id != reordered[i].Id)
            {
                sameOrder = false;
                break;
            }
        }

        if (sameOrder && movedRow.Tag == spelling)
        {
            return (Outcome.Done, false);
        }

        if (movedRow.Tag != spelling)
        {
            store.Execute("UPDATE pinned_tags SET tag = $tag WHERE id = $id", ("$tag", spelling), ("$id", movedRow.Id));
        }

        for (var i = 0; i < reordered.Count; i++)
        {
            var order = (long)(i + 1);
            if (reordered[i].Order != order)
            {
                store.Execute("UPDATE pinned_tags SET pin_order = $order WHERE id = $id", ("$order", order), ("$id", reordered[i].Id));
            }
        }

        return (Outcome.Done, true);
    }

    /// <summary>
    /// Every pinned tag carried by at least one listed item, in pin order and in each tag's current stored spelling,
    /// together with every tag word currently stored in <c>pinned_tags</c> (including dormant zero-carrier pins),
    /// read inside the caller's read transaction alongside the tag counts (one statement over <c>pinned_tags</c>, E4).
    /// </summary>
    public static (IReadOnlyList<string> Live, IReadOnlyList<string> Stored) Read(StoreContext store, IReadOnlyDictionary<string, string> liveByWord)
    {
        var rows = store.Query("SELECT tag FROM pinned_tags ORDER BY pin_order, id", r => r.GetString(0));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var live = new List<string>();
        foreach (var tag in rows)
        {
            if (liveByWord.TryGetValue(tag, out var spelling) && seen.Add(spelling))
            {
                live.Add(spelling);
            }
        }

        return (live, rows);
    }

    /// <summary>Keeps a pin on a case-corrected tag in place under <paramref name="requested"/>, inside the rename's transaction.</summary>
    public static bool CorrectSpelling(StoreContext store, string tag, string requested)
    {
        var matching = ReadRows(store).Where(row => SameWord(row.Tag, tag)).ToList();
        return matching.Count > 0 && DeduplicateAndSpell(store, matching, requested);
    }

    /// <summary>
    /// Carries pins across a rename or merge to a different word inside the rename's transaction, returning the
    /// pre-rename snapshot for Undo: if destination was already pinned it stays at its own place and source is unpinned;
    /// else if source was pinned destination takes source's place; source keeps no pin.
    /// </summary>
    public static PinRenameUndo Rename(StoreContext store, string source, string destination)
    {
        var rows = ReadRows(store);
        var sourceRows = rows.Where(row => SameWord(row.Tag, source)).ToList();
        var destinationRows = rows.Where(row => SameWord(row.Tag, destination)).ToList();
        var sourcePin = sourceRows.Count > 0 ? new PinSlot(sourceRows[0].Id, sourceRows[0].Order) : (PinSlot?)null;
        var destinationPin = destinationRows.Count > 0 ? new PinSlot(destinationRows[0].Id, destinationRows[0].Order) : (PinSlot?)null;

        if (destinationRows.Count > 0)
        {
            foreach (var row in sourceRows)
            {
                store.Execute("DELETE FROM pinned_tags WHERE id = $id", ("$id", row.Id));
            }

            DeduplicateAndSpell(store, destinationRows, destination);
        }
        else if (sourceRows.Count > 0)
        {
            DeduplicateAndSpell(store, sourceRows, destination);
        }

        return new PinRenameUndo(source, sourcePin, destination, destinationPin);
    }

    /// <summary>
    /// Restores both words' pins to their pre-rename state and places inside the rename Undo's transaction.
    /// Returns whether any pin row was changed.
    /// </summary>
    public static bool UndoRename(StoreContext store, PinRenameUndo undo, IReadOnlyDictionary<string, string> spellings)
    {
        var rows = ReadRows(store);
        var existing = rows.Where(r => SameWord(r.Tag, undo.Source) || SameWord(r.Tag, undo.Destination)).ToList();
        if (existing.Count == 0 && undo.SourcePin is null && undo.DestinationPin is null)
        {
            return false;
        }

        foreach (var row in existing)
        {
            store.Execute("DELETE FROM pinned_tags WHERE id = $id", ("$id", row.Id));
        }

        RestoreSlot(store, spellings[undo.Source], undo.SourcePin);
        RestoreSlot(store, spellings[undo.Destination], undo.DestinationPin);
        return true;
    }

    internal static bool HasSchema(StoreContext store)
    {
        var definitions = store.Query(
            """
            SELECT sql FROM sqlite_schema WHERE sql IS NOT NULL AND
                ((type = 'table' AND name = 'pinned_tags')
                    OR (type = 'trigger' AND tbl_name = 'pinned_tags')
                    OR (type = 'index' AND tbl_name = 'pinned_tags'))
            """,
            row => row.GetString(0).ReplaceLineEndings("\n"));
        return definitions.Count == 1
            && definitions.Contains(CreateTable.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// Confirms every row in a staged archive's <c>pinned_tags</c> carries an integer id and order with room for future
    /// pins, valid single-word text with no invalid encoding, and no two rows colliding under case-insensitive comparison.
    /// </summary>
    internal static bool HasValidRows(StoreContext store)
    {
        Encoding encoding = store.Scalar("PRAGMA encoding") switch
        {
            "UTF-16le" => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
            "UTF-16be" => new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true),
            _ => StrictUtf8,
        };
        var seqRows = store.Query(
            "SELECT typeof(seq), seq FROM sqlite_sequence WHERE name = 'pinned_tags'",
            r => (Type: r.GetString(0), Value: r.IsDBNull(1) ? 0L : r.GetInt64(1)));
        if (seqRows.Any(row => row.Type != "integer" || row.Value >= long.MaxValue))
        {
            return false;
        }

        var rows = store.Query(
            "SELECT typeof(id), typeof(tag), typeof(pin_order), id, pin_order, CAST(tag AS BLOB) FROM pinned_tags ORDER BY pin_order, id",
            r => (
                IdType: r.GetString(0),
                TagType: r.GetString(1),
                OrderType: r.GetString(2),
                Id: r.IsDBNull(3) ? 0L : r.GetInt64(3),
                Order: r.IsDBNull(4) ? 0L : r.GetInt64(4),
                TagBytes: r.IsDBNull(5) ? null : r.GetFieldValue<byte[]>(5)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (row.IdType != "integer" || row.TagType != "text" || row.OrderType != "integer"
                || row.Id >= long.MaxValue || row.Order >= long.MaxValue || row.TagBytes is null)
            {
                return false;
            }

            string text;
            try
            {
                text = encoding.GetString(row.TagBytes);
            }
            catch (DecoderFallbackException)
            {
                return false;
            }

            if (text.Length == 0 || text.Contains(' ') || text.StartsWith('#'))
            {
                return false;
            }

            if (!seen.Add(text))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameWord(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void RestoreSlot(StoreContext store, string tag, PinSlot? slot)
    {
        if (slot is not { } saved)
        {
            return;
        }

        // Reuse the original id when free so tie-breaks after chained renames stay stable; otherwise let SQLite assign a new id.
        var idTaken = (long)store.Scalar("SELECT COUNT(*) FROM pinned_tags WHERE id = $id", ("$id", saved.Id))! > 0;
        if (idTaken)
        {
            store.Execute("INSERT INTO pinned_tags (tag, pin_order) VALUES ($tag, $order)",
                ("$tag", tag), ("$order", saved.Order));
        }
        else
        {
            store.Execute("INSERT INTO pinned_tags (id, tag, pin_order) VALUES ($id, $tag, $order)",
                ("$id", saved.Id), ("$tag", tag), ("$order", saved.Order));
        }
    }

    private static bool DeduplicateAndSpell(StoreContext store, List<PinnedRow> matching, string spelling)
    {
        var kept = matching[0];
        var wrote = false;
        foreach (var extra in matching.Skip(1))
        {
            wrote |= store.Execute("DELETE FROM pinned_tags WHERE id = $id", ("$id", extra.Id)) > 0;
        }

        if (kept.Tag != spelling)
        {
            wrote |= store.Execute("UPDATE pinned_tags SET tag = $tag WHERE id = $id", ("$tag", spelling), ("$id", kept.Id)) > 0;
        }

        return wrote;
    }

    private static List<PinnedRow> ReadRows(StoreContext store) =>
        store.Query("SELECT id, tag, pin_order FROM pinned_tags ORDER BY pin_order, id",
            r => new PinnedRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2)));

    private sealed record PinnedRow(long Id, string Tag, long Order);
}
