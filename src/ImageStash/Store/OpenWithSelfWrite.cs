using ImageStash.Files;

namespace ImageStash.Store;

/// <summary>
/// Coordinates <c>Save a copy…</c> (G9, G27, G28, G29, G35, R3): when the destination resolves to an item's watched
/// <c>Open with…</c> copy, stages the source picture to a sibling temporary file beside the target, records crash-safe
/// self-write intent (<see cref="OpenWithSelfWriteRecord"/>) under the item's exclusive
/// <see cref="RunningAdoptions.AcquireAsync"/> gate, atomically replaces the target via <c>File.Move</c>, and updates
/// the session's recorded SHA-256 while clearing <see cref="OpenWithRecord.Awaiting"/> so ImageStash's own write is
/// never adopted as an outside edit live or across a restart, a failed copy suppresses nothing, and any subsequent
/// outside rewrite still adopts; for all other destinations, delegates to <see cref="SaveACopyFile.CopyAtomically"/>
/// so an NTFS hard link outside the stash is atomically unlinked without mutating a stash original or watched copy in place.
/// </summary>
internal static class OpenWithSelfWrite
{
    private const string Action = SaveACopyFile.Action;
    private const string InsideStashReason = "it would be inside the stash folder, which holds only ImageStash's own files";

    /// <summary>
    /// Checks <paramref name="chosen"/> against the live stash and any pending Move folder (<see cref="TransferArchiveGuard"/>),
    /// then copies <paramref name="current"/>'s finished picture to <paramref name="chosen"/> (overwriting only when
    /// <paramref name="confirmed"/>). If <paramref name="chosen"/> matches a watched <c>Open with…</c> session copy,
    /// runs the crash-safe two-phase coordinated replacement; otherwise stages beside <paramref name="chosen"/> and
    /// atomically replaces it via <see cref="SaveACopyFile.CopyAtomically"/>.
    /// </summary>
    public static Task<Outcome> Copy(
        StoreThread thread, StoreContext store, SettingsKeeper? settings, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry) =>
        CopyAttempt(thread, store, settings, current, chosen, confirmed, heldFileRetry, attempt: 0);

    private static async Task<Outcome> CopyAttempt(
        StoreThread thread, StoreContext store, SettingsKeeper? settings, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry, int attempt)
    {
        if (attempt == 0)
        {
            var contained = await CheckDestination(thread, store, settings, chosen);
            if (!contained.Succeeded)
            {
                return contained;
            }
        }

        if (!confirmed && File.Exists(chosen))
        {
            return Failure.Refusal(Action, SaveACopyFile.SubjectOf(chosen), SaveACopyFile.ExistsReason);
        }

        var matched = await FindMatchingSession(thread, store, chosen);
        if (!matched.Succeeded)
        {
            return matched.Failure;
        }

        if (matched.Value is not { } target)
        {
            var recheck = await CheckDestination(thread, store, settings, chosen);
            if (!recheck.Succeeded)
            {
                return recheck;
            }

            return await Task.Run(() => SaveACopyFile.CopyAtomically(current.FilePath, chosen, confirmed, heldFileRetry));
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
            var recheck = await CheckDestination(thread, store, settings, chosen);
            if (!recheck.Succeeded)
            {
                return recheck;
            }

            return await Task.Run(() => SaveACopyFile.CopyAtomically(current.FilePath, chosen, confirmed, heldFileRetry));
        }

        // If another item now owns the matching path, coordinate under its exclusive gate instead.
        if (active.ItemId != target.ItemId && attempt < 3)
        {
            gate.Dispose();
            return await CopyAttempt(thread, store, settings, current, chosen, confirmed, heldFileRetry, attempt + 1);
        }

        if (!confirmed && File.Exists(chosen))
        {
            return Failure.Refusal(Action, SaveACopyFile.SubjectOf(chosen), SaveACopyFile.ExistsReason);
        }

        var sessionFolder = Path.Combine(root, active.Session.Folder);

        // Stage the full source bytes beside the watched copy with held-file retry on opening/reading the source (G35),
        // computing the exact SHA-256 of the staged file so File.Move cannot leave a partial decodable prefix (G28).
        var staged = await Task.Run(() => SaveACopyFile.StageSource(current.FilePath, sessionFolder, SaveACopyFile.SubjectOf(chosen), heldFileRetry, computeHash: true));
        if (!staged.Succeeded)
        {
            return staged.Failure;
        }

        var (tempFile, tempPath, plannedSha256) = (staged.Value!.TempFile, staged.Value.TempPath, staged.Value.Sha256!);
        var selfWrite = new OpenWithSelfWriteRecord(plannedSha256, tempFile);

        // Phase 1: durably record SelfWrite intent BEFORE moving tempPath onto chosen.
        // While tempPath exists on disk, startup knows File.Move did not land; once tempPath is gone, startup knows
        // File.Move landed and reconciles plannedSha256 as Unchanged rather than adopting it (G27, G28).
        var prepared = await thread.RunOrClosed(
            () => RecordSelfWriteIntent(store, active.ItemId, active.Session, selfWrite),
            () => Failure.Refusal(Action, SaveACopyFile.SubjectOf(chosen), StoreThread.ClosedReason));
        if (!prepared.Succeeded)
        {
            SaveACopyFile.DiscardTemp(tempPath, heldFileRetry);
            return prepared.Failure;
        }

        if (prepared.Value is not { } recordedWithIntent)
        {
            SaveACopyFile.DiscardTemp(tempPath, heldFileRetry);
            if (attempt < 3)
            {
                // Session folder/file changed before Phase 1 committed: re-evaluate coordination.
                gate.Dispose();
                return await CopyAttempt(thread, store, settings, current, chosen, confirmed, heldFileRetry, attempt + 1);
            }

            var recheck = await CheckDestination(thread, store, settings, chosen);
            if (!recheck.Succeeded)
            {
                return recheck;
            }

            return await Task.Run(() => SaveACopyFile.CopyAtomically(current.FilePath, chosen, confirmed, heldFileRetry));
        }

        // Atomic rename of the fully staged file onto the resolved watched copy target (following a file symlink
        // whether at chosen or at the watched copy so both spellings reflect the new bytes, G9, G27), rechecking
        // containment after resolving so a link replaced during staging never redirects into the stash or a Move folder.
        var targetPath = TransferArchiveGuard.ResolvePath(active.Session.CopyPath(root));
        var targetClear = await CheckDestination(thread, store, settings, targetPath);
        var moved = targetClear.Succeeded
            ? await Task.Run(() => SaveACopyFile.MoveFile(tempPath, targetPath, chosen, confirmed, heldFileRetry))
            : targetClear;

        if (!moved.Succeeded)
        {
            // Phase 2 (failed move): clear SelfWrite BEFORE deleting tempPath so a crash or refused SQLite update
            // keeps tempPath on disk, proving to startup/Classify that File.Move never landed (G27, G28).
            var tempCleanup = new OpenWithCleanup(active.Session.Folder, tempFile);
            var cleared = await thread.RunOrClosed(
                () => ClearSelfWriteIntent(store, active.ItemId, recordedWithIntent, tempCleanup),
                () => Failure.Refusal(Action, SaveACopyFile.SubjectOf(chosen), StoreThread.ClosedReason));
            if (cleared.Succeeded)
            {
                SaveACopyFile.DiscardTemp(tempPath, heldFileRetry);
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

    private static Task<Outcome> CheckDestination(StoreThread thread, StoreContext store, SettingsKeeper? settings, string chosen)
    {
        var subject = SaveACopyFile.SubjectOf(chosen);
        return thread.RunOrClosed<Outcome>(
            () =>
            {
                if (store.MoveRefusal(Action, subject) is { } moving)
                {
                    return moving;
                }

                string normalized;
                try
                {
                    normalized = MoveFolders.Full(chosen);
                }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return new Failure(Action, subject, HeldFileRetry.ReasonFor(e));
                }

                var refused = TransferArchiveGuard.CheckContainment(
                    store, settings, Action, normalized, subject, requireWritableParent: true, insideStashReason: InsideStashReason);
                return refused is null ? Outcome.Done : refused;
            },
            () => Failure.Refusal(Action, subject, StoreThread.ClosedReason));
    }

    private static Task<Outcome<MatchedSession?>> FindMatchingSession(StoreThread thread, StoreContext store, string chosen)
    {
        if (store.OpenWithRoot is not { } root)
        {
            return Task.FromResult(Outcome<MatchedSession?>.Of(null));
        }

        var resolvedChosen = TransferArchiveGuard.ResolvePath(chosen);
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
            var resolvedCopy = TransferArchiveGuard.ResolvePath(session.CopyPath(root));
            if (MoveFolders.Same(resolvedChosen, resolvedCopy))
            {
                return Outcome<MatchedSession?>.Of(new MatchedSession(id, session));
            }
        }

        return Outcome<MatchedSession?>.Of(null);
    }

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

    private sealed record MatchedSession(long ItemId, OpenWithRecord Session);
}
