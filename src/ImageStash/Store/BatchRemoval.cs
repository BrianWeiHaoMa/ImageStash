using ImageStash.Files;
using ImageStash.Seams;

namespace ImageStash.Store;

/// <summary>
/// One item's removal result: the overall outcome and whether the item's finished picture file was removed (or already
/// gone), so callers such as Capture Undo clear the clipboard strictly when the finished picture is gone (G16).
/// </summary>
internal sealed record RemovedItem(Outcome Outcome, bool FinishedFileRemoved);

/// <summary>
/// Removing a batch of items (an import's Undo): the rows are marked deleted, which no query returns and which keep
/// their file names reserved; the files go to the Recycle Bin (G29); then the rows are removed, in that order. A kill
/// in between is finished at the next start (State: the Delete bullet). No held copy is made, because nothing undoes
/// this removal. A row a Delete marked has its files still in place recycled with the others, and is left marked with
/// its held copies to that Delete, whose notice's Undo can still bring it back whole while it shows (G18), and whose
/// finish, or the next start, removes it.
/// </summary>
internal static class BatchRemoval
{
    public const string Action = "Remove from the stash";

    /// <summary>Whether <paramref name="row"/> carries a committed import-batch Undo marker for its finished picture (G12, G28).</summary>
    public static bool IsBatchUndo(StoredFiles row) => IsBatchUndo(row.Steps, row.FinishedFile);

    /// <summary>Whether <paramref name="steps"/> marks a committed import-batch Undo row for <paramref name="finishedFile"/> (G12, G28).</summary>
    public static bool IsBatchUndo(IReadOnlyList<PendingStep> steps, string finishedFile) =>
        steps.Count == 1
        && steps[0].Step == PendingStep.BatchUndoRemoval
        && string.Equals(steps[0].From, finishedFile, StringComparison.OrdinalIgnoreCase)
        && string.Equals(steps[0].To, steps[0].From, StringComparison.Ordinal);

    /// <summary>
    /// One outcome per identity, in order; an item whose file cannot be recycled fails alone and stays marked. A row
    /// still waiting on an import's step is removed the same way, so it cannot come back when the next start finishes
    /// it; one whose pending rename, save or revert cannot finish first fails alone, unmarked. A row a Delete marked
    /// keeps its mark and its held copies once its files have gone.
    /// </summary>
    /// <param name="alsoWhenMarked">
    /// What else the removal takes back, run in the transaction that marks the rows, so a kill or a refusal leaves all of
    /// it or none (an import's Undo of the tags it gave items already in the stash, G12, G28).
    /// </param>
    public static IReadOnlyList<Outcome> Remove(StoreContext store, IReadOnlyList<long> ids, Action? alsoWhenMarked = null, bool commitBatchUndo = false) =>
        [.. RemoveWithStatus(store, ids, alsoWhenMarked, commitBatchUndo).Select(item => item.Outcome)];

    /// <summary>As <see cref="Remove"/>, also reporting directly whether each item's finished picture file was removed.</summary>
    public static IReadOnlyList<RemovedItem> RemoveWithStatus(StoreContext store, IReadOnlyList<long> ids, Action? alsoWhenMarked = null, bool commitBatchUndo = false)
    {
        var unfinished = UnfinishedChanges(store, ids);
        if (!unfinished.Succeeded)
        {
            return ids.Select(_ => new RemovedItem(unfinished.Failure, FinishedFileRemoved: false)).ToList();
        }

        // Batch-level Undo (UndoImport) is atomic with marking added items: if any added item cannot finish its
        // pending change, mark no added item and leave duplicate-item tags untouched (G12, G28).
        if ((alsoWhenMarked is not null || commitBatchUndo) && unfinished.Value!.Count > 0)
        {
            var first = unfinished.Value.Values.First();
            var subjects = store.Read(Action, () => ids.Distinct().ToDictionary(
                id => id,
                id => store.Query("SELECT name, finished_file FROM items WHERE id = $id", r => ItemQueries.Named(r.GetString(0), r.GetString(1)), ("$id", id)).SingleOrDefault() ?? id.ToString()));
            return ids.Select(id => new RemovedItem(unfinished.Value.TryGetValue(id, out var refusedChange)
                ? (Outcome)refusedChange
                : Failure.Refusal(Action, subjects.Succeeded ? subjects.Value![id] : id.ToString(), $"another item in the batch ({first.Subject}) cannot finish yet: {first.Reason}"), FinishedFileRemoved: false)).ToList();
        }

        using var changing = store.InHand.BeginItemChanges(ids);
        var marked = store.Change(Action, () =>
        {
            var rows = MarkRows(store, ids.Distinct().Where(id => !unfinished.Value!.ContainsKey(id)), commitBatchUndo);
            alsoWhenMarked?.Invoke();
            return rows;
        });
        if (!marked.Succeeded)
        {
            return ids.Select(_ => new RemovedItem(marked.Failure, FinishedFileRemoved: false)).ToList();
        }

        if (marked.Value!.Count > 0)
        {
            store.InHand.RecordItemsChanged(marked.Value.Select(row => row.Files.Id), store.Commits);
        }

        var (outcomes, finishedRemoved) = RecycleInPlaceWithStatus(store, [.. marked.Value!.Select(row => row.Files)]);
        foreach (var row in marked.Value!.Where(row => row.HeldByDelete))
        {
            // Recycled on the Delete's behalf: its notice's Undo removes these entries as it does its own.
            var made = Identities(outcomes.GetValueOrDefault(row.Files.Id) ?? []);
            if (made.Count > 0)
            {
                store.EntriesForDeleteUndo[row.Files.Id] = [.. store.EntriesForDeleteUndo.GetValueOrDefault(row.Files.Id) ?? [], .. made];
            }
        }

        var recycled = FirstRefusals(outcomes);
        // A Delete's row stays for its notice's Undo, which brings it back from its copies (G18); its finish or the
        // next start removes it, so it is still removed once.
        var removable = marked.Value!.Where(row => !row.HeldByDelete && !recycled.ContainsKey(row.Files.Id)).Select(row => row.Files.Id).ToList();
        var removed = removable.Zip(EndMarkedRows(store, removable, Action)).ToDictionary(r => r.First, r => r.Second);
        var markedIds = marked.Value!.Select(row => row.Files.Id).ToHashSet();
        return ids.Select(id =>
        {
            var outcome = unfinished.Value!.TryGetValue(id, out var refusedChange) ? (Outcome)refusedChange
                : recycled.TryGetValue(id, out var refusedFile) ? refusedFile : removed.GetValueOrDefault(id, Outcome.Done);
            var finishedGone = !unfinished.Value!.ContainsKey(id) && (!markedIds.Contains(id) || finishedRemoved.Contains(id));
            return new RemovedItem(outcome, finishedGone);
        }).ToList();
    }

    /// <summary>The rows among <paramref name="ids"/> whose pending rename, save or revert cannot finish first, each with its refusal.</summary>
    private static Outcome<Dictionary<long, Failure>> UnfinishedChanges(StoreContext store, IReadOnlyList<long> ids)
    {
        var rows = store.Read(Action, () => store.Query(
            $"SELECT {StoredFiles.Columns}, i.name FROM items i WHERE i.pending_steps IS NOT NULL AND i.deleted = 0",
            r => (Files: StoredFiles.FromRow(r, 0), Name: r.GetString(StoredFiles.ColumnCount))));
        if (!rows.Succeeded)
        {
            return rows.Failure;
        }

        var batch = ids.ToHashSet();
        var refused = new Dictionary<long, Failure>();
        foreach (var (files, name) in rows.Value!.Where(row => batch.Contains(row.Files.Id)))
        {
            if (PendingStepRecovery.FinishBeforeChange(store, files, name, Action) is { } failure)
            {
                refused[files.Id] = failure;
            }
        }

        return Outcome<Dictionary<long, Failure>>.Of(refused);
    }

    /// <summary>
    /// At start, a marked row's files still present are recycled and the row removed. When the Recycle Bin still
    /// refuses one while every file of the item is still in place, a non-batch removal is undone instead: the mark and
    /// every step the row carries are cleared, so the item is back with its files and nothing later recycles it. Once
    /// one of its files is gone, or once an import batch's Undo has committed (G12, G28), the row is not restored alone
    /// and stays marked, returned by no query, for the next start to finish.
    /// </summary>
    public static Failure? FinishAtStart(StoreContext store, StoredFiles row)
    {
        var refused = FirstRefusals(RecycleInPlace(store, [row]));
        if (refused.TryGetValue(row.Id, out var failure))
        {
            if (IsBatchUndo(row) || !row.Paths(store.Folder).All(File.Exists))
            {
                return failure;
            }

            var restored = store.Change(StoreOpen.Action, () =>
                store.Execute("UPDATE items SET deleted = 0, pending_steps = NULL WHERE id = $id", ("$id", row.Id)));
            return restored.Succeeded ? failure : restored.Failure;
        }

        return EndMarkedRows(store, [row.Id], StoreOpen.Action)[0].Failure;
    }

    /// <summary>
    /// Before Export writes (State: Export stash…, G12, G28): finishes a committed import-batch Undo row by recycling
    /// any remaining files and ending the row, or refuses by the item's name while any file stays held. Honors
    /// <paramref name="cancel"/> while retrying held files so Quit exits promptly before copying starts (G3).
    /// </summary>
    public static Failure? FinishBatchUndo(StoreContext store, StoredFiles row, string name, string action, CancellationToken cancel = default)
    {
        var subject = ItemQueries.Named(name, row.FinishedFile);
        var refused = FirstRefusals(RecycleInPlace(store, [row], cancel));
        if (refused.TryGetValue(row.Id, out var failure))
        {
            return cancel.IsCancellationRequested
                ? Failure.Refusal(action, subject, HeldFileRetry.CancelledReason)
                : new Failure(action, subject, failure.Reason);
        }

        var ended = EndMarkedRows(store, [row.Id], action)[0];
        return ended.Succeeded ? null : new Failure(action, subject, ended.Failure.Reason);
    }

    private static List<(StoredFiles Files, bool HeldByDelete)> MarkRows(StoreContext store, IEnumerable<long> ids, bool commitBatchUndo)
    {
        var rows = new List<(StoredFiles Files, bool HeldByDelete)>();
        foreach (var id in ids)
        {
            var found = store.Query(
                $"SELECT {StoredFiles.Columns}, i.held_copies IS NOT NULL FROM items i WHERE i.id = $id",
                r => (Files: StoredFiles.FromRow(r, 0), HeldByDelete: r.GetBoolean(StoredFiles.ColumnCount)),
                ("$id", id));
            rows.AddRange(found);
            foreach (var row in found)
            {
                if (commitBatchUndo)
                {
                    var batchStep = PendingStep.Encode([new PendingStep(PendingStep.BatchUndoRemoval, row.Files.FinishedFile, row.Files.FinishedFile)]);
                    store.Execute("UPDATE items SET deleted = 1, pending_steps = $steps WHERE id = $id", ("$id", id), ("$steps", batchStep));
                }
                else
                {
                    store.Execute("UPDATE items SET deleted = 1 WHERE id = $id", ("$id", id));
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// Ends marked rows, whoever ends them (the import's Undo, a delete's finish, the start), in State's order: every
    /// held copy a row records is deleted first, then a live Open with… adoption's record expires, its previous original
    /// to the Recycle Bin (G29), then its Open with… session ends with its copy (State: Open with…), then the rows are
    /// removed with their tags and uses in one transaction, so a row is removed once and its copies go with it. A copy
    /// already gone is nothing; a row one of whose copies cannot be deleted, or whose record cannot expire, stops there,
    /// named, and stays marked with what is left for the next start to end (State: A live failure). A row that is gone
    /// or not marked is left as it is. One outcome per identity, in order.
    /// </summary>
    public static IReadOnlyList<Outcome> EndMarkedRows(StoreContext store, IReadOnlyList<long> ids, string action)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var marked = store.Read(action, () => ids.Distinct().SelectMany(id => store.Query(
            "SELECT id, finished_file, held_copies, open_with_session, adoption_undo FROM items WHERE id = $id AND deleted = 1",
            r => (Id: r.GetInt64(0), FileName: r.GetString(1), Copies: r.IsDBNull(2) ? [] : HeldCopy.Decode(r.GetString(2)), Session: r.IsDBNull(3) ? null : r.GetString(3),
                Undo: r.IsDBNull(4) ? null : r.GetString(4)),
            ("$id", id))).ToList());
        if (!marked.Succeeded)
        {
            return ids.Select(_ => (Outcome)marked.Failure).ToList();
        }

        var undeleted = new Dictionary<long, Failure>();
        foreach (var row in marked.Value!)
        {
            foreach (var copy in row.Copies)
            {
                var path = store.Folder.InWork(copy.Copy);
                var deleted = store.RetryHeldFile("Discard a held copy", path, () => File.Delete(path));
                if (!deleted.Succeeded)
                {
                    // The row's other copies stay too, so an Undo that can still come finds them all.
                    undeleted.Add(row.Id, deleted.Failure with { Subject = row.FileName });
                    break;
                }
            }

            if (!undeleted.ContainsKey(row.Id) && row.Undo is not null && AdoptionUndo.ExpireRecord(store, row.Id, row.Undo, row.FileName, action).Failure is { } unexpired)
            {
                undeleted.Add(row.Id, unexpired);
            }

            if (!undeleted.ContainsKey(row.Id) && OpenWithCopies.End(store, row.Session, row.FileName).Failure is { } kept)
            {
                undeleted.Add(row.Id, kept);
            }
        }

        var ended = marked.Value!.Select(row => row.Id).Where(id => !undeleted.ContainsKey(id)).ToList();
        var removed = ended.Count == 0 ? Outcome.Done : store.Change(action, () => RemoveRows(store, ended));
        return ids.Select(id => undeleted.TryGetValue(id, out var failure) ? failure : !removed.Succeeded && ended.Contains(id) ? removed : Outcome.Done).ToList();
    }

    /// <summary>Removes the rows with their tags and uses; their identities are never handed out again.</summary>
    public static void RemoveRows(StoreContext store, IReadOnlyList<long> ids)
    {
        foreach (var id in ids)
        {
            store.Execute("DELETE FROM tags WHERE item_id = $id", ("$id", id));
            store.Execute("DELETE FROM uses WHERE item_id = $id", ("$id", id));
            store.Execute("DELETE FROM items WHERE id = $id", ("$id", id));
        }
    }

    /// <summary>
    /// Recycles <paramref name="files"/> through the seam, a held one asked again while the others keep their answer
    /// (<see cref="StoreContext.Recycle"/>): for each row, the outcomes of its files in the order given.
    /// </summary>
    public static Dictionary<long, List<Outcome<RecycledFile>>> RecycleFiles(StoreContext store, IReadOnlyList<(long Id, string Path)> files, CancellationToken cancel = default)
    {
        var byRow = new Dictionary<long, List<Outcome<RecycledFile>>>();
        if (files.Count == 0)
        {
            return byRow;
        }

        var outcomes = store.Recycle(files.Select(f => f.Path).ToList(), cancel);
        foreach (var (file, outcome) in files.Zip(outcomes))
        {
            if (!byRow.TryGetValue(file.Id, out var list))
            {
                byRow[file.Id] = list = [];
            }

            list.Add(outcome);
        }

        return byRow;
    }

    /// <summary>
    /// The identities the Recycle Bin gave back among <paramref name="outcomes"/>, in order: a refused file has none, nor
    /// has one Windows removed for good, which leaves nothing in the bin to remove (G29).
    /// </summary>
    public static List<string> Identities(IEnumerable<Outcome<RecycledFile>> outcomes) =>
        [.. outcomes.Where(o => o.Succeeded).Select(o => o.Value!.RecycledIdentity).OfType<string>()];

    /// <summary>Recycles the files of <paramref name="rows"/> still on disk: for each row, the outcomes of those files.</summary>
    private static Dictionary<long, List<Outcome<RecycledFile>>> RecycleInPlace(StoreContext store, IReadOnlyList<StoredFiles> rows, CancellationToken cancel = default) =>
        RecycleInPlaceWithStatus(store, rows, cancel).Outcomes;

    /// <summary>Recycles the files of <paramref name="rows"/> still on disk and reports which rows have no finished picture left on disk.</summary>
    private static (Dictionary<long, List<Outcome<RecycledFile>>> Outcomes, HashSet<long> FinishedRemoved) RecycleInPlaceWithStatus(
        StoreContext store, IReadOnlyList<StoredFiles> rows, CancellationToken cancel = default)
    {
        var files = new List<(long Id, string Path)>();
        var finishedPresent = new HashSet<long>();
        var finishedRemoved = new HashSet<long>();
        foreach (var row in rows)
        {
            var paths = row.Paths(store.Folder);
            if (File.Exists(paths[0]))
            {
                finishedPresent.Add(row.Id);
                files.Add((row.Id, paths[0]));
            }
            else
            {
                finishedRemoved.Add(row.Id);
            }

            for (var i = 1; i < paths.Count; i++)
            {
                if (File.Exists(paths[i]))
                {
                    files.Add((row.Id, paths[i]));
                }
            }
        }

        var byRow = RecycleFiles(store, files, cancel);
        foreach (var id in finishedPresent)
        {
            // paths[0] is always the finished picture when present, so its recycle outcome is byRow[id][0].
            if (byRow.TryGetValue(id, out var list) && list.Count > 0 && list[0].Succeeded)
            {
                finishedRemoved.Add(id);
            }
        }

        return (byRow, finishedRemoved);
    }

    /// <summary>The first refusal of each row, by identity.</summary>
    private static Dictionary<long, Failure> FirstRefusals(Dictionary<long, List<Outcome<RecycledFile>>> recycled)
    {
        var refused = new Dictionary<long, Failure>();
        foreach (var (id, outcomes) in recycled)
        {
            var first = outcomes.FirstOrDefault(o => !o.Succeeded);
            if (first is not null)
            {
                refused[id] = first.Failure!;
            }
        }

        return refused;
    }
}
