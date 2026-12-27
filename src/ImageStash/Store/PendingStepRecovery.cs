using System.Security.Cryptography;
using ImageStash.Layers;

namespace ImageStash.Store;

/// <summary>
/// At every start, before anything reads the stash, each change a kill or a live failure left unfinished is finished
/// or undone from what is on disk (State: Every change, G28), by the change that owns it. A step still refused after
/// the retries is undone when the undo can complete, and otherwise stays on its row for the next start, returned by no
/// query unless it is a rename's, a Save's, a Revert's, an adoption's or its Undo's, whose row lists the picture on disk
/// while there is one; either way it is named and every other item opens (G35). A change made while the store runs
/// finishes a pending one first, or is refused.
/// </summary>
internal static class PendingStepRecovery
{
    public static Outcome<IReadOnlyList<Failure>> Resolve(StoreContext store)
    {
        var rows = store.Read(StoreOpen.Action, () => store.Query(
            $"SELECT {StoredFiles.Columns}, i.deleted, i.held_copies FROM items i WHERE i.pending_steps IS NOT NULL OR i.deleted = 1 ORDER BY i.id",
            r => new UnfinishedRow(
                StoredFiles.FromRow(r, 0),
                r.GetBoolean(StoredFiles.ColumnCount),
                r.IsDBNull(StoredFiles.ColumnCount + 1) ? null : HeldCopy.Decode(r.GetString(StoredFiles.ColumnCount + 1)))));
        if (!rows.Succeeded)
        {
            return rows.Failure;
        }

        var named = new List<Failure>();
        foreach (var row in rows.Value!)
        {
            named.AddRange(row switch
            {
                // Committed import-batch Undo members always finish forward at start even if Delete also held copies (G12, G28).
                { Deleted: true } when BatchRemoval.IsBatchUndo(row.Files) => Named(BatchRemoval.FinishAtStart(store, row.Files)),
                { Deleted: true, HeldCopies: not null } => ItemDeletion.FinishAtStart(store, row.Files, row.HeldCopies),
                { Deleted: true } => Named(BatchRemoval.FinishAtStart(store, row.Files)),
                // Before every other test: an adoption places its file as an import does, and is never finished as one;
                // an adoption's Undo places an edited picture's render as a Save does, and is never finished as one.
                _ when AdoptionSteps.IsAdoption(row.Files.Steps) => ItemAdoption.FinishAtStart(store, row.Files),
                _ when AdoptionSteps.IsUndo(row.Files.Steps) => ItemAdoptionUndo.FinishAtStart(store, row.Files),
                // Before the import's test: an edited item's second Save carries one step, which is not an import's.
                _ when IsSave(row.Files.Steps) || IsRevert(row.Files.Steps) => ItemSaveRecovery.FinishAtStart(store, row.Files),
                // Before the import's test too, since a Save as new item places its render as an import places its file;
                // one without layers carries the import's step alone and is finished as an import.
                _ when IsSaveAsNewItem(row.Files.Steps) => Named(ItemSaveAsNewItem.FinishAtStart(store, row.Files)),
                _ when row.Files.Steps.All(s => s.Step == PendingStep.PlaceInRoot) => Named(ImportCommit.FinishAtStart(store, row.Files.Id, row.Files.Steps)),
                _ when row.Files.Steps.All(s => s.IsRename) => ItemRename.FinishAtStart(store, row.Files),
                // A step this build does not write, or steps of two kinds, which it never writes on one row: the row
                // stays as it is, returned by no query while an unknown step is on it.
                _ => [],
            });
        }

        return Outcome<IReadOnlyList<Failure>>.Of(named);
    }

    /// <summary>
    /// Before a change to a row's files or names (Rename, Delete, an import's Undo, Save, Save as new item, an Open
    /// with… adoption, its Undo or its expiry): the change still pending on it is finished by the change that owns its
    /// steps, or the new change is refused by <paramref name="name"/> while it cannot finish; it is never undone, which
    /// only a start does. Null when nothing was pending or it finished; the caller then reads the row again, which the finish
    /// may have changed.
    /// </summary>
    public static Failure? FinishBeforeChange(StoreContext store, StoredFiles row, string name, string action) =>
        AdoptionSteps.IsAdoption(row.Steps) ? ItemAdoption.FinishPending(store, row, name, action)
        : AdoptionSteps.IsUndo(row.Steps) ? ItemAdoptionUndo.FinishPending(store, row, name, action)
        : IsSave(row.Steps) || IsRevert(row.Steps) ? ItemSaveRecovery.FinishPending(store, row, name, action)
        : IsSaveAsNewItem(row.Steps) ? ItemSaveAsNewItem.FinishPending(store, row, name, action)
        : ItemRename.FinishPending(store, row, name, action);

    /// <summary>
    /// Single admission path for undeleted rows temporarily unlisted by a stopped Open with… adoption or Undo (State: A
    /// live failure). Runs on <see cref="StoreThread"/> once no active owner in <see cref="RunningAdoptions"/> holds the
    /// item; answers true when a stopped step was recovered and the caller should re-read, false when the row needed no
    /// unlisted recovery (missing, deleted, already listed, or another kind), or the failure that kept recovery from
    /// finishing. Never called from read-only listing queries.
    /// </summary>
    public static Outcome<bool> RecoverUnlistedAdoption(StoreContext store, long id, string action)
    {
        var read = store.Read(action, () => store.Query(
            $"SELECT {StoredFiles.Columns}, i.name, i.deleted FROM items i WHERE i.id = $id",
            r => (Files: StoredFiles.FromRow(r, 0), Name: r.GetString(StoredFiles.ColumnCount), Deleted: r.GetBoolean(StoredFiles.ColumnCount + 1)),
            ("$id", id)).SingleOrDefault());
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        if (read.Value is not { Files: not null, Deleted: false } row
            || StashItem.IsListed(store.Folder, row.Files.Steps)
            || (!AdoptionSteps.IsAdoption(row.Files.Steps) && !AdoptionSteps.IsUndo(row.Files.Steps)))
        {
            return Outcome<bool>.Of(false);
        }

        if (FinishBeforeChange(store, row.Files, row.Name, action) is { } unfinished)
        {
            // Even when the final database update failed, a step that placed the file made the row listable on disk
            // (State: A live failure), so callers must still know to refresh the listing.
            return StashItem.IsListed(store.Folder, row.Files.Steps)
                ? Outcome<bool>.FailAfterCommit(unfinished, true)
                : unfinished;
        }

        return Outcome<bool>.Of(true);
    }

    /// <summary>
    /// Pure read-only check on <see cref="StoreThread"/> for whether any row among <paramref name="ids"/> is undeleted,
    /// temporarily unlisted, and carrying pending adoption or adoption-Undo steps.
    /// </summary>
    public static bool HasUnlistedAdoption(StoreContext store, IReadOnlyList<long> ids)
    {
        foreach (var id in ids.Distinct())
        {
            var read = store.Read("Check pending steps", () => store.Query(
                "SELECT deleted, pending_steps FROM items WHERE id = $id",
                r => (Deleted: r.GetBoolean(0), Steps: r.IsDBNull(1) ? null : r.GetString(1)),
                ("$id", id)));
            if (!read.Succeeded || read.Value!.Count == 0 || read.Value[0].Deleted || read.Value[0].Steps is null)
            {
                continue;
            }

            var steps = PendingStep.Decode(read.Value[0].Steps!);
            if (!StashItem.IsListed(store.Folder, steps) && (AdoptionSteps.IsAdoption(steps) || AdoptionSteps.IsUndo(steps)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Pure read-only classification of a row's pending steps: verifies every step is non-null with non-empty names,
    /// forms a legal ordered step set this build writes, and carries the <c>Facts</c> and <c>Sha256</c> its completion
    /// requires. Touches neither disk nor SQLite.
    /// </summary>
    public static PendingStepKind ClassifySteps(IReadOnlyList<PendingStep> steps)
    {
        if (steps.Count == 0)
        {
            return PendingStepKind.None;
        }

        if (steps.Any(step => step is null || string.IsNullOrEmpty(step.From) || string.IsNullOrEmpty(step.To) || !PendingStep.Kinds.Contains(step.Step)))
        {
            return PendingStepKind.Invalid;
        }

        return steps switch
        {
            [{ Step: PendingStep.PlaceInRoot }] => PendingStepKind.Import,
            [{ Step: PendingStep.PlaceInOriginals }, { Step: PendingStep.PlaceInRoot }] => PendingStepKind.SaveAsNewItem,
            [{ Step: PendingStep.RenameInRoot }] or [{ Step: PendingStep.RenameInOriginals }]
                or [{ Step: PendingStep.RenameInRoot }, { Step: PendingStep.RenameInOriginals }] => PendingStepKind.Rename,
            [{ Step: PendingStep.MoveToOriginals }, { Step: PendingStep.PlaceRender, Facts: not null }]
                or [{ Step: PendingStep.PlaceRender, Facts: not null }] => PendingStepKind.Save,
            [{ Step: PendingStep.MoveToRoot }] or [{ Step: PendingStep.MoveToRoot }, { Step: PendingStep.DeleteInRoot }] => PendingStepKind.Revert,
            [{ Step: PendingStep.HoldInWork or PendingStep.RemoveRender }, { Step: PendingStep.PlaceAdopted, Facts: not null } place]
                when IsValidSha256Hex(place.Sha256) => PendingStepKind.Adoption,
            [{ Step: PendingStep.HoldInWork or PendingStep.RemoveRender }, { Step: PendingStep.PlaceAdopted, Facts: not null } place,
                { Step: PendingStep.RecycleSupersededInWork or PendingStep.RecycleSupersededInOriginals } superseded]
                when IsValidSha256Hex(place.Sha256) && string.Equals(superseded.From, superseded.To, StringComparison.Ordinal) => PendingStepKind.Adoption,
            [{ Step: PendingStep.SetAsideAdopted }, { Step: PendingStep.RestoreHeld, Facts: not null } restore, { Step: PendingStep.RecycleSetAside }]
                when IsValidSha256Hex(restore.Sha256) => PendingStepKind.AdoptionUndo,
            [{ Step: PendingStep.SetAsideAdopted }, { Step: PendingStep.RenameInOriginals, Facts: not null } original,
                { Step: PendingStep.PlaceRender, Facts: not null } place, { Step: PendingStep.RecycleSetAside }]
                when IsValidSha256Hex(original.Sha256) && IsValidSha256Hex(place.Sha256) => PendingStepKind.AdoptionUndo,
            [{ Step: PendingStep.BatchUndoRemoval } batch]
                when string.Equals(batch.From, batch.To, StringComparison.Ordinal) => PendingStepKind.BatchUndoRemoval,
            _ => PendingStepKind.Invalid,
        };
    }

    /// <summary>
    /// Pure read-only recoverability check for a staged row whose archive carries no <c>.work\</c> folder (G28, G36):
    /// verifies legal ordered steps, required <c>Facts</c>/<c>Sha256</c>, valid <c>adoption_undo</c> JSON and layers,
    /// and that the source or target pictures required to finish or roll back exist in root or <c>originals\</c>.
    /// Mutates nothing on disk or in SQLite.
    /// </summary>
    public static bool IsRecoverableWithoutWork(
        StashFolder folder,
        string finishedFile,
        string originalFile,
        bool originalInOriginals,
        bool deleted,
        IReadOnlyList<PendingStep> steps,
        string? adoptionUndoJson)
    {
        if (!IsValidAdoptionUndo(adoptionUndoJson, finishedFile))
        {
            return false;
        }

        var kind = ClassifySteps(steps);
        if (kind == PendingStepKind.Invalid)
        {
            return false;
        }

        if (kind == PendingStepKind.BatchUndoRemoval)
        {
            return deleted && BatchRemoval.IsBatchUndo(steps, finishedFile);
        }

        if (deleted)
        {
            return true;
        }

        return kind switch
        {
            PendingStepKind.None => File.Exists(folder.InRoot(finishedFile))
                && File.Exists(originalInOriginals ? folder.InOriginals(originalFile) : folder.InRoot(originalFile)),
            PendingStepKind.Import or PendingStepKind.SaveAsNewItem => true,
            PendingStepKind.Rename => RenameFilesPresent(folder, finishedFile, originalFile, originalInOriginals, steps),
            PendingStepKind.Save => steps[0].Step == PendingStep.MoveToOriginals
                ? File.Exists(folder.InRoot(steps[0].From)) || File.Exists(folder.InOriginals(steps[0].To))
                : File.Exists(folder.InOriginals(originalFile)),
            PendingStepKind.Revert => File.Exists(folder.InOriginals(steps[0].From)) || File.Exists(folder.InRoot(steps[0].To)),
            // Without .work\, PlaceAdopted/RestoreHeld/PlaceRender read as IsDone (their .work\ source is absent), so
            // startup will complete the row on the target file: the target must exist and match the recorded SHA-256
            // (so a pre-landing archive holding the outgoing picture cannot be admitted as the newer adoption, G36).
            PendingStepKind.Adoption => MatchesFileSha256(folder.InRoot(steps[1].To), steps[1].Sha256!),
            PendingStepKind.AdoptionUndo => steps[1].Step == PendingStep.RestoreHeld
                ? MatchesFileSha256(folder.InRoot(steps[1].To), steps[1].Sha256!)
                : (MatchesFileSha256(folder.InOriginals(steps[1].To), steps[1].Sha256!) || MatchesFileSha256(folder.InOriginals(steps[1].From), steps[1].Sha256!))
                    && File.Exists(folder.InRoot(steps[2].To)),
            _ => false,
        };
    }

    /// <summary>
    /// Cross-row safety check for staged archive validation (G29, G36): ensures no pending superseded-original recycle,
    /// expiring <c>adoption_undo</c> original, or committed batch-Undo removal in a crafted archive targets a root or
    /// <c>originals\</c> file belonging to a live row. Pure read-only.
    /// </summary>
    public static bool HasConflictingDestructiveSteps(
        StashFolder folder,
        IReadOnlyList<(string FinishedFile, string OriginalFile, bool InOriginals, bool Deleted, IReadOnlyList<PendingStep> Steps, AdoptionUndo? Undo)> rows)
    {
        var liveRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveOriginalsWithUndo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeOriginalOwners = new Dictionary<string, (int FirstRow, bool Multiple)>(StringComparer.OrdinalIgnoreCase);

        void RecordActiveOriginal(string name, int rowIndex)
        {
            liveOriginalsWithUndo.Add(name);
            if (!activeOriginalOwners.TryGetValue(name, out var existing))
            {
                activeOriginalOwners[name] = (rowIndex, false);
            }
            else if (existing.FirstRow != rowIndex)
            {
                activeOriginalOwners[name] = (existing.FirstRow, true);
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Deleted)
            {
                continue;
            }

            liveRoot.Add(row.FinishedFile);
            if (row.InOriginals)
            {
                RecordActiveOriginal(row.OriginalFile, i);
            }
            else
            {
                liveRoot.Add(row.OriginalFile);
            }

            if (row.Undo is { InOriginals: true } undo)
            {
                liveOriginalsWithUndo.Add(undo.OriginalFile);
            }

            foreach (var step in row.Steps)
            {
                if (step.Step is PendingStep.RecycleSupersededInWork or PendingStep.RecycleSupersededInOriginals or PendingStep.BatchUndoRemoval)
                {
                    continue;
                }

                liveRoot.UnionWith(step.NamesIn(folder, folder.Root));
                foreach (var orig in step.NamesIn(folder, folder.Originals))
                {
                    RecordActiveOriginal(orig, i);
                }
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            foreach (var step in row.Steps)
            {
                if (step.Step == PendingStep.RecycleSupersededInOriginals && liveOriginalsWithUndo.Contains(step.From))
                {
                    return true;
                }
            }

            // Any row's adoption_undo in originals\ will be recycled on startup (ExpireAtStart or EndMarkedRows);
            // refuse if it targets an active original owned by another live row (or any live row for a deleted row).
            if (row.Undo is { InOriginals: true } undo
                && activeOriginalOwners.TryGetValue(undo.OriginalFile, out var owner)
                && (row.Deleted || owner.Multiple || owner.FirstRow != i))
            {
                return true;
            }

            if (row.Deleted && BatchRemoval.IsBatchUndo(row.Steps, row.FinishedFile))
            {
                if (liveRoot.Contains(row.FinishedFile)
                    || (row.InOriginals ? liveOriginalsWithUndo.Contains(row.OriginalFile) : liveRoot.Contains(row.OriginalFile)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesFileSha256(string path, string expectedHex)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actual, expectedHex, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool RenameFilesPresent(StashFolder folder, string finishedFile, string originalFile, bool originalInOriginals, IReadOnlyList<PendingStep> steps)
    {
        var rootStep = steps.FirstOrDefault(step => step.Step == PendingStep.RenameInRoot);
        var rootOk = rootStep is null
            ? File.Exists(folder.InRoot(finishedFile))
            : File.Exists(folder.InRoot(rootStep.From)) || File.Exists(folder.InRoot(rootStep.To));
        if (!rootOk)
        {
            return false;
        }

        var origStep = steps.FirstOrDefault(step => step.Step == PendingStep.RenameInOriginals);
        return origStep is null
            ? !originalInOriginals || File.Exists(folder.InOriginals(originalFile))
            : File.Exists(folder.InOriginals(origStep.From)) || File.Exists(folder.InOriginals(origStep.To));
    }

    private static bool IsValidAdoptionUndo(string? json, string subject)
    {
        if (json is null)
        {
            return true;
        }

        return AdoptionUndo.Decode(json) is { } record
            && IsValidSha256Hex(record.Sha256)
            && LayerList.FromJson(record.Layers, subject).Succeeded;
    }

    private static bool IsValidSha256Hex(string? hex) =>
        hex is { Length: 64 } && hex.All(c => c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f'));

    /// <summary>
    /// Before Export writes (State: Export stash…): a row no query lists, whose import or Save as new item a live failure
    /// stopped before its file reached the root and which no later change can reach, is finished or removed as the next
    /// start would, so the archive carries no stopped change. Null when done, or when the row is of another kind.
    /// </summary>
    public static Failure? UndoUnlisted(StoreContext store, StoredFiles row) =>
        // An adoption places its file as an import does, and is never taken for one (as Resolve orders them).
        AdoptionSteps.IsAdoption(row.Steps) || AdoptionSteps.IsUndo(row.Steps) ? null
        : IsSaveAsNewItem(row.Steps) ? ItemSaveAsNewItem.FinishAtStart(store, row)
        : row.Steps.Count > 0 && row.Steps.All(s => s.Step == PendingStep.PlaceInRoot) ? ImportCommit.FinishAtStart(store, row.Id, row.Steps)
        : null;

    private static bool IsSave(IReadOnlyList<PendingStep> steps) => steps.All(s => s.IsSave) && steps.Any(s => s.Step == PendingStep.PlaceRender);

    private static bool IsRevert(IReadOnlyList<PendingStep> steps) => steps.All(s => s.IsRevert) && steps.Any(s => s.Step == PendingStep.MoveToRoot);

    private static bool IsSaveAsNewItem(IReadOnlyList<PendingStep> steps) =>
        steps.All(s => s.Step is PendingStep.PlaceInOriginals or PendingStep.PlaceInRoot) && steps.Any(s => s.Step == PendingStep.PlaceInOriginals);

    private static IReadOnlyList<Failure> Named(Failure? failure) => failure is null ? [] : [failure];

    private sealed record UnfinishedRow(StoredFiles Files, bool Deleted, IReadOnlyList<HeldCopy>? HeldCopies);
}

internal enum PendingStepKind
{
    None,
    Import,
    SaveAsNewItem,
    Rename,
    Save,
    Revert,
    Adoption,
    AdoptionUndo,
    BatchUndoRemoval,
    Invalid,
}
