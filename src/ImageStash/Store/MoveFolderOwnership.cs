using System.Text.Json;
using ImageStash.Files;
using Microsoft.Data.Sqlite;

namespace ImageStash.Store;

/// <summary>
/// Result of emptying a pending Move folder (<see cref="MoveFolders.EmptyWithStatus"/>): its outcome and whether no
/// file of that stash copy (nor an unreadable store file beside other files) remains so the settings field may clear
/// (State: Move, G28, G29, G30).
/// </summary>
internal sealed record EmptyResult(Outcome Outcome, bool ClearField);

/// <summary>
/// Establishes which files in a pending Move folder belong to its stash copy from its <c>stash.db</c> before any file
/// is deleted, and scans the folder without traversing directory reparse points (State: Move, G28, G29, G30, G35).
/// </summary>
internal static class MoveFolderOwnership
{
    private const int SqliteError = 1;
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;
    private const int SqliteReadOnlyRollback = 776;

    internal sealed record OwnedSets(HashSet<string> Root, HashSet<string> Originals);

    internal sealed record OwnershipRead(OwnedSets? Owned, Failure? RetryableFailure, Failure? UnreadableFailure, bool IsCorruptOrTruncated = false);

    internal sealed record FolderScan(
        string? StoreFile,
        List<string> StoreAuxiliaryFiles,
        List<string> MoveMarkers,
        List<string> RootFiles,
        List<string> OriginalsFiles,
        string? OriginalsDir,
        bool OriginalsHoldsProtected,
        bool OriginalsHasUnexpected,
        string? WorkDir,
        bool WorkHoldsProtected,
        List<string> WorkFiles,
        List<string> WorkDirs,
        List<string> UnexpectedEntries)
    {
        public bool HasOtherEntries =>
            RootFiles.Count > 0 || OriginalsFiles.Count > 0 || WorkFiles.Count > 0 || WorkDirs.Count > 0 || UnexpectedEntries.Count > 0;
    }

    /// <summary>
    /// Reads <paramref name="storeFile"/> read-only through SQLite-aware held-file retries (<see cref="HeldFileRetry.OpenStore"/>)
    /// and collects every file name accounted for in the root and <c>originals\</c> across all <c>items</c> rows
    /// (deleted rows, pending steps, and adoption undo records included).
    /// </summary>
    public static OwnershipRead ReadOwnership(
        string action, string folder, string storeFile, TimeSpan retryDuration, Action<TimeSpan>? wait, CancellationToken cancel)
    {
        var subject = MoveFolders.Subject(folder);
        var read = HeldFileRetry.OpenStore(
            action,
            storeFile,
            retryDuration,
            () => QueryOwned(action, folder, storeFile, subject),
            wait,
            cancel);
        if (!read.Succeeded)
        {
            return read.Failure.Reason is HeldFileRetry.HeldReason or HeldFileRetry.CancelledReason
                ? new OwnershipRead(null, read.Failure, null)
                : new OwnershipRead(null, null, new Failure(action, subject, MoveReasons.UnreadableStore));
        }

        return read.Value!;
    }

    /// <summary>
    /// Scans <paramref name="folder"/> without ever descending into a directory reparse point (junction or symbolic
    /// link), separating stash system files, <c>.work\</c> entries, candidate root and <c>originals\</c> files, and
    /// unexpected files/directories/links while skipping protected subtrees (<paramref name="isProtected"/>).
    /// </summary>
    public static Outcome<FolderScan> Scan(string folder, Func<string, bool> isProtected, Func<string, bool> holdsProtected)
    {
        string? storeFile = null;
        var storeAux = new List<string>();
        var moveMarkers = new List<string>();
        var rootFiles = new List<string>();
        var originalsFiles = new List<string>();
        string? originalsDir = null;
        var originalsHoldsProtected = false;
        var originalsHasUnexpected = false;
        string? workDir = null;
        var workHoldsProtected = false;
        var workFiles = new List<string>();
        var workDirs = new List<string>();
        var unexpected = new List<string>();

        try
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (isProtected(entry.FullName))
                {
                    continue;
                }

                if (entry is DirectoryInfo dir)
                {
                    if (IsReparsePoint(dir))
                    {
                        unexpected.Add(dir.FullName);
                        continue;
                    }

                    if (string.Equals(dir.Name, StashFolder.WorkFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        workDir = dir.FullName;
                        workHoldsProtected = holdsProtected(dir.FullName);
                        CollectWorkEntries(dir, isProtected, holdsProtected, workFiles, workDirs);
                    }
                    else if (string.Equals(dir.Name, StashFolder.OriginalsFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        originalsDir = dir.FullName;
                        originalsHoldsProtected = holdsProtected(dir.FullName);
                        ScanOriginals(dir, isProtected, holdsProtected, originalsFiles, unexpected, ref originalsHasUnexpected);
                    }
                    else if (holdsProtected(dir.FullName))
                    {
                        CollectUnexpectedAroundProtected(dir, isProtected, holdsProtected, unexpected);
                    }
                    else
                    {
                        unexpected.Add(dir.FullName);
                    }
                }
                else if (entry is FileInfo file)
                {
                    if (MoveFolders.IsStoreFile(folder, file.FullName))
                    {
                        storeFile = file.FullName;
                    }
                    else if (StashArchive.IsStoreFileName(file.Name))
                    {
                        storeAux.Add(file.FullName);
                    }
                    else if (MoveFolders.IsZeroByteMarker(file))
                    {
                        moveMarkers.Add(file.FullName);
                    }
                    else
                    {
                        rootFiles.Add(file.FullName);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Failure(StashMove.Action, MoveFolders.Subject(folder), HeldFileRetry.ReasonFor(e));
        }

        workDirs.Sort((a, b) => b.Length.CompareTo(a.Length));
        return Outcome<FolderScan>.Of(new FolderScan(
            storeFile, storeAux, moveMarkers, rootFiles, originalsFiles, originalsDir, originalsHoldsProtected,
            originalsHasUnexpected, workDir, workHoldsProtected, workFiles, workDirs, unexpected));
    }

    private static void ScanOriginals(
        DirectoryInfo originals,
        Func<string, bool> isProtected,
        Func<string, bool> holdsProtected,
        List<string> originalsFiles,
        List<string> unexpected,
        ref bool originalsHasUnexpected)
    {
        foreach (var entry in originals.EnumerateFileSystemInfos())
        {
            if (isProtected(entry.FullName))
            {
                continue;
            }

            if (entry is DirectoryInfo sub)
            {
                if (!IsReparsePoint(sub) && holdsProtected(sub.FullName))
                {
                    var before = unexpected.Count;
                    CollectUnexpectedAroundProtected(sub, isProtected, holdsProtected, unexpected);
                    if (unexpected.Count > before)
                    {
                        originalsHasUnexpected = true;
                    }
                }
                else
                {
                    unexpected.Add(sub.FullName);
                    originalsHasUnexpected = true;
                }
            }
            else if (entry is FileInfo file)
            {
                originalsFiles.Add(file.FullName);
            }
        }
    }

    // Walks non-reparse directories on the ancestor chain to a nested protected stash so siblings beside the protected
    // subtree are preserved as unexpected entries without ever descending into the protected subtree or any link.
    private static void CollectUnexpectedAroundProtected(
        DirectoryInfo directory, Func<string, bool> isProtected, Func<string, bool> holdsProtected, List<string> unexpected)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (isProtected(entry.FullName))
            {
                continue;
            }

            if (entry is DirectoryInfo sub && !IsReparsePoint(sub) && holdsProtected(sub.FullName))
            {
                CollectUnexpectedAroundProtected(sub, isProtected, holdsProtected, unexpected);
            }
            else
            {
                unexpected.Add(entry.FullName);
            }
        }
    }

    // Collects every file and subdirectory inside .work\ without ever descending into a directory reparse point:
    // a reparse point inside .work\ is queued as a leaf directory (removed via non-recursive Directory.Delete) so its
    // target outside .work\ is never traversed or touched.
    private static void CollectWorkEntries(
        DirectoryInfo directory, Func<string, bool> isProtected, Func<string, bool> holdsProtected, List<string> workFiles, List<string> workDirs)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (isProtected(entry.FullName))
            {
                continue;
            }

            if (entry is DirectoryInfo sub)
            {
                if (IsReparsePoint(sub))
                {
                    workDirs.Add(sub.FullName);
                }
                else
                {
                    CollectWorkEntries(sub, isProtected, holdsProtected, workFiles, workDirs);
                    if (!holdsProtected(sub.FullName))
                    {
                        workDirs.Add(sub.FullName);
                    }
                }
            }
            else if (entry is FileInfo file)
            {
                workFiles.Add(file.FullName);
            }
        }
    }

    private static OwnershipRead QueryOwned(string action, string folder, string storeFile, string subject)
    {
        var unreadable = new OwnershipRead(null, null, new Failure(action, subject, MoveReasons.UnreadableStore));
        var corrupt = unreadable with { IsCorruptOrTruncated = true };
        try
        {
            if (new FileInfo(storeFile).Length == 0)
            {
                return corrupt;
            }

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = storeFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 1,
            }.ToString());
            connection.Open();

            long version;
            using (var versionCommand = connection.CreateCommand())
            {
                versionCommand.CommandText = "PRAGMA user_version";
                version = versionCommand.ExecuteScalar() is long v ? v : -1;
            }

            if (version < 1 || version > StoreSchema.CurrentVersion)
            {
                return unreadable;
            }

            var stashFolder = new StashFolder(folder);
            var ownedRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ownedOriginals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT finished_file, original_file, original_in_originals, pending_steps, adoption_undo FROM items";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                {
                    return unreadable;
                }

                var finishedFile = reader.GetString(0);
                var originalFile = reader.GetString(1);
                var originalInOriginals = reader.GetBoolean(2);
                if (!StashArchive.IsPlainFileName(finishedFile) || !StashArchive.IsPlainFileName(originalFile))
                {
                    return unreadable;
                }

                ownedRoot.Add(finishedFile);
                (originalInOriginals ? ownedOriginals : ownedRoot).Add(originalFile);

                if (!reader.IsDBNull(3))
                {
                    var steps = PendingStep.Decode(reader.GetString(3));
                    foreach (var step in steps)
                    {
                        if (step is null || !PendingStep.Kinds.Contains(step.Step)
                            || !StashArchive.IsPlainFileName(step.From) || !StashArchive.IsPlainFileName(step.To))
                        {
                            return unreadable;
                        }

                        ownedRoot.UnionWith(step.NamesIn(stashFolder, stashFolder.Root));
                        ownedOriginals.UnionWith(step.NamesIn(stashFolder, stashFolder.Originals));
                    }
                }

                if (!reader.IsDBNull(4))
                {
                    var undo = AdoptionUndo.Decode(reader.GetString(4));
                    if (undo is null || !StashArchive.IsPlainFileName(undo.FinishedFile) || !StashArchive.IsPlainFileName(undo.OriginalFile))
                    {
                        return unreadable;
                    }

                    ownedRoot.Add(undo.FinishedFile);
                    (undo.InOriginals ? ownedOriginals : ownedRoot).Add(undo.OriginalFile);
                }
            }

            return new OwnershipRead(new OwnedSets(ownedRoot, ownedOriginals), null, null);
        }
        catch (SqliteException e) when (e.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase)
        {
            return corrupt;
        }
        catch (SqliteException e) when (e.SqliteErrorCode == SqliteError || e.SqliteExtendedErrorCode == SqliteReadOnlyRollback)
        {
            return unreadable;
        }
        catch (Exception e) when (e is JsonException or InvalidCastException or InvalidOperationException)
        {
            return unreadable;
        }
    }

    private static bool IsReparsePoint(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
}
