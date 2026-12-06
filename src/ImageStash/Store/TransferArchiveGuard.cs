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
    /// null when the path is clear.
    /// </summary>
    public static Failure? CheckContainment(
        StoreContext store, SettingsKeeper keeper, string action, string archive, string subject, bool requireWritableParent)
    {
        var settings = keeper.Current;
        var parent = Path.GetDirectoryName(archive);

        if (CheckFolder(store, action, archive, parent, store.Folder.Root, subject, MoveReasons.InsideTheStash, requireWritableParent) is { } inStash)
        {
            return inStash;
        }

        if (settings.PreviousStashFolderPendingRemoval is { } previous
            && CheckFolder(store, action, archive, parent, previous, subject, MoveReasons.InsidePendingMove, requireWritableParent) is { } inPrevious)
        {
            return inPrevious;
        }

        if (settings.MoveCopyInProgress is { } copy
            && CheckFolder(store, action, archive, parent, copy, subject, MoveReasons.InsidePendingMove, requireWritableParent) is { } inCopy)
        {
            return inCopy;
        }

        return null;
    }

    private static Failure? CheckFolder(
        StoreContext store, string action, string archive, string? parent, string protectedFolder, string subject, string reason, bool requireWritableParent)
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

        if (Same(archive, target) || Inside(archive, target))
        {
            return Failure.Refusal(action, subject, reason);
        }

        var resolvedTarget = ResolveFinalPath(target);
        if (resolvedTarget is not null && (Same(archive, resolvedTarget) || Inside(archive, resolvedTarget)))
        {
            return Failure.Refusal(action, subject, reason);
        }

        if (ResolveFileLink(archive) is { } linkedFile
            && (Same(linkedFile, target) || Inside(linkedFile, target)
                || (resolvedTarget is not null && (Same(linkedFile, resolvedTarget) || Inside(linkedFile, resolvedTarget)))))
        {
            return Failure.Refusal(action, subject, reason);
        }

        if (parent is null || !Directory.Exists(parent) || !Directory.Exists(target))
        {
            return null;
        }

        if (ResolvedUnder(parent, target) || (resolvedTarget is not null && ResolvedUnder(parent, resolvedTarget)))
        {
            return Failure.Refusal(action, subject, reason);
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

    private static string? ResolveFinalPath(string folder)
    {
        try
        {
            var current = Full(folder);
            var suffix = "";
            while (current is not null)
            {
                var resolved = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
                if (resolved is not null)
                {
                    return string.IsNullOrEmpty(suffix) ? resolved.FullName : Path.Combine(resolved.FullName, suffix);
                }

                var name = Path.GetFileName(current);
                suffix = string.IsNullOrEmpty(suffix) ? name : Path.Combine(name, suffix);
                current = Path.GetDirectoryName(current);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return null;
    }

    // Walks parent and its ancestors resolving reparse-point targets so a junction/symlink into target is caught even
    // when parent is read-only.
    private static bool ResolvedUnder(string folder, string target)
    {
        try
        {
            var current = Full(folder);
            var suffix = "";
            while (current is not null)
            {
                if (Same(current, target) || Inside(current, target))
                {
                    return true;
                }

                var resolved = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
                if (resolved is not null)
                {
                    var candidate = string.IsNullOrEmpty(suffix) ? resolved.FullName : Path.Combine(resolved.FullName, suffix);
                    if (Same(candidate, target) || Inside(candidate, target))
                    {
                        return true;
                    }
                }

                var name = Path.GetFileName(current);
                suffix = string.IsNullOrEmpty(suffix) ? name : Path.Combine(name, suffix);
                current = Path.GetDirectoryName(current);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return false;
    }
}
