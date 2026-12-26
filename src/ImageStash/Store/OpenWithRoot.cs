using System.Text.Json;
using ImageStash.Files;
using Microsoft.Data.Sqlite;

namespace ImageStash.Store;

/// <summary>
/// The folder Store keeps the Open with… copies in, outside the stash folder so nothing but ImageStash writes inside the
/// stash (Composition: Store, E2): one folder per session, and a marker file recreated at every open, so the folder is
/// never empty and no Move can choose it (G30). Nothing in it is needed to open a stash (R8): a missing root is made
/// again, and only known copies and empty directories are ever deleted so sibling project files or backup archives saved
/// beside a copy survive repeat Open with…, restart, and Import stash… replacement (G27, G29, G36).
/// </summary>
internal static class OpenWithRoot
{
    private const string FolderName = "open-with";

    public const string MarkerName = "README.txt";

    private const string MarkerText =
        "ImageStash keeps here the copies of pictures it opens in other programs with Open with…, one folder for each. "
        + "It makes this file again at every start, so this folder is never empty and is never taken for a stash folder.\r\n";

    public const string PrepareAction = "Prepare the Open with… folder";

    private const string SweepAction = "Clear the Open with… folder";

    /// <summary>The root under the folder that holds the settings file (F6).</summary>
    public static string Under(string settingsFolder) => Path.Combine(settingsFolder, FolderName);

    /// <summary>Creates the root and its marker where they are missing; a failure names the root and why.</summary>
    public static Outcome Prepare(string root)
    {
        try
        {
            if (File.Exists(root))
            {
                return new Failure(PrepareAction, root, "a file is where the folder should be");
            }

            Directory.CreateDirectory(root);
            var marker = Path.Combine(root, MarkerName);
            if (!File.Exists(marker))
            {
                File.WriteAllText(marker, MarkerText);
            }

            return Outcome.Done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new Failure(PrepareAction, root, HeldFileRetry.ReasonFor(e));
        }
    }

    /// <summary>A new folder inside the root for one session, under a name never used before, which it answers.</summary>
    public static Outcome<string> MakeSessionFolder(string root, string action, string subject)
    {
        var folder = Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
            return Outcome<string>.Of(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Failure(action, subject, HeldFileRetry.ReasonFor(e));
        }
    }

    /// <summary>
    /// Deletes the copy of a session that has ended, then its folder when nothing else is in it (State: Open with…), each
    /// retried while held (<see cref="StoreContext.RetryHeldFile{T}"/>); a copy or folder already gone is nothing.
    /// </summary>
    public static Outcome DeleteCopy(StoreContext store, string root, string folder, string file, string action) =>
        DeleteCopy((act, path, step) => store.RetryHeldFile(act, path, step), root, folder, file, action);

    /// <summary>
    /// Deletes only the known file <paramref name="file"/> inside <paramref name="folder"/> and then deletes
    /// <paramref name="folder"/> non-recursively only when empty, using <paramref name="fileStep"/> for retries.
    /// Never follows a directory reparse point (junction or symlink) into another location, and preserves any sibling
    /// file present or created in the same instant (G27, G29, G36).
    /// </summary>
    public static Outcome DeleteCopy(MoveFolders.FileStep fileStep, string root, string folder, string file, string action)
    {
        var session = Path.Combine(root, folder);
        if (IsReparsePointDirectory(root) || IsReparsePointDirectory(session))
        {
            return Outcome.Done;
        }

        var copy = Path.Combine(session, file);
        var deleted = fileStep(action, copy, () =>
        {
            if (IsReparsePointDirectory(root) || IsReparsePointDirectory(session))
            {
                return;
            }

            if (File.Exists(copy))
            {
                File.Delete(copy);
            }
        });
        if (!deleted.Succeeded)
        {
            return deleted;
        }

        return DeleteEmptyFolder(fileStep, root, folder, action);
    }

    private static bool IsReparsePointDirectory(string path)
    {
        try
        {
            return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static Outcome DeleteEmptyFolder(MoveFolders.FileStep fileStep, string root, string folder, string action)
    {
        var session = Path.Combine(root, folder);
        return fileStep(action, session, () =>
        {
            if (!Directory.Exists(session) || IsReparsePointDirectory(session) || HasEntries(root, folder))
            {
                return;
            }

            try
            {
                Directory.Delete(session, recursive: false);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException) when (HasEntries(root, folder))
            {
            }
        });
    }

    /// <summary>
    /// Whether the session folder still exists and holds any file or subfolder (such as an external editor's
    /// in-progress <c>.tmp</c> or <c>.bak</c> file); an unreadable folder counts as non-empty so it is never destroyed.
    /// </summary>
    public static bool HasEntries(string root, string folder)
    {
        var session = Path.Combine(root, folder);
        if (!Directory.Exists(session))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(session).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Deletes an empty session folder non-recursively so a sibling created in the same instant is never destroyed.
    /// Returns true once the folder is absent; false if it still has entries or could not be removed.
    /// </summary>
    public static bool TryDeleteIfEmpty(string root, string folder)
    {
        var session = Path.Combine(root, folder);
        if (!Directory.Exists(session))
        {
            return true;
        }

        try
        {
            Directory.Delete(session, recursive: false);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes only the known copy <paramref name="file"/> inside <paramref name="folder"/> in one attempt, then removes
    /// <paramref name="folder"/> non-recursively only when empty; never deletes sibling files.
    /// </summary>
    public static Outcome DeleteKnownCopy(StoreContext store, string root, string folder, string file) =>
        DeleteCopy((act, path, step) => store.TryHeldFileOnce(act, path, step), root, folder, file, SweepAction);

    /// <summary>
    /// At start, removes only empty folders directly under the root that no row's session names, preserving the marker,
    /// any root files, and any unrecorded non-empty folder whose contents may hold sibling project files or backups
    /// (G27, G29, G36, R8).
    /// </summary>
    public static IReadOnlyList<Failure> Sweep(StoreContext store, string root, IReadOnlyCollection<string> recorded)
    {
        var kept = new HashSet<string>(recorded, StringComparer.OrdinalIgnoreCase);
        var named = new List<Failure>();
        try
        {
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (kept.Contains(folder.Name) || IsReparsePointDirectory(folder.FullName) || HasEntries(root, folder.Name))
                {
                    continue;
                }

                var deleted = DeleteEmptyFolder((act, path, step) => store.RetryHeldFile(act, path, step), root, folder.Name, SweepAction);
                if (!deleted.Succeeded)
                {
                    named.Add(deleted.Failure);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            named.Add(new Failure(SweepAction, root, HeldFileRetry.ReasonFor(e)));
        }

        return named;
    }

    /// <summary>
    /// Deletes a session record's known copy, any pending replaced copies, and any interrupted self-write staging file,
    /// removing each session folder only when empty so sibling files and backup archives survive (G27, G29, G36).
    /// </summary>
    public static Outcome EndRecord(MoveFolders.FileStep fileStep, string root, OpenWithRecord record, string subject, string action)
    {
        if (record.SelfWrite is { TempFile: { } temp })
        {
            var tempDeleted = DeleteCopy(fileStep, root, record.Folder, temp, action);
            if (!tempDeleted.Succeeded)
            {
                return tempDeleted.Failure with { Subject = subject };
            }
        }

        if (record.PendingDeletes is { Count: > 0 } pending)
        {
            foreach (var old in pending)
            {
                var oldDeleted = DeleteCopy(fileStep, root, old.Folder, old.File, action);
                if (!oldDeleted.Succeeded)
                {
                    return oldDeleted.Failure with { Subject = subject };
                }
            }
        }

        var deleted = DeleteCopy(fileStep, root, record.Folder, record.File, action);
        return deleted.Succeeded ? Outcome.Done : deleted.Failure with { Subject = subject };
    }

    /// <summary>
    /// Ends every recorded Open with… session of a stash folder being replaced by <see cref="StashImport"/> (G36, G29):
    /// reads the replaced store before it is recycled, deleting only each session's known copies and empty
    /// folders so sibling files and backup archives saved beside a copy survive byte-for-byte.
    /// </summary>
    public static Outcome EndAllInReplacedStore(string replacedFolder, string? openWithRoot, MoveFolders.FileStep fileStep, TimeSpan heldFileRetry, string action, CancellationToken cancel = default)
    {
        if (openWithRoot is null)
        {
            return Outcome.Done;
        }

        var dbPath = Path.Combine(replacedFolder, StashFolder.StoreFileName);
        if (!File.Exists(dbPath))
        {
            return Outcome.Done;
        }

        var read = HeldFileRetry.OpenStore(action, dbPath, heldFileRetry, () => ReadSessionRecords(dbPath));
        if (!read.Succeeded)
        {
            return read.Failure with { Subject = StashFolder.StoreFileName };
        }

        if (!read.Value!.Succeeded)
        {
            return read.Value.Failure;
        }

        foreach (var record in read.Value.Value!)
        {
            if (cancel.IsCancellationRequested)
            {
                return Failure.Refusal(action, record.File, HeldFileRetry.CancelledReason);
            }

            var ended = EndRecord(fileStep, openWithRoot, record, record.File, action);
            if (!ended.Succeeded)
            {
                return ended;
            }
        }

        return Outcome.Done;
    }

    private static Outcome<List<OpenWithRecord>> ReadSessionRecords(string dbPath)
    {
        try
        {
            return ReadSessionRecordsWithMode(dbPath, SqliteOpenMode.ReadOnly);
        }
        catch (SqliteException e) when (e.SqliteExtendedErrorCode == 776)
        {
            // Hot journal on a replaced store after a crash: open ReadWrite so SQLite rolls it back before reading.
            return ReadSessionRecordsWithMode(dbPath, SqliteOpenMode.ReadWrite);
        }
        catch (JsonException e)
        {
            return new Failure("Discard the Open with… copy", StashFolder.StoreFileName, HeldFileRetry.ReasonFor(e));
        }
    }

    private static Outcome<List<OpenWithRecord>> ReadSessionRecordsWithMode(string dbPath, SqliteOpenMode mode)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = mode,
                Pooling = false,
                DefaultTimeout = 1,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT open_with_session FROM items WHERE open_with_session IS NOT NULL ORDER BY id";
            List<OpenWithRecord> records = [];
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                records.Add(OpenWithRecord.Decode(reader.GetString(0)));
            }

            return Outcome<List<OpenWithRecord>>.Of(records);
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 1)
        {
            // Earlier store schema without open_with_session column has no Open with… sessions to end.
            return Outcome<List<OpenWithRecord>>.Of([]);
        }
    }

    /// <summary>
    /// At startup, cleans any known replaced copies recorded in <see cref="OpenWithRecord.PendingDeletes"/> and any
    /// staged <see cref="OpenWithSelfWriteRecord.TempFile"/> whose <c>File.Move</c> never landed (clearing
    /// <see cref="OpenWithRecord.SelfWrite"/> when its temp file still existed so nothing suppresses an outside rewrite).
    /// </summary>
    public static OpenWithRecord CleanPendingAtStart(StoreContext store, string root, long id, OpenWithRecord session, string action, List<Failure> named)
    {
        var current = session;
        if (current.SelfWrite is { } selfWrite)
        {
            var tempPath = Path.Combine(root, current.Folder, selfWrite.TempFile);
            if (File.Exists(tempPath))
            {
                // The staging file still exists on disk, proving File.Move never replaced the watched copy (G28).
                // Clear SelfWrite and move the staging file into PendingDeletes BEFORE deleting tempPath so a refused
                // SQLite write or kill never leaves SelfWrite active with tempPath missing.
                var demoted = current.WithPendingDelete(new OpenWithCleanup(current.Folder, selfWrite.TempFile)) with { SelfWrite = null };
                var cleared = store.Change(StoreOpen.Action, () =>
                    store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", demoted.Encode()), ("$id", id)));
                if (!cleared.Succeeded)
                {
                    named.Add(cleared.Failure);
                    return current;
                }

                store.OpenWithRevision++;
                current = demoted;
            }
        }

        if (current.PendingDeletes is not { Count: > 0 } pending)
        {
            return current;
        }

        var remaining = new List<OpenWithCleanup>();
        foreach (var old in pending)
        {
            var deleted = DeleteCopy(store, root, old.Folder, old.File, action);
            if (!deleted.Succeeded)
            {
                named.Add(deleted.Failure);
                remaining.Add(old);
            }
        }

        var updated = current with { PendingDeletes = remaining.Count == 0 ? null : remaining };
        if (updated != current)
        {
            var saved = store.Change(StoreOpen.Action, () =>
                store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", updated.Encode()), ("$id", id)));
            if (!saved.Succeeded)
            {
                named.Add(saved.Failure);
                return current;
            }

            store.OpenWithRevision++;
            current = updated;
        }

        return current;
    }
}
