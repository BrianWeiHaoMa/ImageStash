using ImageStash.Files;
using ImageStash.Media;

namespace ImageStash.Store;

/// <summary>
/// Atomic staged file copy for <c>Save a copy…</c> (G9, G27, G29, G35, R3): stages the source picture into a fresh
/// sibling temporary file beside the destination and replaces the destination via <c>File.Move</c>, so an existing
/// NTFS hard link (or file symlink) at the destination is unlinked rather than opening or mutating a stash original or
/// watched <c>Open with…</c> copy in place, and an unconfirmed existing file is refused without overwriting.
/// </summary>
internal static class SaveACopyFile
{
    public const string Action = "Save a copy";
    public const string TempPrefix = ".imagestash-save-";
    public const string ExistsReason = "it already exists";

    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    public sealed record StagedFile(string TempFile, string TempPath, string? Sha256);

    /// <summary>
    /// Copies <paramref name="sourcePath"/> to a fresh sibling temporary file beside <paramref name="chosen"/> and
    /// atomically moves it onto <paramref name="chosen"/> (replacing only when <paramref name="confirmed"/>).
    /// </summary>
    public static Outcome CopyAtomically(string sourcePath, string chosen, bool confirmed, TimeSpan heldFileRetry)
    {
        string full;
        try
        {
            full = Path.GetFullPath(chosen);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Failure(Action, SubjectOf(chosen), HeldFileRetry.ReasonFor(e));
        }

        var fileName = Path.GetFileName(full);
        var subject = string.IsNullOrEmpty(fileName) ? chosen : fileName;
        var folder = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return new Failure(Action, subject, HeldFileRetry.FolderMissingReason);
        }

        if (string.IsNullOrEmpty(fileName) || Directory.Exists(full))
        {
            return new Failure(Action, subject, "Windows refused access to it");
        }

        if (!confirmed && File.Exists(full))
        {
            return Failure.Refusal(Action, subject, ExistsReason);
        }

        var staged = StageSource(sourcePath, folder, subject, heldFileRetry, computeHash: false);
        if (!staged.Succeeded)
        {
            return staged.Failure;
        }

        var tempPath = staged.Value!.TempPath;
        var moved = MoveFile(tempPath, full, full, confirmed, heldFileRetry);
        if (!moved.Succeeded)
        {
            var cleaned = DiscardTemp(tempPath, heldFileRetry);
            return cleaned.Succeeded
                ? moved.Failure
                : moved.Failure with { Reason = WithCleanupFailure(moved.Failure.Reason, tempPath, cleaned.Failure.Reason) };
        }

        return Outcome.Done;
    }

    /// <summary>
    /// Stages <paramref name="sourcePath"/> into a newly created sibling file inside <paramref name="folder"/> with
    /// held-file retry on reading the source (G35), optionally computing its SHA-256 while open.
    /// </summary>
    public static Outcome<StagedFile> StageSource(string sourcePath, string folder, string subject, TimeSpan heldFileRetry, bool computeHash)
    {
        List<string>? leftovers = null;
        // Pass a non-existent temp probe path so UnauthorizedAccessException on a read-only folder is never misread as
        // a held source file (sharing violations on sourcePath are retried via IsHeldRefusal regardless of path).
        var staged = HeldFileRetry.Run(Action, Path.Combine(folder, TempPrefix), heldFileRetry, () =>
        {
            using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var tempFile = TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".tmp";
            var tempPath = Path.Combine(folder, tempFile);
            var created = false;
            try
            {
                using var target = new FileStream(tempPath, FileMode.CreateNew, computeHash ? FileAccess.ReadWrite : FileAccess.Write, FileShare.None);
                created = true;
                source.CopyTo(target);
                target.Flush();
                if (!computeHash)
                {
                    return new StagedFile(tempFile, tempPath, null);
                }

                target.Position = 0;
                return new StagedFile(tempFile, tempPath, Convert.ToHexString(MediaDecoder.Sha256Of(target)));
            }
            catch
            {
                if (created)
                {
                    TryDeleteQuietly(tempPath);
                    if (File.Exists(tempPath))
                    {
                        (leftovers ??= []).Add(tempPath);
                    }
                }

                throw;
            }
        });
        Failure? cleanupFailure = null;
        string? stuckTemp = null;
        if (leftovers is not null)
        {
            foreach (var leftover in leftovers)
            {
                var cleaned = DiscardTemp(leftover, heldFileRetry);
                if (!cleaned.Succeeded && cleanupFailure is null)
                {
                    cleanupFailure = cleaned.Failure;
                    stuckTemp = leftover;
                }
            }
        }

        if (staged.Succeeded)
        {
            return staged;
        }

        var failure = staged.Failure with { Subject = subject };
        return cleanupFailure is null
            ? failure
            : failure with { Reason = WithCleanupFailure(failure.Reason, stuckTemp!, cleanupFailure.Reason) };
    }

    /// <summary>
    /// Moves <paramref name="tempPath"/> onto <paramref name="targetPath"/> with held-file retry (G35), turning an
    /// unconfirmed collision into a refusal naming <paramref name="subjectPath"/> (G9).
    /// </summary>
    public static Outcome MoveFile(string tempPath, string targetPath, string subjectPath, bool confirmed, TimeSpan heldFileRetry)
    {
        var moved = HeldFileRetry.Run<Outcome>(
            Action,
            subjectPath,
            heldFileRetry,
            () =>
            {
                try
                {
                    File.Move(tempPath, targetPath, overwrite: confirmed);
                    return Outcome.Done;
                }
                catch (IOException io) when (!confirmed && IsAlreadyExists(io))
                {
                    return Failure.Refusal(Action, SubjectOf(subjectPath), ExistsReason);
                }
            },
            replaced: confirmed ? targetPath : null);
        return moved.Succeeded ? moved.Value! : moved.Failure;
    }

    public static Outcome DiscardTemp(string tempPath, TimeSpan heldFileRetry)
    {
        if (!File.Exists(tempPath))
        {
            return Outcome.Done;
        }

        return HeldFileRetry.Run(Action, tempPath, heldFileRetry, () =>
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        });
    }

    private static string WithCleanupFailure(string primaryReason, string tempPath, string cleanupReason) =>
        $"{primaryReason}; temporary file {Path.GetFileName(tempPath)} could not be removed ({cleanupReason})";

    public static string SubjectOf(string path) =>
        Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    private static bool IsAlreadyExists(Exception e) =>
        e is IOException io && (io.HResult & 0xFFFF) is ErrorFileExists or ErrorAlreadyExists;

    private static void TryDeleteQuietly(string tempPath)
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
}
