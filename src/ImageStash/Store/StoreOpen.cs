using ImageStash.Files;
using ImageStash.Seams;
using Microsoft.Data.Sqlite;

namespace ImageStash.Store;

/// <summary>
/// Opening the stash at start (State: The store, Every change): create the folders, read the version through a
/// connection that cannot write and refuse a newer store, open the one connection and read the version again before
/// anything that could write, set and verify the DELETE journal, read an older store's recorded sizes again and bring it
/// up, finish or undo every pending step, classify the Open with… copies, then clear <c>.work\</c> of what no row refers
/// to, in that order.
/// </summary>
internal static class StoreOpen
{
    public const string Action = "Open the stash";

    private const int SqliteReadOnlyRollback = 776;

    private static readonly Failure Newer = new(Action, StashFolder.StoreFileName, "it was written by a newer ImageStash, which this one cannot read");

    private static readonly Failure DamagedVersion = new(Action, StashFolder.StoreFileName, "its store version is not valid");

    /// <summary>
    /// The opened store with the failures named while resolving its pending steps; or the failure that kept it closed,
    /// with nothing written.
    /// </summary>
    public static Outcome<(StoreContext Store, IReadOnlyList<Failure> Named)> Open(
        StashFolder folder, IRecycleBin recycleBin, TimeSpan retryDuration, TimeProvider clock, FinishedPictureRenderer renderer, string? openWithRoot, PictureReader reader, StoreThread thread)
    {
        var created = folder.Create();
        if (!created.Succeeded)
        {
            return created.Failure;
        }

        // Read through a connection that cannot write, so refusing a newer store leaves it as it was; closing a writable
        // one would checkpoint a WAL store into it (probed).
        var version = VersionBeforeOpening(folder, retryDuration);
        if (!version.Succeeded)
        {
            return version.Failure;
        }

        if (version.Value > StoreSchema.CurrentVersion)
        {
            return Newer;
        }

        if (version.Value < 0)
        {
            return DamagedVersion;
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = folder.StoreFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // One connection for the store's life, closed when the store is (Approach); a pooled one would keep the file
            // open after the store closes.
            Pooling = false,
            // The library waits out a busy store itself for this many whole seconds (0 waits forever); the shortest wait
            // leaves the held-file duration to HeldFileRetry, which retries the whole transaction.
            DefaultTimeout = 1,
        }.ToString());
        Outcome<(StoreContext, IReadOnlyList<Failure>)> opened;
        try
        {
            opened = OpenConnected(new StoreContext(connection, folder, recycleBin, retryDuration, clock, renderer, openWithRoot, reader, thread));
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        if (!opened.Succeeded)
        {
            connection.Dispose();
        }

        return opened;
    }

    /// <summary>
    /// The store's version read without writing: 0 for a store not created yet, null when a hot journal must be rolled
    /// back before it can be read, which only a writable connection does.
    /// </summary>
    private static Outcome<long?> VersionBeforeOpening(StashFolder folder, TimeSpan retryDuration)
    {
        if (!File.Exists(folder.StoreFile))
        {
            return Outcome<long?>.Of(0);
        }

        return HeldFileRetry.OpenStore(Action, folder.StoreFile, retryDuration, () =>
        {
            using var reader = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = folder.StoreFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 1,
            }.ToString());
            reader.Open();
            using var command = reader.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            try
            {
                return (long?)command.ExecuteScalar();
            }
            catch (SqliteException e) when (e.SqliteExtendedErrorCode == SqliteReadOnlyRollback)
            {
                return null;
            }
        });
    }

    /// <summary>
    /// The store file of a stash extracted into <paramref name="staging"/> by an import (State: Import stash…), opened as
    /// <see cref="Open"/> opens one up to and including the migration, on <paramref name="live"/>'s thread with its retry,
    /// none of its pending steps resolved and nothing created: its version read first through a connection that cannot
    /// write and a newer one refused, the journal set and read back, an older one brought up to this build's in one
    /// transaction (G31); then <paramref name="read"/> gets the version before opening and answers in one transaction,
    /// so a store without the stash's tables or columns is refused with <paramref name="notAStore"/>. Failures name
    /// <see cref="Action"/> and the store file; a file whose recorded size could not be read again refuses the store by
    /// that file's name and reason, since nothing would read it again once the import commits the version (G35, G36).
    /// </summary>
    public static Outcome<T> OpenStaged<T>(StoreContext live, StashFolder staging, string notAStore, Func<StoreContext, long?, T> read)
    {
        if (!File.Exists(staging.StoreFile))
        {
            return Failure.Refusal(Action, StashFolder.StoreFileName, notAStore);
        }

        var version = VersionBeforeOpening(staging, live.RetryDuration);
        if (!version.Succeeded)
        {
            return version.Failure;
        }

        if (version.Value > StoreSchema.CurrentVersion)
        {
            // An import refuses an export a newer build wrote (G36); opening the stash itself fails on one.
            return Newer with { Refused = true };
        }

        // Every build's open leaves its store at version 1 or above; at 0 (an empty file) the migration would make an empty stash of it.
        if (version.Value < 1)
        {
            return Failure.Refusal(Action, StashFolder.StoreFileName, notAStore);
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = staging.StoreFile,
            // The file is there; a connection that may create one would stand up an empty store if it went meanwhile.
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());
        // The live store's thread, retry and seams, over the staged file: nothing else of it is touched here.
        var staged = live with { Connection = connection, Folder = staging };
        var migrated = ConnectAndMigrate(staged, staged: true, notAStore: notAStore);
        if (!migrated.Succeeded)
        {
            return migrated.Failure;
        }

        if (migrated.Value.Named.FirstOrDefault() is { } unread)
        {
            return new Failure(Action, StashFolder.StoreFileName, $"{unread.Subject} in it could not be read again: {unread.Reason}");
        }

        var answered = staged.Change(Action, () =>
        {
            try
            {
                return (Answered: true, Value: read(staged, migrated.Value.OriginalVersion));
            }
            catch (SqliteException e) when (e.SqliteErrorCode == SqliteError)
            {
                // No such table or column: a SQLite file, but not a stash's store.
                return (Answered: false, Value: default(T)!);
            }
        });
        return !answered.Succeeded ? answered.Failure
            : answered.Value.Answered ? Outcome<T>.Of(answered.Value.Value) : Failure.Refusal(Action, StashFolder.StoreFileName, notAStore);
    }

    private const int SqliteError = 1;

    private static Outcome<(StoreContext, IReadOnlyList<Failure>)> OpenConnected(StoreContext store)
    {
        var migrated = ConnectAndMigrate(store);
        if (!migrated.Succeeded)
        {
            return migrated.Failure;
        }

        var named = PendingStepRecovery.Resolve(store);
        if (!named.Succeeded)
        {
            return named.Failure;
        }

        // Any row that owed a check while pending steps or deletion marks were in flight (such as a rolled-back
        // Revert or adoption) is now settled on disk: check and clear size_check_owed before anything reads the stash.
        var postResolve = RetrySettledAfterResolve(store, migrated.Value.FailedPaths);
        if (!postResolve.Succeeded)
        {
            return postResolve.Failure;
        }

        // After Resolve, which finishes or undoes an adoption, and before the sessions are classified, so a record
        // expires at the next start whatever adoption made it (State: Open with…).
        var expired = AdoptionUndo.ExpireAtStart(store);
        // After Resolve, which ends a marked row with its session, and before Clean, which clears what a take left.
        var classified = OpenWithCopies.AtStart(store);
        var cleaned = WorkFolder.Clean(store);
        if (!cleaned.Succeeded)
        {
            return cleaned.Failure;
        }

        IReadOnlyList<Failure> failures = [.. migrated.Value.Named, .. named.Value!, .. postResolve.Value!, .. expired, .. classified, .. cleaned.Value!];
        return Outcome<(StoreContext, IReadOnlyList<Failure>)>.Of((store, failures));
    }

    private static Outcome<IReadOnlyList<Failure>> RetrySettledAfterResolve(StoreContext store, IReadOnlySet<string> failedInMigration)
    {
        var retry = RecordedSizePass.Read(store, StoreSchema.CurrentVersion, skipPaths: failedInMigration, settledOnly: true);
        if (!retry.Succeeded)
        {
            return retry.Failure;
        }

        if (retry.Value!.Corrections.Count > 0)
        {
            var written = store.Change(Action, () => RecordedSizePass.Write(store, retry.Value.Corrections));
            if (!written.Succeeded)
            {
                return written.Failure;
            }
        }

        return Outcome<IReadOnlyList<Failure>>.Of(retry.Value.Named);
    }

    // The store's connection opened, its version read again, its journal set and verified, an older store's recorded sizes
    // read again and the store brought up (or owed rows retried at the current version): everything an open does before
    // the pending steps are resolved.
    private static Outcome<(IReadOnlyList<Failure> Named, long OriginalVersion, IReadOnlySet<string> FailedPaths)> ConnectAndMigrate(
        StoreContext store, bool staged = false, string? notAStore = null)
    {
        var connected = HeldFileRetry.OpenStore(Action, store.Folder.StoreFile, store.RetryDuration, () =>
        {
            store.Connection.Open();
            // SQLite's Windows VFS silently falls back to read-only when another program holds the file with
            // FileShare.Read (E3); close and signal SQLITE_READONLY so HeldFileRetry retries until writable.
            if (SQLitePCL.raw.sqlite3_db_readonly(store.Connection.Handle, "main") != 0)
            {
                store.Connection.Close();
                throw new SqliteException("The database opened read-only.", HeldFileRetry.SqliteReadOnly);
            }

            return true;
        });
        if (!connected.Succeeded)
        {
            return connected.Failure;
        }

        // Read again before any statement that could write, the journal pragma included: a hot journal is rolled back by
        // this connection's first read, and only then is the version known.
        var version = HeldFileRetry.RunTransaction(Action, store.Folder.StoreFile, store.RetryDuration, () => (long)store.Scalar("PRAGMA user_version")!);
        if (!version.Succeeded)
        {
            return version.Failure;
        }

        if (version.Value > StoreSchema.CurrentVersion)
        {
            return staged ? Newer with { Refused = true } : Newer;
        }

        if (staged && version.Value < 1)
        {
            return Failure.Refusal(Action, StashFolder.StoreFileName, notAStore!);
        }

        if (version.Value < 0)
        {
            return DamagedVersion;
        }

        // Set and read back at every open: a store another program left in WAL mode is switched back (S2).
        var journal = HeldFileRetry.RunTransaction(Action, store.Folder.StoreFile, store.RetryDuration, () =>
        {
            var mode = (string?)store.Scalar("PRAGMA journal_mode = DELETE");
            SavedLayerText.RegisterProjection(store.Connection);
            return mode;
        });
        if (!journal.Succeeded)
        {
            return journal.Failure;
        }

        if (!string.Equals(journal.Value, "delete", StringComparison.OrdinalIgnoreCase))
        {
            return new Failure(Action, StashFolder.StoreFileName, $"its journal mode stays {journal.Value} instead of delete");
        }

        if (version.Value >= StoreSchema.CurrentVersion)
        {
            if (staged)
            {
                // Validate column existence and integer 0/1 domain BEFORE RecordedSizePass can rewrite any row.
                var validOwed = HeldFileRetry.RunTransaction(Action, store.Folder.StoreFile, store.RetryDuration, () =>
                {
                    if (!store.Query("PRAGMA table_info('items')", r => r.GetString(1)).Contains("size_check_owed", StringComparer.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return (long)store.Scalar("SELECT COUNT(*) FROM items WHERE typeof(size_check_owed) <> 'integer' OR size_check_owed NOT IN (0, 1)")! == 0;
                });
                if (!validOwed.Succeeded)
                {
                    return validOwed.Failure;
                }

                if (!validOwed.Value)
                {
                    return Failure.Refusal(Action, StashFolder.StoreFileName, notAStore!);
                }
            }

            var retried = RecordedSizePass.Read(store, version.Value);
            if (!retried.Succeeded)
            {
                return retried.Failure;
            }

            if (retried.Value!.Corrections.Count > 0)
            {
                var written = store.Change(Action, () => RecordedSizePass.Write(store, retried.Value.Corrections));
                if (!written.Succeeded)
                {
                    return written.Failure;
                }
            }

            return Outcome<(IReadOnlyList<Failure>, long, IReadOnlySet<string>)>.Of((retried.Value.Named, version.Value, retried.Value.FailedPaths));
        }

        // Read between the version read and the migration, so no file is read inside its transaction (RecordedSizePass).
        var sizes = RecordedSizePass.Read(store, version.Value);
        if (!sizes.Succeeded)
        {
            return sizes.Failure;
        }

        var migrated = StoreSchema.Migrate(store, version.Value, sizes.Value!.Corrections);
        return migrated.Succeeded
            ? Outcome<(IReadOnlyList<Failure>, long, IReadOnlySet<string>)>.Of((sizes.Value.Named, version.Value, sizes.Value.FailedPaths))
            : migrated.Failure;
    }
}
