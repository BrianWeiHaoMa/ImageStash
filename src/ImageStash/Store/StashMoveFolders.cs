using ImageStash.Files;

namespace ImageStash.Store;

/// <summary>
/// The folders a Move copies into and removes (State: Move): paths compared as Windows compares names, ignoring case; a
/// folder found inside another under a spelling the comparison cannot see (a short name, a link), by a marker written in
/// one and looked for under the other; and a folder emptied, store file last, only while it holds a store at its root or
/// no file at all, so a field a hand edited never empties a folder that is not a stash and no removal takes the stash.
/// </summary>
internal static class MoveFolders
{
    internal const string MarkerPrefix = ".imagestash-move-";

    /// <summary>One file step, retried while the file is held as the caller's thread retries (G35).</summary>
    public delegate Outcome FileStep(string action, string path, Action step);

    /// <summary>The full path, its trailing separator trimmed (a drive's root keeps it).</summary>
    public static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Whether <paramref name="folder"/> is a volume root (e.g. <c>E:\</c>), which Windows refuses to delete.</summary>
    public static bool IsVolumeRoot(string folder) => Path.GetDirectoryName(Full(folder)) is null;

    public static bool Same(string a, string b) => string.Equals(Comparable(a), Comparable(b), StringComparison.OrdinalIgnoreCase);

    public static bool Inside(string path, string folder)
    {
        var within = Comparable(folder);
        within = Path.EndsInDirectorySeparator(within) ? within : within + Path.DirectorySeparatorChar;
        var full = Comparable(path);
        return full.Length > within.Length && full.StartsWith(within, StringComparison.OrdinalIgnoreCase);
    }

    // Strip \\?\ and \\?\UNC\ only after Path.GetFullPath so extended and conventional spellings match while literal
    // trailing-dot or trailing-space segments kept by \\?\ stay distinct from normalized names.
    private static string Comparable(string path)
    {
        var full = Full(path);
        return full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + full[8..]
            : full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..]
            : full;
    }

    /// <summary>A folder is named by its own name, a drive's root by its whole path.</summary>
    public static string Subject(string folder)
    {
        try
        {
            var full = Full(folder);
            return Path.GetFileName(full) is { Length: > 0 } name ? name : full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return folder;
        }
    }

    /// <summary>
    /// Where <paramref name="folder"/> lies at or under <paramref name="within"/>, spelled as <paramref name="within"/>
    /// spells it, or null when it lies elsewhere: a marker file written into the folder, looked for under the other, and
    /// deleted again through <paramref name="step"/>. A folder the marker cannot be written into, or a marker that cannot
    /// be deleted, fails, naming <paramref name="action"/>; a marker left behind is the emptying's (<see cref="Empty"/>).
    /// </summary>
    public static Outcome<string?> SpelledUnder(string action, string folder, string within, FileStep step, bool checkLinkedWork = false) =>
        SpelledUnderWithMarker(action, folder, within, step, checkLinkedWork).Outcome;

    /// <summary>
    /// As <see cref="SpelledUnder"/>, also reporting whether a marker file was left in <paramref name="folder"/> because
    /// its deletion failed.
    /// </summary>
    public static (Outcome<string?> Outcome, bool MarkerLeft) SpelledUnderWithMarker(string action, string folder, string within, FileStep step, bool checkLinkedWork = false)
    {
        if (!Directory.Exists(within))
        {
            return (Outcome<string?>.Of(null), false);
        }

        var marker = Path.Combine(folder, MarkerPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(marker, []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (new Failure(action, Subject(folder), HeldFileRetry.ReasonFor(e)), false);
        }

        Outcome<string?> found;
        try
        {
            var file = FindMarkerUnder(within, Path.GetFileName(marker), checkLinkedWork);
            found = Outcome<string?>.Of(file is null ? null : Path.GetDirectoryName(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            found = new Failure(action, Subject(within), HeldFileRetry.ReasonFor(e));
        }

        // A scanner may hold the fresh marker for a moment (E3). One a kill leaves is in .work\, cleared at the next
        // start, or in a chosen folder the copy in progress names, which the next start empties.
        var deleted = step(action, marker, () => File.Delete(marker));
        return deleted.Succeeded ? (found, false) : (deleted.Failure, true);
    }

    /// <summary>Whether a file name has the exact shape of a Move marker (<c>.imagestash-move-&lt;32 hex&gt;</c>).</summary>
    public static bool IsMarkerName(string name) =>
        name.StartsWith(MarkerPrefix, StringComparison.OrdinalIgnoreCase)
        && name.Length == MarkerPrefix.Length + 32
        && name[MarkerPrefix.Length..].All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'));

    /// <summary>Whether <paramref name="file"/> is a zero-byte Move marker created by <see cref="SpelledUnderWithMarker"/>.</summary>
    public static bool IsZeroByteMarker(FileInfo file)
    {
        if (!IsMarkerName(file.Name))
        {
            return false;
        }

        try
        {
            return file.Exists && file.Length == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A marker <see cref="SpelledUnder"/> wrote, which a kill or a held file may have left behind.</summary>
    public static bool IsMarker(string file) => Path.GetFileName(file).StartsWith(MarkerPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Empties <paramref name="folder"/>, verifying file ownership from a readable <c>stash.db</c> before deleting any
    /// file, bounding directory link traversal, preserving unowned files and their containing directories, and removing
    /// <c>stash.db</c> strictly last (State: Move, G28, G29, G30, G35).
    /// </summary>
    public static Outcome Empty(
        string action,
        string folder,
        string stash,
        bool partialCopy,
        FileStep step,
        IProgress<MoveProgress>? progress,
        string? extraKeep = null,
        Func<string, bool>? isVolumeRoot = null,
        CancellationToken cancel = default) =>
        EmptyWithStatus(action, folder, stash, partialCopy, step, progress, TimeSpan.Zero, null, extraKeep, isVolumeRoot, cancel).Outcome;

    /// <summary>
    /// As <see cref="Empty"/>, also reporting <see cref="EmptyResult.ClearField"/> so callers clear the pending Move
    /// settings field only once no file of that stash copy (nor an unreadable store file beside other files) remains.
    /// </summary>
    public static EmptyResult EmptyWithStatus(
        string action,
        string folder,
        string stash,
        bool partialCopy,
        FileStep step,
        IProgress<MoveProgress>? progress,
        TimeSpan retryDuration,
        Action<TimeSpan>? wait,
        string? extraKeep = null,
        Func<string, bool>? isVolumeRoot = null,
        CancellationToken cancel = default)
    {
        var subject = Subject(folder);
        if (!Directory.Exists(folder))
        {
            return new EmptyResult(Outcome.Done, ClearField: true);
        }

        var hidden = Directory.Exists(stash) ? StashUnder(action, folder, stash, step) : Outcome<string?>.Of(null);
        if (!hidden.Succeeded)
        {
            return new EmptyResult(hidden.Failure, ClearField: false);
        }

        var keep = hidden.Value ?? (Inside(stash, folder) ? stash : null);
        if (Same(folder, stash) || (keep is not null && Same(keep, folder)))
        {
            return new EmptyResult(new Failure(action, subject, MoveReasons.TheStashItself), ClearField: true);
        }

        if (keep is not null && (partialCopy || !Inside(keep, folder)))
        {
            // A partial copy never holds the stash it was copied from; the stash found beside the folder holds the folder.
            return new EmptyResult(new Failure(action, subject, partialCopy && Inside(keep, folder) ? MoveReasons.HoldsTheStash : MoveReasons.InsideTheStash), ClearField: true);
        }

        // A partial copy may lie inside the stash it was copied from; a folder moved away from never does.
        if (!partialCopy && Inside(folder, stash))
        {
            return new EmptyResult(new Failure(action, subject, MoveReasons.InsideTheStash), ClearField: true);
        }

        // When a staged import candidate sits beside a nested live stash, protect it under folder's spelling too.
        string? keepExtra = null;
        if (extraKeep is not null)
        {
            if (keep is not null && Path.GetDirectoryName(keep) is { } keepParent
                && Path.GetDirectoryName(Full(extraKeep)) is { } extraParent
                && Same(extraParent, Path.GetDirectoryName(Full(stash)) ?? ""))
            {
                keepExtra = Path.Combine(keepParent, Path.GetFileName(Full(extraKeep)));
            }
            else if (Inside(extraKeep, folder))
            {
                keepExtra = extraKeep;
            }
        }

        bool IsProtected(string path) =>
            (keep is not null && (Same(path, keep) || Inside(path, keep)))
            || (keepExtra is not null && (Same(path, keepExtra) || Inside(path, keepExtra)));

        bool HoldsProtected(string inner) =>
            (keep is not null && Inside(keep, inner))
            || (keepExtra is not null && Inside(keepExtra, inner));

        var scanned = MoveFolderOwnership.Scan(folder, IsProtected, HoldsProtected);
        if (!scanned.Succeeded)
        {
            return new EmptyResult(scanned.Failure with { Action = action }, ClearField: false);
        }

        var scan = scanned.Value!;
        var removeRoot = !partialCopy && keep is null && keepExtra is null && !(isVolumeRoot ?? IsVolumeRoot)(folder);

        if (scan.StoreFile is null)
        {
            return EmptyWithoutStore(action, subject, folder, scan, removeRoot, step, progress, cancel);
        }

        var ownership = MoveFolderOwnership.ReadOwnership(action, folder, scan.StoreFile, retryDuration, wait, cancel);
        if (ownership.RetryableFailure is { } retryable)
        {
            return new EmptyResult(retryable, ClearField: false);
        }

        if (ownership.UnreadableFailure is { } unreadable)
        {
            return EmptyUnreadableStore(action, subject, folder, partialCopy, scan, ownership.IsCorruptOrTruncated, unreadable, removeRoot, step, progress, cancel);
        }

        return DeleteOwnedAndFinalize(action, subject, folder, scan, ownership.Owned!, removeRoot, step, progress, cancel);
    }

    // No stash.db at root: empty only when holding at most Move's zero-byte markers and empty stash subfolders;
    // refuse without deleting any non-marker file or unexpected entry.
    private static EmptyResult EmptyWithoutStore(
        string action, string subject, string folder, MoveFolderOwnership.FolderScan scan, bool removeRoot,
        FileStep step, IProgress<MoveProgress>? progress, CancellationToken cancel)
    {
        if (scan.HasOtherEntries || scan.StoreAuxiliaryFiles.Count > 0)
        {
            return new EmptyResult(new Failure(action, subject, MoveReasons.NotAStash), ClearField: true);
        }

        var markerClean = DeleteFiles(action, subject, scan.MoveMarkers, step, progress, doneBefore: 0, total: scan.MoveMarkers.Count, cancel);
        if (!markerClean.Succeeded)
        {
            return new EmptyResult(markerClean, ClearField: false);
        }

        var dirsClean = DeleteEmptyStashFolders(action, subject, scan, folder, removeRoot, step, cancel);
        return new EmptyResult(dirsClean, ClearField: dirsClean.Succeeded);
    }

    // Unreadable stash.db: delete only a lone corrupt/truncated partial-copy database with no other files or SQLite
    // sidecars beside it (e.g., a kill mid-copy of stash.db); preserve newer-version, hot-journal, or occupied folders.
    private static EmptyResult EmptyUnreadableStore(
        string action, string subject, string folder, bool partialCopy, MoveFolderOwnership.FolderScan scan, bool isCorruptOrTruncated,
        Failure unreadable, bool removeRoot, FileStep step, IProgress<MoveProgress>? progress, CancellationToken cancel)
    {
        if (!partialCopy || !isCorruptOrTruncated || scan.HasOtherEntries || scan.StoreAuxiliaryFiles.Count > 0)
        {
            return new EmptyResult(unreadable, ClearField: false);
        }

        List<string> loneFiles = [.. scan.MoveMarkers, scan.StoreFile!];
        var loneDeleted = DeleteFiles(action, subject, loneFiles, step, progress, doneBefore: 0, total: loneFiles.Count, cancel);
        if (!loneDeleted.Succeeded)
        {
            return new EmptyResult(loneDeleted, ClearField: false);
        }

        var loneDirs = DeleteEmptyStashFolders(action, subject, scan, folder, removeRoot, step, cancel);
        return new EmptyResult(loneDirs, ClearField: loneDirs.Succeeded);
    }

    private static EmptyResult DeleteOwnedAndFinalize(
        string action, string subject, string folder, MoveFolderOwnership.FolderScan scan, MoveFolderOwnership.OwnedSets owned,
        bool removeRoot, FileStep step, IProgress<MoveProgress>? progress, CancellationToken cancel)
    {
        var ownedRootFiles = new List<string>();
        var unownedRootFiles = new List<string>();
        foreach (var file in scan.RootFiles)
        {
            (owned.Root.Contains(Path.GetFileName(file)) ? ownedRootFiles : unownedRootFiles).Add(file);
        }

        var ownedOrigFiles = new List<string>();
        var unownedOrigFiles = new List<string>();
        foreach (var file in scan.OriginalsFiles)
        {
            (owned.Originals.Contains(Path.GetFileName(file)) ? ownedOrigFiles : unownedOrigFiles).Add(file);
        }

        List<string> unownedEntries = [.. unownedRootFiles, .. unownedOrigFiles, .. scan.UnexpectedEntries];
        List<string> ownedFiles = [.. ownedRootFiles, .. ownedOrigFiles, .. scan.WorkFiles, .. scan.MoveMarkers];
        var total = ownedFiles.Count + (unownedEntries.Count == 0 ? scan.StoreAuxiliaryFiles.Count + 1 : 0);

        progress?.Report(new MoveProgress(MovePhase.Removing, 0, total));
        var deletedOwned = DeleteFiles(action, subject, ownedFiles, step, progress, doneBefore: 0, total, cancel);
        if (!deletedOwned.Succeeded)
        {
            return new EmptyResult(deletedOwned, ClearField: false);
        }

        foreach (var workSub in scan.WorkDirs)
        {
            var removedSub = RemoveDirectory(action, subject, workSub, step, cancel);
            if (!removedSub.Succeeded)
            {
                return new EmptyResult(removedSub, ClearField: false);
            }
        }

        if (scan.WorkDir is not null && !scan.WorkHoldsProtected)
        {
            var removedWork = RemoveDirectory(action, subject, scan.WorkDir, step, cancel);
            if (!removedWork.Succeeded)
            {
                return new EmptyResult(removedWork, ClearField: false);
            }
        }

        if (scan.OriginalsDir is not null && !scan.OriginalsHoldsProtected && !scan.OriginalsHasUnexpected && unownedOrigFiles.Count == 0)
        {
            var removedOrig = RemoveDirectory(action, subject, scan.OriginalsDir, step, cancel);
            if (!removedOrig.Succeeded)
            {
                return new EmptyResult(removedOrig, ClearField: false);
            }
        }

        // Unowned files, unexpected subdirectories, or directory reparse points remain: keep stash.db and the pending
        // field intact so cleanup stays retryable and never clears as NotAStash (State: Move, G28, G29, G30).
        if (unownedEntries.Count > 0)
        {
            return new EmptyResult(new Failure(action, Subject(unownedEntries[0]), MoveReasons.UnownedFileLeft), ClearField: false);
        }

        // Delete SQLite auxiliary files and stash.db strictly last.
        List<string> storeLast = [.. scan.StoreAuxiliaryFiles, scan.StoreFile!];
        var deletedStore = DeleteFiles(action, subject, storeLast, step, progress, doneBefore: ownedFiles.Count, total, cancel);
        if (!deletedStore.Succeeded)
        {
            return new EmptyResult(deletedStore, ClearField: false);
        }

        if (removeRoot)
        {
            var removedRoot = RemoveDirectory(action, subject, folder, step, cancel);
            if (!removedRoot.Succeeded)
            {
                return new EmptyResult(removedRoot, ClearField: false);
            }
        }

        return new EmptyResult(Outcome.Done, ClearField: true);
    }

    private static Outcome DeleteFiles(
        string action, string subject, IReadOnlyList<string> files, FileStep step, IProgress<MoveProgress>? progress, int doneBefore, int total, CancellationToken cancel)
    {
        for (var i = 0; i < files.Count; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                return Failure.Refusal(action, subject, HeldFileRetry.CancelledReason);
            }

            var file = files[i];
            var deleted = step(action, file, () =>
            {
                // Avoid File.Exists, which returns false on access-denied probes and would silently skip a file left behind.
                try
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    }

                    File.Delete(file);
                }
                catch (FileNotFoundException)
                {
                }
            });
            if (!deleted.Succeeded)
            {
                return deleted;
            }

            progress?.Report(new MoveProgress(MovePhase.Removing, doneBefore + i + 1, total));
        }

        return Outcome.Done;
    }

    private static Outcome DeleteEmptyStashFolders(
        string action, string subject, MoveFolderOwnership.FolderScan scan, string folder, bool removeRoot, FileStep step, CancellationToken cancel)
    {
        if (scan.WorkDir is not null && !scan.WorkHoldsProtected)
        {
            var removedWork = RemoveDirectory(action, subject, scan.WorkDir, step, cancel);
            if (!removedWork.Succeeded)
            {
                return removedWork;
            }
        }

        if (scan.OriginalsDir is not null && !scan.OriginalsHoldsProtected && !scan.OriginalsHasUnexpected)
        {
            var removedOrig = RemoveDirectory(action, subject, scan.OriginalsDir, step, cancel);
            if (!removedOrig.Succeeded)
            {
                return removedOrig;
            }
        }

        return removeRoot ? RemoveDirectory(action, subject, folder, step, cancel) : Outcome.Done;
    }

    private static Outcome RemoveDirectory(string action, string subject, string path, FileStep step, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested)
        {
            return Failure.Refusal(action, subject, HeldFileRetry.CancelledReason);
        }

        return step(action, path, () =>
        {
            try
            {
                Directory.Delete(path, recursive: false);
            }
            catch (DirectoryNotFoundException)
            {
            }
        });
    }

    // Searches within for markerName without recursively crawling directory reparse points outside within.
    // When checkLinkedWork is true (used by StashUnder), checks link\.work\<marker> for an aliased nested stash
    // without matching a junction that points directly to .work (which would misidentify the parent as the live stash).
    private static string? FindMarkerUnder(string within, string markerName, bool checkLinkedWork)
    {
        var pending = new Queue<DirectoryInfo>();
        pending.Enqueue(new DirectoryInfo(within));
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            var direct = Path.Combine(current.FullName, markerName);
            if (File.Exists(direct))
            {
                return direct;
            }

            foreach (var sub in current.EnumerateDirectories())
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (checkLinkedWork)
                    {
                        var inLinkedWork = Path.Combine(sub.FullName, StashFolder.WorkFolderName, markerName);
                        if (File.Exists(inLinkedWork))
                        {
                            return inLinkedWork;
                        }
                    }
                }
                else
                {
                    pending.Enqueue(sub);
                }
            }
        }

        return null;
    }

    /// <summary>Every file under the folder at any depth, none inside <paramref name="skip"/>.</summary>
    public static IEnumerable<string> FilesIn(string folder, string? skip) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(file => skip is null || !Inside(file, skip));

    /// <summary>Every folder under the folder at any depth, <paramref name="skip"/> and what it holds left out.</summary>
    public static IEnumerable<string> FoldersIn(string folder, string? skip) =>
        Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Where(inner => skip is null || !(Same(inner, skip) || Inside(inner, skip)));

    public static bool IsStoreFile(string folder, string file) => Same(file, Path.Combine(folder, StashFolder.StoreFileName));

    // The stash's root as the folder spells it, when the stash lies at or under the folder, or the folder at or under the
    // stash's .work\ (where the marker goes, the stash's own): the marker's folder is .work\, its parent the stash.
    private static Outcome<string?> StashUnder(string action, string folder, string stash, FileStep step)
    {
        var work = new StashFolder(stash).Work;
        try
        {
            Directory.CreateDirectory(work);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Failure(action, Subject(stash), HeldFileRetry.ReasonFor(e));
        }

        var found = SpelledUnder(action, work, folder, step, checkLinkedWork: true);
        return found.Succeeded && found.Value is { } spelledWork ? Outcome<string?>.Of(Path.GetDirectoryName(spelledWork)) : found;
    }
}
