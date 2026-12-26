using ImageStash.Files;
using ImageStash.Media;

namespace ImageStash.Store;

/// <summary>
/// Coordinates <c>Save a copy…</c> when its destination resolves to an item's watched <c>Open with…</c> copy
/// (G9, G27, G28, G35): stages the source picture to a sibling temporary file beside the target, records crash-safe
/// self-write intent (<see cref="OpenWithSelfWriteRecord"/>) under the item's exclusive
/// <see cref="RunningAdoptions.AcquireAsync"/> gate, atomically replaces the target via <c>File.Move</c>, and updates
/// the session's recorded SHA-256 while clearing <see cref="OpenWithRecord.Awaiting"/> so ImageStash's own write is
/// never adopted as an outside edit live or across a restart, a failed copy suppresses nothing, and any subsequent
/// outside rewrite still adopts.
/// </summary>
internal static class OpenWithSelfWrite
{
    private const string Action = "Save a copy";
    private const string TempPrefix = ".imagestash-save-";

    /// <summary>
    /// Copies <paramref name="current"/>'s finished picture to <paramref name="chosen"/> (overwriting only when
    /// <paramref name="confirmed"/>). If <paramref name="chosen"/> matches no watched <c>Open with…</c> session copy,
    /// performs a plain <c>File.Copy</c>; otherwise runs the crash-safe two-phase coordinated replacement.
    /// </summary>
    public static Task<Outcome> Copy(
        StoreThread thread, StoreContext store, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry) =>
        CopyAttempt(thread, store, current, chosen, confirmed, heldFileRetry, attempt: 0);

    private static async Task<Outcome> CopyAttempt(
        StoreThread thread, StoreContext store, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry, int attempt)
    {
        if (!confirmed && File.Exists(chosen))
        {
            return await Task.Run(() => HeldFileRetry.Run(Action, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: false)));
        }

        var matched = await FindMatchingSession(thread, store, chosen);
        if (!matched.Succeeded)
        {
            return matched.Failure;
        }

        if (matched.Value is not { } target)
        {
            return await Task.Run(() => HeldFileRetry.Run(Action, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: confirmed)));
        }

        var root = store.OpenWithRoot!;
        // Hold the target item's exclusive Open with… gate so concurrent Classify / Adopt / BeginOpenWith / self-writes
        // serialize cleanly against the staged replace and its SQLite reconciliation (G27, G28).
        using var gate = await store.RunningAdoptions.AcquireAsync(target.ItemId);

        // Re-confirm the match under the gate: a concurrent refresh or delete may have moved or ended the session.
        var rechecked = await FindMatchingSession(thread, store, chosen);
        if (!rechecked.Succeeded)
        {
            return rechecked.Failure;
        }

        if (rechecked.Value is not { } active)
        {
            return await Task.Run(() => HeldFileRetry.Run(Action, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: confirmed)));
        }

        // If another item now owns the matching path, coordinate under its exclusive gate instead.
        if (active.ItemId != target.ItemId && attempt < 3)
        {
            gate.Dispose();
            return await CopyAttempt(thread, store, current, chosen, confirmed, heldFileRetry, attempt + 1);
        }

        if (!confirmed && File.Exists(chosen))
        {
            return await Task.Run(() => HeldFileRetry.Run(Action, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: false)));
        }

        var sessionFolder = Path.Combine(root, active.Session.Folder);
        var tempFile = TempPrefix + Guid.NewGuid().ToString("N") + ".tmp";
        var tempPath = Path.Combine(sessionFolder, tempFile);

        // Stage the full source bytes beside the watched copy with held-file retry on opening/reading the source (G35),
        // computing the exact SHA-256 of the staged file so File.Move cannot leave a partial decodable prefix (G28).
        var staged = await Task.Run(() => StageSource(current.FilePath, tempPath, heldFileRetry));
        if (!staged.Succeeded)
        {
            DiscardTemp(tempPath);
            return staged.Failure;
        }

        var plannedSha256 = staged.Value!;
        var selfWrite = new OpenWithSelfWriteRecord(plannedSha256, tempFile);

        // Phase 1: durably record SelfWrite intent BEFORE moving tempPath onto chosen.
        // While tempPath exists on disk, startup knows File.Move did not land; once tempPath is gone, startup knows
        // File.Move landed and reconciles plannedSha256 as Unchanged rather than adopting it (G27, G28).
        var prepared = await thread.RunOrClosed(
            () => RecordSelfWriteIntent(store, active.ItemId, active.Session, selfWrite),
            () => Failure.Refusal(Action, Path.GetFileName(chosen), StoreThread.ClosedReason));
        if (!prepared.Succeeded)
        {
            DiscardTemp(tempPath);
            return prepared.Failure;
        }

        if (prepared.Value is not { } recordedWithIntent)
        {
            DiscardTemp(tempPath);
            if (attempt < 3)
            {
                // Session folder/file changed before Phase 1 committed: re-evaluate coordination.
                gate.Dispose();
                return await CopyAttempt(thread, store, current, chosen, confirmed, heldFileRetry, attempt + 1);
            }

            return await Task.Run(() => HeldFileRetry.Run(Action, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: confirmed)));
        }

        // Atomic rename of the fully staged file onto the resolved watched copy target (following a file symlink
        // whether at chosen or at the watched copy so both spellings reflect the new bytes, G9, G27).
        var targetPath = ResolvePath(active.Session.CopyPath(root));
        var moved = await Task.Run(() => HeldFileRetry.Run(
            Action,
            chosen,
            heldFileRetry,
            () => File.Move(tempPath, targetPath, overwrite: confirmed),
            replaced: confirmed ? targetPath : null));

        if (!moved.Succeeded)
        {
            // Phase 2 (failed move): clear SelfWrite BEFORE deleting tempPath so a crash or refused SQLite update
            // keeps tempPath on disk, proving to startup/Classify that File.Move never landed (G27, G28).
            var tempCleanup = new OpenWithCleanup(active.Session.Folder, tempFile);
            var cleared = await thread.RunOrClosed(
                () => ClearSelfWriteIntent(store, active.ItemId, recordedWithIntent, tempCleanup),
                () => Failure.Refusal(Action, Path.GetFileName(chosen), StoreThread.ClosedReason));
            if (cleared.Succeeded)
            {
                DiscardTemp(tempPath);
                if (!File.Exists(tempPath))
                {
                    _ = await thread.RunOrClosed(
                        () => RemovePendingDelete(store, active.ItemId, tempCleanup),
                        () => Outcome.Done);
                }
            }

            return moved.Failure;
        }

        // Phase 2 (succeeded move): record the new hash, clear Awaiting and SelfWrite before releasing the gate.
        // If this transaction is refused, SelfWrite remains durably on disk with tempPath absent so the next
        // Classify or startup reconciles it cleanly without adopting B into A.
        _ = await thread.RunOrClosed(
            () => CompleteSelfWrite(store, active.ItemId, recordedWithIntent, plannedSha256),
            () => Outcome.Done);

        return Outcome.Done;
    }

    /// <summary>
    /// Resolves <paramref name="path"/> to its canonical full path with any directory or file symlinks/junctions
    /// followed; an unreadable link stays as spelled. Shared with <c>ItemMenu</c> so path containment and watched-copy
    /// matching follow one rule.
    /// </summary>
    public static string ResolvePath(string path)
    {
        var full = Path.GetFullPath(path);
        var resolved = Path.GetPathRoot(full)!;
        foreach (var part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            try
            {
                FileSystemInfo entry = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
                if (entry.LinkTarget is not null && entry.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    resolved = target.FullName;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return resolved;
    }

    private static Task<Outcome<MatchedSession?>> FindMatchingSession(StoreThread thread, StoreContext store, string chosen)
    {
        if (store.OpenWithRoot is not { } root)
        {
            return Task.FromResult(Outcome<MatchedSession?>.Of(null));
        }

        var resolvedChosen = ResolvePath(chosen);
        return thread.ReadOrClosed(
            () => FindMatchingSessionOnStoreThread(store, root, resolvedChosen),
            () => Failure.Refusal(Action, Path.GetFileName(chosen), StoreThread.ClosedReason));
    }

    private static Outcome<MatchedSession?> FindMatchingSessionOnStoreThread(StoreContext store, string root, string resolvedChosen)
    {
        // Include undoably-deleted rows (deleted = 1) whose Open with… session still stands until FinishDelete (State: Open with…).
        var read = store.Read(Action, () => store.Query(
            "SELECT id, open_with_session FROM items WHERE open_with_session IS NOT NULL ORDER BY id",
            r => (Id: r.GetInt64(0), Session: OpenWithRecord.Decode(r.GetString(1)))));
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        foreach (var (id, session) in read.Value!)
        {
            var resolvedCopy = ResolvePath(session.CopyPath(root));
            if (MoveFolders.Same(resolvedChosen, resolvedCopy))
            {
                return Outcome<MatchedSession?>.Of(new MatchedSession(id, session));
            }
        }

        return Outcome<MatchedSession?>.Of(null);
    }

    private static Outcome<string> StageSource(string sourcePath, string tempPath, TimeSpan heldFileRetry) =>
        HeldFileRetry.Run(Action, sourcePath, heldFileRetry, () =>
        {
            using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var target = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            source.CopyTo(target);
            target.Flush();
            target.Position = 0;
            return Convert.ToHexString(MediaDecoder.Sha256Of(target));
        });

    private static Outcome<OpenWithRecord?> RecordSelfWriteIntent(StoreContext store, long itemId, OpenWithRecord expected, OpenWithSelfWriteRecord selfWrite)
    {
        var read = store.Read(Action, () => store.Query(
            "SELECT open_with_session FROM items WHERE id = $id",
            r => r.IsDBNull(0) ? null : OpenWithRecord.Decode(r.GetString(0)),
            ("$id", itemId)).SingleOrDefault());
        if (!read.Succeeded)
        {
            return read.Failure;
        }

        if (read.Value is not { } current || current.Folder != expected.Folder || current.File != expected.File)
        {
            return Outcome<OpenWithRecord?>.Of(null);
        }

        // Reconcile any prior unreconciled SelfWrite (from an earlier refused Phase 2 SQLite update) before installing
        // the new intent, so a crash before the new File.Move never loses track of the earlier landed write (G27, G28).
        if (current.SelfWrite is { } prior)
        {
            var priorTemp = Path.Combine(store.OpenWithRoot!, current.Folder, prior.TempFile);
            current = File.Exists(priorTemp)
                ? current.WithPendingDelete(new OpenWithCleanup(current.Folder, prior.TempFile)) with { SelfWrite = null }
                : current with { Sha256 = prior.Sha256, Awaiting = false, SelfWrite = null };
        }

        var updated = current with { SelfWrite = selfWrite };
        var changed = store.Change(Action, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", updated.Encode()), ("$id", itemId)));
        if (!changed.Succeeded)
        {
            return changed.Failure;
        }

        store.OpenWithRevision++;
        return Outcome<OpenWithRecord?>.Of(updated);
    }

    private static Outcome CompleteSelfWrite(StoreContext store, long itemId, OpenWithRecord expected, string writtenSha256)
    {
        var read = store.Read(Action, () => store.Query(
            "SELECT open_with_session FROM items WHERE id = $id",
            r => r.IsDBNull(0) ? null : OpenWithRecord.Decode(r.GetString(0)),
            ("$id", itemId)).SingleOrDefault());
        if (!read.Succeeded || read.Value is not { } current || current.Folder != expected.Folder || current.File != expected.File)
        {
            return Outcome.Done;
        }

        var updated = current with { Sha256 = writtenSha256, Awaiting = false, SelfWrite = null };
        var changed = store.Change(Action, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", updated.Encode()), ("$id", itemId)));
        if (changed.Succeeded)
        {
            store.OpenWithRevision++;
        }

        return changed;
    }

    private static Outcome ClearSelfWriteIntent(StoreContext store, long itemId, OpenWithRecord expected, OpenWithCleanup tempCleanup)
    {
        var read = store.Read(Action, () => store.Query(
            "SELECT open_with_session FROM items WHERE id = $id",
            r => r.IsDBNull(0) ? null : OpenWithRecord.Decode(r.GetString(0)),
            ("$id", itemId)).SingleOrDefault());
        if (!read.Succeeded || read.Value is not { } current || current.SelfWrite != expected.SelfWrite)
        {
            return read.Succeeded ? Outcome.Done : read.Failure;
        }

        var updated = current.WithPendingDelete(tempCleanup) with { SelfWrite = null };
        var changed = store.Change(Action, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", updated.Encode()), ("$id", itemId)));
        if (changed.Succeeded)
        {
            store.OpenWithRevision++;
        }

        return changed;
    }

    private static Outcome RemovePendingDelete(StoreContext store, long itemId, OpenWithCleanup tempCleanup)
    {
        var read = store.Read(Action, () => store.Query(
            "SELECT open_with_session FROM items WHERE id = $id",
            r => r.IsDBNull(0) ? null : OpenWithRecord.Decode(r.GetString(0)),
            ("$id", itemId)).SingleOrDefault());
        if (!read.Succeeded || read.Value is not { } current)
        {
            return Outcome.Done;
        }

        var updated = current.WithoutPendingDelete(tempCleanup);
        if (updated == current)
        {
            return Outcome.Done;
        }

        var changed = store.Change(Action, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", updated.Encode()), ("$id", itemId)));
        if (changed.Succeeded)
        {
            store.OpenWithRevision++;
        }

        return changed;
    }

    /// <summary>
    /// Reconciles an active <see cref="OpenWithRecord.SelfWrite"/> during classification or adoption: if the staging
    /// file still exists on disk, <c>File.Move</c> never replaced the watched copy (so it is recorded as an abandoned
    /// temp file to clear after SQLite commits); if the staging file is gone and the copy's bytes match the planned
    /// SHA-256, reconciles the session as <see cref="OpenWithCopy.Unchanged"/> in SQLite and returns it; if the staging
    /// file is gone and the copy's bytes differ from the planned SHA-256, returns an updated effective session carrying
    /// the landed self-write's hash so even an outside rewrite restoring pre-save bytes is adopted (G27, G28).
    /// </summary>
    public static (Outcome<OpenWithRecord?> ReconciledUnchanged, OpenWithRecord EffectiveSession, OpenWithCleanup? AbandonedTemp) ReconcileAtClassify(
        StoreContext store, long id, OpenWithRecord session, string sha256, string classifyAction)
    {
        if (session.SelfWrite is not { } selfWrite)
        {
            return (Outcome<OpenWithRecord?>.Of(null), session, null);
        }

        var tempPath = Path.Combine(store.OpenWithRoot!, session.Folder, selfWrite.TempFile);
        if (File.Exists(tempPath))
        {
            return (Outcome<OpenWithRecord?>.Of(null), session, new OpenWithCleanup(session.Folder, selfWrite.TempFile));
        }

        var landed = session with { Sha256 = selfWrite.Sha256, Awaiting = false, SelfWrite = null };
        if (sha256 != selfWrite.Sha256)
        {
            return (Outcome<OpenWithRecord?>.Of(null), landed, null);
        }

        var saved = store.Change(classifyAction, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", landed.Encode()), ("$id", id)));
        if (saved.Succeeded)
        {
            store.OpenWithRevision++;
            return (Outcome<OpenWithRecord?>.Of(landed), landed, null);
        }

        return (saved.Failure, session, null);
    }

    /// <summary>Deletes an abandoned self-write staging file after SQLite cleared <see cref="OpenWithRecord.SelfWrite"/>.</summary>
    public static OpenWithRecord DeleteAbandonedTemp(StoreContext store, long id, OpenWithRecord current, OpenWithCleanup? temp, string action)
    {
        if (temp is null || !OpenWithRoot.DeleteCopy(store, store.OpenWithRoot!, temp.Folder, temp.File, action).Succeeded)
        {
            return current;
        }

        var trimmed = current.WithoutPendingDelete(temp);
        var saved = store.Change(action, () =>
            store.Execute("UPDATE items SET open_with_session = $session WHERE id = $id", ("$session", trimmed.Encode()), ("$id", id)));
        if (saved.Succeeded)
        {
            store.OpenWithRevision++;
            return trimmed;
        }

        return current;
    }

    private static void DiscardTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record MatchedSession(long ItemId, OpenWithRecord Session);
}
