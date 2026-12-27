using ImageStash.Files;
using static ImageStash.Store.MoveFolders;

namespace ImageStash.Store;

/// <summary>An offered archive's manifest summary together with the SHA-256 fingerprint of its bytes on disk.</summary>
public sealed record OfferedArchive(ExportSummary Summary, string Fingerprint);

/// <summary>
/// What <see cref="StashImport"/> must still match on the single open archive stream and on <see cref="StoreThread"/>
/// before staging or touching Move cleanup (G36): the offered archive's SHA-256 fingerprint and the stash's listed item
/// count that the user confirmed.
/// </summary>
public sealed record ImportExpectation(string Fingerprint, int CurrentItems);

/// <summary>
/// The outcome value of a confirmed import: either <see cref="ReplacedFolder"/> (past the record, store spent) or a
/// refreshed offer (<see cref="RefreshedOffer"/> and <see cref="RefreshedCurrentItems"/>) when a valid replacement
/// archive or a changed current count turned the import away before staging or cleanup (G36).
/// </summary>
public sealed record ImportAttempt(string? ReplacedFolder, OfferedArchive? RefreshedOffer, int? RefreshedCurrentItems)
{
    public bool OfferChanged => RefreshedOffer is not null;

    public static ImportAttempt Replaced(string folder) => new(folder, null, null);

    public static ImportAttempt Changed(OfferedArchive offered, int currentItems) => new(null, offered, currentItems);
}

/// <summary>
/// Shared archive-path containment guard for <see cref="StashExport"/> and <see cref="StashImport"/> (G29, G30, G35, G36):
/// refuses paths inside the live stash, <see cref="Settings.PreviousStashFolderPendingRemoval"/>, or
/// <see cref="Settings.MoveCopyInProgress"/>, both directly and under alias/junction spellings.
/// </summary>
internal static class TransferArchiveGuard
{
    /// <summary>
    /// Refuses <paramref name="archive"/> when it lies inside the live stash or either pending Move folder, returning
    /// null when the path is clear. Checks pure path and link containment across all protected folders before writing
    /// any alias-probe marker so a pending Move folder is never touched by the live-stash probe.
    /// </summary>
    public static Failure? CheckContainment(
        StoreContext store, SettingsKeeper? keeper, string action, string archive, string subject, bool requireWritableParent,
        string insideStashReason = MoveReasons.InsideTheStash)
    {
        var protectedFolders = new List<(string Folder, string Reason)>(3)
        {
            (store.Folder.Root, insideStashReason),
        };
        if (keeper is not null)
        {
            var settings = keeper.Current;
            if (settings.PreviousStashFolderPendingRemoval is { } previous)
            {
                protectedFolders.Add((previous, MoveReasons.InsidePendingMove));
            }

            if (settings.MoveCopyInProgress is { } copy)
            {
                protectedFolders.Add((copy, MoveReasons.InsidePendingMove));
            }
        }

        // Pass 1: pure path and link resolution across all protected folders (zero disk writes).
        foreach (var (folder, reason) in protectedFolders)
        {
            if (CheckPathContainment(action, archive, folder, subject, reason) is { } refused)
            {
                return refused;
            }
        }

        // Pass 2: marker-based alias detection (e.g., subst drives or short-name aliases) only after path checks clear.
        var parent = Path.GetDirectoryName(archive);
        if (parent is null || !Directory.Exists(parent))
        {
            return null;
        }

        foreach (var (folder, reason) in protectedFolders)
        {
            if (CheckMarkerAlias(store, action, parent, folder, subject, reason, requireWritableParent) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves <paramref name="path"/> top-down to its canonical full path with any directory or file symlinks/junctions
    /// followed; an unreadable link stays as spelled. Shared with <see cref="OpenWithSelfWrite"/> so path containment
    /// and watched-copy matching follow one rule with one-way dependencies.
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

    private static Failure? CheckPathContainment(string action, string archive, string protectedFolder, string subject, string reason)
    {
        string target;
        try
        {
            target = Full(protectedFolder);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var resolvedTarget = TryResolvePath(target);
        bool Matches(string candidate) =>
            Same(candidate, target) || Inside(candidate, target)
            || (resolvedTarget is not null && (Same(candidate, resolvedTarget) || Inside(candidate, resolvedTarget)));

        if (Matches(archive))
        {
            return Failure.Refusal(action, subject, reason);
        }

        // Top-down link resolution catches nonexistent subdirectories beneath a junction/symlink and chained links
        // even when parent does not yet exist on disk (G9, G30).
        if (TryResolvePath(archive) is { } resolvedArchive && Matches(resolvedArchive))
        {
            return Failure.Refusal(action, subject, reason);
        }

        if (ResolveFileLink(archive) is { } linkedFile && Matches(linkedFile))
        {
            return Failure.Refusal(action, subject, reason);
        }

        return null;
    }

    private static Failure? CheckMarkerAlias(
        StoreContext store, string action, string parent, string protectedFolder, string subject, string reason, bool requireWritableParent)
    {
        string target;
        try
        {
            target = Full(protectedFolder);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!Directory.Exists(target))
        {
            return null;
        }

        // Never drop a probe marker inside OpenWithRoot, where live FileSystemWatchers watch session folders:
        // probe from target\.work instead when present, walking parent's ancestors.
        if (store.OpenWithRoot is { } openWith && CheckPathContainment(action, parent, openWith, subject, reason) is not null)
        {
            return CheckWorkMarkerAncestor(store, action, parent, target, subject, reason);
        }

        var (spelled, markerLeft) = SpelledUnderWithMarker(action, parent, target, (a, path, step) => store.RetryHeldFile(a, path, step));
        if (!spelled.Succeeded)
        {
            // A failed marker deletion left a file in parent and is always a failure; only a read-only parent
            // refusing marker creation is cleared on Import (after link resolution above).
            return requireWritableParent || markerLeft ? new Failure(action, subject, spelled.Failure.Reason) : null;
        }

        return spelled.Value is null ? null : Failure.Refusal(action, subject, reason);
    }

    private static Failure? CheckWorkMarkerAncestor(
        StoreContext store, string action, string parent, string target, string subject, string reason)
    {
        var work = Path.Combine(target, StashFolder.WorkFolderName);
        if (!Directory.Exists(work))
        {
            return null;
        }

        var markerName = MarkerPrefix + Guid.NewGuid().ToString("N");
        var marker = Path.Combine(work, markerName);
        try
        {
            File.WriteAllBytes(marker, []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var matched = false;
        try
        {
            for (var current = Full(parent); current is not null; current = Path.GetDirectoryName(current))
            {
                if (File.Exists(Path.Combine(current, markerName))
                    || File.Exists(Path.Combine(current, StashFolder.WorkFolderName, markerName)))
                {
                    matched = true;
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var deleted = store.RetryHeldFile(action, marker, () => File.Delete(marker));
        if (!deleted.Succeeded)
        {
            return new Failure(action, subject, deleted.Failure.Reason);
        }

        return matched ? Failure.Refusal(action, subject, reason) : null;
    }

    private static string? TryResolvePath(string path)
    {
        try
        {
            return ResolvePath(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? ResolveFileLink(string path)
    {
        try
        {
            return File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
