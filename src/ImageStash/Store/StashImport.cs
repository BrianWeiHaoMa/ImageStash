using System.Text.Json;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Seams;
using static ImageStash.Store.MoveFolders;

namespace ImageStash.Store;

/// <summary>
/// Import stash… (G36, State: Import stash…): an export's archive replaces the stash at its location and the settings
/// that travel, the replaced folder going to the Recycle Bin whole (G29). The manifest is read first, everything is
/// extracted into a new folder beside the stash, and the extracted store is opened and migrated there; only then is the
/// record written, the point of no return: before it nothing has changed, after it the stash folder is renamed away,
/// the extracted one renamed in, the replaced one recycled and the settings written, and a kill at any moment is
/// finished at the next start from the names on disk (<see cref="StashImportFolders"/>, G28, G30's rule).
/// </summary>
public static class StashImport
{
    public const string Action = "Import the stash";

    public const string FinishAction = "Finish importing the stash";

    /// <summary>The one reason everything that would begin while an import runs, or on a store it spent, is refused with.</summary>
    public const string InProgress = "your stash is being imported";

    // A stash at a drive's root has no folder beside it for the extracted and the replaced ones.
    private const string AtADriveRoot = "the stash is at the root of a drive, where an import cannot replace it; move the stash into a folder first";

    // How much of a file is extracted between two turns at the queued reads (G1).
    private const int Chunk = 1 << 20;

    /// <summary>
    /// What the archive at <paramref name="archivePath"/> holds, from its manifest alone, with nothing written; or its
    /// refusal by name (G35): a file that is not an export (not a ZIP, no manifest, another format, an entry outside the
    /// stash's layout, no store), or one from a newer build (<see cref="TransferReasons.NewerBuild"/>). A held file is
    /// retried for <paramref name="heldFileRetry"/>.
    /// </summary>
    public static Outcome<ExportSummary> Summary(string archivePath, TimeSpan heldFileRetry)
    {
        var read = ReadWhileHeld(archivePath, StashArchive.Subject(archivePath), heldFileRetry, wait: null, computeFingerprint: false);
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        using var archive = read.Value!;
        return Outcome<ExportSummary>.Of(archive.Summary);
    }

    /// <summary>As <see cref="Summary"/>, also returning the archive's SHA-256 fingerprint from the same open stream.</summary>
    public static Outcome<OfferedArchive> Inspect(string archivePath, TimeSpan heldFileRetry)
    {
        var read = ReadWhileHeld(archivePath, StashArchive.Subject(archivePath), heldFileRetry, wait: null, computeFingerprint: true);
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        using var archive = read.Value!;
        return Outcome<OfferedArchive>.Of(archive.Offered);
    }

    /// <summary>
    /// At start, before the stash at <paramref name="stashFolder"/> is opened: a recorded import finished from the step the
    /// names on disk show, or undone where only that keeps the stash (State: Import stash…); without a record, what a kill
    /// left (an extracted folder beside the stash, a marker in its root) deleted. Every failure is answered; while
    /// <see cref="Settings.ImportPending"/> still stands, nothing may open the stash folder, since opening it would make
    /// an empty stash in place of one in transit, and the next start tries again.
    /// </summary>
    public static Task<IReadOnlyList<Failure>> FinishAtStart(SettingsKeeper keeper, IRecycleBin recycleBin, string stashFolder, TimeSpan heldFileRetry, string? openWithRoot = null) =>
        Task.Run<IReadOnlyList<Failure>>(() =>
        {
            if (!StashMove.TryFullStashPath(stashFolder, out var stash, out _))
            {
                return [new Failure(FinishAction, stashFolder, MoveReasons.NotAFolder)];
            }

            MoveFolders.FileStep fileStep = (action, file, step) => HeldFileRetry.Run(action, file, heldFileRetry, step);
            var steps = new StashImportFolders.Steps(
                (action, folder, step) => StashImportFolders.RetryFolderStep(action, folder, heldFileRetry, step),
                folder => recycleBin.Recycle([folder], heldFileRetry)[0],
                written => written.GetAwaiter().GetResult(),
                fileStep,
                replaced => OpenWithCopies.EndAllInReplacedStore(replaced, openWithRoot, fileStep, heldFileRetry));
            var failures = new List<Failure>();
            if (keeper.Current.ImportPending is { } record && StashImportFolders.Finish(FinishAction, keeper, record, stash, steps).Failure is { } unfinished)
            {
                failures.Add(unfinished);
            }

            if (keeper.Current.ImportPending is null)
            {
                failures.AddRange(StashImportFolders.Sweep(FinishAction, stash, steps));
            }

            return failures;
        });

    /// <summary>
    /// Runs the whole import on the store's thread (State: Import stash…): checks archive containment first, opens and
    /// fingerprints the archive on one stream, verifies <paramref name="expected"/> when given, validates and stages the
    /// candidate sibling before touching Move cleanup or <c>settings.json</c>, has <paramref name="lastStep"/> answered, and
    /// clears completed Move fields atomically with <see cref="Settings.ImportPending"/>.
    /// </summary>
    internal static Outcome<ImportAttempt> Import(
        StoreContext store, SettingsKeeper keeper, string archivePath, ImportExpectation? expected, IProgress<TransferProgress>? progress, ImportLastStep? lastStep = null, CancellationToken cancel = default)
    {
        var subject = StashArchive.Subject(archivePath);
        if (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        if (store.MoveRefusal(Action, subject) is { } refused)
        {
            return refused;
        }

        string archive;
        string stash;
        try
        {
            archive = Full(archivePath);
            stash = Full(store.Folder.Root);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Failure(Action, subject, HeldFileRetry.MissingReason);
        }

        if (TransferArchiveGuard.CheckContainment(store, keeper, Action, archive, subject, requireWritableParent: false) is { } contained)
        {
            return contained;
        }

        if (Path.GetDirectoryName(stash) is null)
        {
            return Failure.Refusal(Action, subject, AtADriveRoot);
        }

        var read = ReadWhileHeld(
            archive,
            subject,
            store.RetryDuration,
            store.Thread.WaitAnsweringReads,
            computeFingerprint: expected is not null,
            afterChunk: () =>
            {
                cancel.ThrowIfCancellationRequested();
                store.Thread.AnswerQueuedReads();
            },
            cancel: cancel);
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        ImportPending record;
        using (var archiveRead = read.Value!)
        {
            if (cancel.IsCancellationRequested)
            {
                return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
            }

            if (expected is not null)
            {
                var current = store.Read(Action, () => (int)StashItem.CountListed(store));
                if (!current.Succeeded)
                {
                    return current.Failure;
                }

                if (!string.Equals(archiveRead.Fingerprint, expected.Fingerprint, StringComparison.Ordinal) || current.Value != expected.CurrentItems)
                {
                    return Outcome<ImportAttempt>.Of(ImportAttempt.Changed(archiveRead.Offered, current.Value));
                }
            }

            var staged = StageCandidate(store, stash, archiveRead, subject, progress, cancel);
            if (!staged.Succeeded)
            {
                return staged.Failure;
            }

            record = staged.Value!;
        }

        if (cancel.IsCancellationRequested)
        {
            Discard(store, record.ExtractedFolder, quitting: true);
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        // Clean leftover Move folders only after the archive is fully validated and staged, protecting both the live
        // stash and the candidate sibling, and clear completed Move fields atomically in the ImportPending write (G36).
        // On failure or cancellation before ImportPending, leave settings.json untouched (G36).
        var (leftOverFailures, clearCopy, clearRemoval) = StashMove.CleanLeftOver(
            keeper, stash, (action, path, step) => store.RetryHeldFile(action, path, step, cancel: cancel),
            store.RetryDuration, store.Thread.WaitAnsweringReads, extraKeep: record.ExtractedFolder, cancel: cancel);
        if (leftOverFailures.FirstOrDefault() is { } unfinished)
        {
            Discard(store, record.ExtractedFolder, quitting: cancel.IsCancellationRequested);
            return unfinished;
        }

        if (cancel.IsCancellationRequested)
        {
            Discard(store, record.ExtractedFolder, quitting: true);
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        // Last, so an import refused for anything above has not emptied the clipboard (G26).
        if (lastStep?.Take(store, subject, cancel) is { } notTaken)
        {
            Discard(store, record.ExtractedFolder, quitting: cancel.IsCancellationRequested);
            return notTaken;
        }

        // The point of no return, landed before the stash is touched: from here the next start finishes the import.
        var recorded = StashMove.WaitAnsweringReads(store, keeper.ChangeNow(s =>
            StashMove.ApplyClearedFields(s, clearCopy, clearRemoval) with { ImportPending = record }));
        if (!recorded.Succeeded)
        {
            Discard(store, record.ExtractedFolder, quitting: cancel.IsCancellationRequested);
            return recorded.Failure;
        }

        // From here this store is not the record: nothing it is asked runs, and the folder holding its file is renamed away.
        store.ImportSpent = true;
        store.Connection.Dispose();
        MoveFolders.FileStep fileStep = (action, file, step) => store.RetryHeldFile(action, file, step, cancel: cancel);
        var steps = new StashImportFolders.Steps(
            (action, folder, step) => StashImportFolders.RetryFolderStep(action, folder, store.RetryDuration, step, store.Thread.WaitAnsweringReads, cancel),
            folder => store.Recycle([folder], cancel)[0],
            written => StashMove.WaitAnsweringReads(store, written),
            fileStep,
            replaced => OpenWithCopies.EndAllInReplacedStore(replaced, store.OpenWithRoot, fileStep, store.RetryDuration, cancel));
        var finished = StashImportFolders.Finish(Action, keeper, record, stash, steps, progress, cancel);
        var attempt = ImportAttempt.Replaced(store.Folder.Root);
        return finished.Succeeded ? Outcome<ImportAttempt>.Of(attempt) : Outcome<ImportAttempt>.FailAfterCommit(finished.Failure, attempt);
    }

    /// <summary>
    /// Self-contained candidate staging step: extracts <paramref name="archive"/> into a fresh sibling folder beside
    /// <paramref name="stash"/> with CRC-32 and byte-length verification, opens and migrates the staged store, validates
    /// every row and its recoverability without mutating live state or running recovery/recycle seams, and writes the
    /// staging marker only after all checks pass. On refusal or failure, discards the candidate folder and mutates
    /// nothing else.
    /// </summary>
    internal static Outcome<ImportPending> StageCandidate(
        StoreContext store, string stash, ReadArchive archive, string subject, IProgress<TransferProgress>? progress, CancellationToken cancel = default)
    {
        var record = StashImportFolders.Record(stash, archive.Settings);
        // An archive another program takes hold of part way through is extracted again, from an empty folder, for the
        // held-file duration (G35).
        var staged = HeldFileRetry.RunWhileHeld(
            store.RetryDuration,
            () =>
            {
                if (cancel.IsCancellationRequested)
                {
                    return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
                }

                Discard(store, record.ExtractedFolder);
                return Stage(store, archive, record, subject, progress, cancel);
            },
            attempt => attempt.Failure?.Reason == HeldFileRetry.HeldReason,
            store.Thread.WaitAnsweringReads,
            cancel);
        if (!staged.Succeeded)
        {
            Discard(store, record.ExtractedFolder, quitting: cancel.IsCancellationRequested);
            return staged.Failure;
        }

        return Outcome<ImportPending>.Of(record);
    }

    // The archive's files extracted into the record's folder with IEEE CRC-32 and byte-length verification, the queued
    // reads answered between chunks (G1); its store opened, migrated and validated there (G31); then the marker written.
    // Failures name the import and the archive.
    private static Outcome Stage(StoreContext store, ReadArchive archive, ImportPending record, string subject, IProgress<TransferProgress>? progress, CancellationToken cancel)
    {
        var folder = record.ExtractedFolder;
        try
        {
            if (cancel.IsCancellationRequested)
            {
                return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
            }

            Directory.CreateDirectory(folder);
            var chunk = new byte[Chunk];
            progress?.Report(new TransferProgress(TransferPhase.Extracting, 0, archive.Files.Count));
            for (var i = 0; i < archive.Files.Count; i++)
            {
                if (cancel.IsCancellationRequested)
                {
                    return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
                }

                var (entry, path) = archive.Files[i];
                var target = Path.Combine(folder, path);
                // Every entry's name was checked to be a root file, a file of originals\ or the store; this is the last word.
                if (!Inside(target, folder))
                {
                    return Failure.Refusal(Action, subject, TransferReasons.NotAnExport);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (!ArchiveEntryIntegrity.CopyVerified(
                        entry,
                        to,
                        chunk,
                        () =>
                        {
                            cancel.ThrowIfCancellationRequested();
                            store.Thread.AnswerQueuedReads();
                        }))
                    {
                        return Failure.Refusal(Action, subject, TransferReasons.Damaged);
                    }
                }

                progress?.Report(new TransferProgress(TransferPhase.Extracting, i + 1, archive.Files.Count));
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }
        catch (InvalidDataException e)
        {
            // A damaged archive is refused as unreadable (G35); one another program holds failed.
            return HeldFileRetry.IsHeldRefusal(e) ? new Failure(Action, subject, HeldFileRetry.HeldReason) : Failure.Refusal(Action, subject, TransferReasons.Damaged);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Failure(Action, subject, HeldFileRetry.IsHeldRefusal(e) ? HeldFileRetry.HeldReason : HeldFileRetry.ReasonFor(e));
        }

        if (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        var staging = new StashFolder(folder);
        var staged = StoreOpen.OpenStaged(store, staging, TransferReasons.NotAnExport, StagedStore.Read);
        if (!staged.Succeeded)
        {
            return staged.Failure with { Action = Action, Subject = subject };
        }

        if (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        if (!staged.Value!.AgreesWith(staging, archive.Manifest.Items))
        {
            return Failure.Refusal(Action, subject, TransferReasons.NotAnExport);
        }

        if (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
        }

        var marker = Path.Combine(folder, record.Marker);
        return store.RetryHeldFile(Action, marker, () => File.WriteAllBytes(marker, []), cancel: cancel);
    }

    // The extracted folder of an import that did not reach its record, which only this import made: deleted whole, or,
    // while a file in it is still held, left to the next start's sweep.
    private static void Discard(StoreContext store, string folder, bool quitting = false)
    {
        if (Directory.Exists(folder))
        {
            StashImportFolders.RetryFolderStep(Action, folder, quitting ? TimeSpan.Zero : store.RetryDuration, () => Directory.Delete(folder, recursive: true), store.Thread.WaitAnsweringReads);
        }
    }

    private static FileStream OpenArchive(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    // The archive opened and read, again from a fresh open while another program holds it (its open or any read of it
    // refused), for at most the held-file duration; then the refusal names it as held (G35, E3).
    private static Outcome<ReadArchive> ReadWhileHeld(string path, string subject, TimeSpan duration, Action<TimeSpan>? wait, bool computeFingerprint = true, Action? afterChunk = null, CancellationToken cancel = default) =>
        HeldFileRetry.RunWhileHeld(
            duration,
            () =>
            {
                if (cancel.IsCancellationRequested)
                {
                    return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
                }

                var opened = HeldFileRetry.Run(Action, path, TimeSpan.Zero, () => OpenArchive(path), cancel: cancel);
                if (!opened.Succeeded)
                {
                    return (Outcome<ReadArchive>)opened.Failure;
                }

                try
                {
                    return StashArchive.Read(opened.Value!, Action, subject, computeFingerprint, afterChunk);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return Failure.Refusal(Action, subject, HeldFileRetry.CancelledReason);
                }
            },
            read => read.Failure?.Reason == HeldFileRetry.HeldReason,
            wait,
            cancel);

    /// <summary>
    /// What the extracted store records, read once in the staging folder after its Open with… sessions are let go: how
    /// many items it lists, each row's file names, plain and in its steps' and records' JSON, which its open would join
    /// to the stash folder, and whether every record decodes as a build writes it.
    /// </summary>
    private sealed record StagedStore(long Listed, IReadOnlyList<StagedStore.Row> Rows, bool Decodes)
    {
        public static StagedStore Read(StoreContext staged, long? originalVersion)
        {
            if (!SavedLayerText.HasSchema(staged) || !PinnedTags.HasSchema(staged) || !PinnedTags.HasValidRows(staged))
            {
                return Undecodable;
            }

            var invalidOwed = (long)staged.Scalar("SELECT COUNT(*) FROM items WHERE typeof(size_check_owed) <> 'integer' OR size_check_owed NOT IN (0, 1)")!;
            if (invalidOwed > 0)
            {
                return Undecodable;
            }

            // An Open with… session names a copy outside the stash, kept for an item of the PC that exported it or of the
            // stash this import replaces, whose sessions end with it (State: Open with…): the imported item has none here,
            // so no copy of another item is classified, or adopted, as its rewrite (G36, G27).
            staged.Execute("UPDATE items SET open_with_session = NULL WHERE open_with_session IS NOT NULL");
            try
            {
                var rows = staged.Query(
                    "SELECT finished_file, original_file, original_in_originals, pending_steps, deleted, held_copies, open_with_session, adoption_undo, layers, previous_layers FROM items",
                    r => new Row(r.GetString(0), r.GetString(1), r.GetBoolean(2), Text(r, 3), r.GetBoolean(4), Text(r, 5), Text(r, 6), Text(r, 7), Text(r, 8), Text(r, 9)));
                if (!rows.All(row => row.Decodes()))
                {
                    return Undecodable;
                }

                // The items the stash lists, read as its listing reads them, so a table or column a listing needs that is
                // missing throws as no such table or column, and the count is the one the export's manifest gives (G36).
                var listed = StashItem.CountListed(staged);
                staged.Scalar("SELECT COUNT(item_id) + COUNT(used_at) FROM uses");
                // Stores below version 5 got their strings in step 5's migration. In a version-5 or newer archive the
                // layer lists alone determine the text we carry into the replacement.
                if (originalVersion is null || originalVersion >= SavedLayerText.SchemaVersion)
                {
                    SavedLayerText.RefreshStaged(staged);
                }

                return new(listed, rows, Decodes: true);
            }
            catch (Exception e) when (e is not Microsoft.Data.Sqlite.SqliteException)
            {
                // A value no build writes (a format, a time, a missing name) that a reader of the rows rejects by throwing:
                // refused by name as no export, never thrown (G35). SQLite's own errors stay the open's to name or retry.
                return Undecodable;
            }
        }

        private static readonly StagedStore Undecodable = new(0, [], Decodes: false);

        /// <summary>
        /// Whether this is the store of the archive that carried it (G36, G35): as many items as its manifest says, every
        /// name a row records a plain file name, so no step its open finishes reaches outside the stash folder, and every
        /// settled item's files in the folder. An archive no ImageStash wrote is refused before its record.
        /// </summary>
        public bool AgreesWith(StashFolder staging, int manifestItems)
        {
            if (!Decodes || Listed != manifestItems)
            {
                return false;
            }

            try
            {
                var decoded = Rows.Select(row => (
                    Row: row,
                    Steps: row.PendingSteps is null ? [] : PendingStep.Decode(row.PendingSteps),
                    Undo: row.AdoptionUndo is null ? null : Store.AdoptionUndo.Decode(row.AdoptionUndo))).ToList();
                return decoded.All(entry => entry.Row.Names().All(name => StashArchive.IsPlainFileName(name) && !StashArchive.IsReservedRootName(name!))
                    && PendingStepRecovery.IsRecoverableWithoutWork(
                        staging,
                        entry.Row.FinishedFile,
                        entry.Row.OriginalFile,
                        entry.Row.InOriginals,
                        entry.Row.Deleted,
                        entry.Steps,
                        entry.Row.AdoptionUndo))
                    && !PendingStepRecovery.HasConflictingDestructiveSteps(
                        staging,
                        [.. decoded.Select(entry => (entry.Row.FinishedFile, entry.Row.OriginalFile, entry.Row.InOriginals, entry.Row.Deleted, entry.Steps, entry.Undo))]);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string? Text(Microsoft.Data.Sqlite.SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);

        public sealed record Row(
            string FinishedFile,
            string OriginalFile,
            bool InOriginals,
            string? PendingSteps,
            bool Deleted,
            string? HeldCopies,
            string? OpenWith,
            string? AdoptionUndo,
            string? Layers,
            string? PreviousLayers)
        {
            /// <summary>
            /// Whether its layer lists, adoption undo record, pending steps, and held copies decode as a build writes
            /// them, with legal step shapes and required fields so startup recovery will not fail or poison the stash.
            /// </summary>
            public bool Decodes()
            {
                try
                {
                    if (!LayerList.FromJson(Layers, FinishedFile).Succeeded)
                    {
                        return false;
                    }

                    if (PreviousLayers is not null && !LayerList.FromJson(PreviousLayers, FinishedFile).Succeeded)
                    {
                        return false;
                    }

                    if (AdoptionUndo is not null && Store.AdoptionUndo.Decode(AdoptionUndo) is null)
                    {
                        return false;
                    }

                    if (PendingSteps is not null)
                    {
                        var steps = PendingStep.Decode(PendingSteps);
                        var kind = PendingStepRecovery.ClassifySteps(steps);
                        if (steps.Count == 0 || kind == PendingStepKind.Invalid)
                        {
                            return false;
                        }

                        if (kind == PendingStepKind.BatchUndoRemoval && (!Deleted || !BatchRemoval.IsBatchUndo(steps, FinishedFile)))
                        {
                            return false;
                        }
                    }

                    if (HeldCopies is not null && !HeldCopy.Decode(HeldCopies).All(copy => copy is { File: not null, Copy: not null }))
                    {
                        return false;
                    }

                    return true;
                }
                catch (JsonException)
                {
                    return false;
                }
            }

            // Every name the store joins to a folder of the stash: a column or record that comes to name a file joins here.
            // A step's previous name is the item's name, which a rename's undo puts back, never a file's.
            public IEnumerable<string?> Names()
            {
                var steps = PendingSteps is null ? [] : PendingStep.Decode(PendingSteps);
                var copies = HeldCopies is null ? [] : HeldCopy.Decode(HeldCopies);
                var session = OpenWith is null ? null : OpenWithRecord.Decode(OpenWith);
                var undo = AdoptionUndo is null ? null : Store.AdoptionUndo.Decode(AdoptionUndo);
                return
                [
                    FinishedFile, OriginalFile,
                    .. steps.SelectMany(step => new[] { step.From, step.To }),
                    .. copies.Select(copy => copy.Copy),
                    .. session is null ? [] : new[] { session.Folder, session.File },
                    .. undo is null ? [] : new[] { undo.OriginalFile, undo.FinishedFile }.Concat(undo.HeldCopy is { } held ? [held] : []),
                ];
            }
        }
    }
}
