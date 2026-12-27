using ImageStash.Files;
using ImageStash.Media;
using Microsoft.Data.Sqlite;

namespace ImageStash.Store;

/// <summary>
/// The recorded sizes of a store an earlier build wrote, read again as the store is brought up to
/// <see cref="RetryTrackingFrom"/> (and retried on later opens only for rows still marked <c>size_check_owed = 1</c>;
/// F11, G31, G35, State: The store): a JPEG's or WebP's original may have been recorded at its unoriented codec size,
/// a version-1 edited render may lack its six finished facts, and a pending adoption or Undo step may carry unoriented
/// facts for a JPEG or WebP. Files are read before any write transaction through <see cref="PictureHeader"/> (no pixel
/// decoded, nothing hashed). A file still held after retries keeps its row marked owed, names the failure, and lets
/// every other item open; once settled, subsequent opens query zero owed rows and read zero photo headers (G1).
/// </summary>
internal static class RecordedSizePass
{
    /// <summary>The store version that durably tracks per-item owed header checks (<c>size_check_owed</c>).</summary>
    public const int RetryTrackingFrom = 7;

    /// <summary>What the pass read for one row: upright original size, finished render facts, upright pending steps, and any <c>size_check_owed</c> update.</summary>
    internal sealed record Correction(long Id, (int Width, int Height)? Original, MediaFacts? Finished, IReadOnlyList<PendingStep>? Steps, bool? SizeCheckOwed);

    /// <summary>Corrections to apply, failures to name, and file paths whose header read failed on this pass (skipped during post-Resolve retry in the same open).</summary>
    internal sealed record ReadResult(IReadOnlyList<Correction> Corrections, IReadOnlyList<Failure> Named, IReadOnlySet<string> FailedPaths);

    /// <summary>
    /// Reads headers for candidate rows of a store at <paramref name="version"/>: every non-deleted item when upgrading
    /// from versions 1–6 (covering both legacy v1–v2 stores and already-migrated v3–v6 stores that had no durable retry
    /// mark), or only rows marked <c>size_check_owed = 1</c> at version 7+. When <paramref name="settledOnly"/> is true,
    /// restricts to rows with <c>pending_steps IS NULL</c> (used after <see cref="PendingStepRecovery.Resolve"/>).
    /// </summary>
    public static Outcome<ReadResult> Read(StoreContext store, long version, IReadOnlySet<string>? skipPaths = null, bool settledOnly = false)
    {
        if (version < 1)
        {
            return Outcome<ReadResult>.Of(new ReadResult([], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
        }

        // A version-1 store has no finished facts: every one of them is unrecorded.
        var finishedUnrecorded = version >= 2 ? "i.finished_format IS NULL" : "1";
        var where = version >= RetryTrackingFrom
            ? settledOnly
                ? $"{StashItem.NotDeleted} AND i.size_check_owed = 1 AND i.pending_steps IS NULL"
                : $"{StashItem.NotDeleted} AND i.size_check_owed = 1"
            : StashItem.NotDeleted;

        var rows = HeldFileRetry.RunTransaction(StoreOpen.Action, store.Folder.StoreFile, store.RetryDuration, () => store.Query(
            $"SELECT {StoredFiles.Columns}, i.format, i.width, i.height, {finishedUnrecorded} FROM items i WHERE {where}",
            Parsed));
        if (!rows.Succeeded)
        {
            return rows.Failure;
        }

        var corrections = new List<Correction>();
        var named = new List<Failure>();
        var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Value!.OfType<Row>())
        {
            if (EvaluateRow(store, version, row, skipPaths, named, failedPaths) is { } correction)
            {
                corrections.Add(correction);
            }
        }

        return Outcome<ReadResult>.Of(new ReadResult(corrections, named, failedPaths));
    }

    private static Correction? EvaluateRow(
        StoreContext store, long version, Row row, IReadOnlySet<string>? skipPaths, List<Failure> named, HashSet<string> failedPaths)
    {
        (int Width, int Height)? original = null;
        MediaFacts? finished = null;
        var stillOwed = false;
        var hasNonRenameSteps = row.Files.Steps.Any(step => !step.IsRename);

        // The formats whose codec reports an encoded origin; a PNG's or GIF's recorded size is its pixels'.
        if (row.Format is ImageFormat.Jpeg or ImageFormat.WebP)
        {
            var header = Header(store, row.Files.OriginalPath(store.Folder), skipPaths, named, failedPaths, out var retryable, out var missing);
            if (retryable || (missing && hasNonRenameSteps))
            {
                stillOwed = true;
            }
            else if (header is { } upright && (upright.Width, upright.Height) != (row.Width, row.Height))
            {
                original = (upright.Width, upright.Height);
            }
        }

        // An edited item's render is a file of its own beside its original in originals\. If a non-rename step
        // (such as a pending Revert or Save) is in flight while finished_format is NULL, keep owed until Resolve
        // finishes or rolls back so an edited render left in place still gets its six facts read.
        if (row.FinishedUnrecorded)
        {
            if (row.Files.OriginalInOriginals && !hasNonRenameSteps)
            {
                var header = Header(store, StoredFiles.PicturePath(store.Folder, row.Files.FinishedFile, row.Files.Steps), skipPaths, named, failedPaths, out var retryable, out _);
                if (retryable)
                {
                    stillOwed = true;
                }
                else if (header is not null)
                {
                    finished = header;
                }
            }
            else if (hasNonRenameSteps)
            {
                stillOwed = true;
            }
        }

        var steps = UprightSteps(store, row.Files.Steps, skipPaths, named, failedPaths, out var stepRetryable, out var stepMissing);
        if (stepRetryable || (stepMissing && hasNonRenameSteps))
        {
            stillOwed = true;
        }

        bool? owedUpdate = version < RetryTrackingFrom
            ? stillOwed ? true : null
            : stillOwed ? null : false;

        return original is not null || finished is not null || steps is not null || owedUpdate is not null
            ? new Correction(row.Files.Id, original, finished, steps, owedUpdate)
            : null;
    }

    /// <summary>A row of the query in <see cref="Read"/>, or null when its values or names are not what a build writes.</summary>
    private static Row? Parsed(SqliteDataReader r)
    {
        try
        {
            var files = StoredFiles.FromRow(r, 0);
            var names = files.Steps.SelectMany(step => new[] { step.From, step.To }).Append(files.FinishedFile).Append(files.OriginalFile);
            return names.All(StashArchive.IsPlainFileName) && Enum.TryParse<ImageFormat>(r.GetString(StoredFiles.ColumnCount), out var format) && Enum.IsDefined(format)
                ? new Row(files, format, r.GetInt32(StoredFiles.ColumnCount + 1), r.GetInt32(StoredFiles.ColumnCount + 2), r.GetBoolean(StoredFiles.ColumnCount + 3))
                : null;
        }
        catch (Exception e) when (e is not SqliteException)
        {
            // A value of the wrong type, or steps that do not decode.
            return null;
        }
    }

    /// <summary>
    /// Writes <paramref name="corrections"/> inside the caller's transaction: each original's upright size, each
    /// finished picture's facts where none are recorded yet, updated pending steps, and <c>size_check_owed</c>.
    /// </summary>
    public static void Write(StoreContext store, IReadOnlyList<Correction> corrections)
    {
        foreach (var (id, original, finished, steps, sizeCheckOwed) in corrections)
        {
            if (steps is not null)
            {
                store.Execute("UPDATE items SET pending_steps = $steps WHERE id = $id", ("$id", id), ("$steps", PendingStep.Encode(steps)));
            }

            if (original is var (width, height))
            {
                store.Execute("UPDATE items SET width = $width, height = $height WHERE id = $id", ("$id", id), ("$width", width), ("$height", height));
            }

            if (finished is not null)
            {
                store.Execute(
                    """
                    UPDATE items SET finished_format = $format, finished_width = $width, finished_height = $height,
                        finished_animated = $animated, finished_frame_count = $frame_count, finished_duration_ms = $duration_ms
                    WHERE id = $id AND finished_format IS NULL
                    """,
                    ("$id", id),
                    ("$format", finished.Format.ToString()),
                    ("$width", finished.Width),
                    ("$height", finished.Height),
                    ("$animated", finished.Animated),
                    ("$frame_count", finished.FrameCount),
                    ("$duration_ms", finished.DurationMs));
            }

            if (sizeCheckOwed is { } owed)
            {
                store.Execute("UPDATE items SET size_check_owed = $owed WHERE id = $id", ("$id", id), ("$owed", owed ? 1 : 0));
            }
        }
    }

    private sealed record Row(StoredFiles Files, ImageFormat Format, int Width, int Height, bool FinishedUnrecorded);

    /// <summary>
    /// <paramref name="steps"/> with the facts each carries for a JPEG or WebP made those of its file upright, or null when
    /// none changes; a step's file is where a rename has it, else where the step has put it or will take it from.
    /// </summary>
    private static List<PendingStep>? UprightSteps(
        StoreContext store, IReadOnlyList<PendingStep> steps, IReadOnlySet<string>? skipPaths, List<Failure> named, HashSet<string> failedPaths, out bool anyRetryable, out bool anyMissing)
    {
        anyRetryable = false;
        anyMissing = false;
        List<PendingStep>? turned = null;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Facts is not { Format: ImageFormat.Jpeg or ImageFormat.WebP } facts)
            {
                continue;
            }

            var path = step.IsRename ? step.Located(store.Folder) : step.IsDone(store.Folder) ? step.ToPath(store.Folder) : step.FromPath(store.Folder);
            var header = Header(store, path, skipPaths, named, failedPaths, out var retryable, out var missing);
            anyRetryable |= retryable;
            anyMissing |= missing;
            if (header is { } upright && (upright.Width, upright.Height) != (facts.Width, facts.Height))
            {
                turned ??= [.. steps];
                turned[i] = step with { Facts = facts with { Width = upright.Width, Height = upright.Height } };
            }
        }

        return turned;
    }

    /// <summary>
    /// The facts of the file at <paramref name="path"/>, or null when it is missing or cannot be read (whose failure is
    /// added to <paramref name="named"/>). Sets <paramref name="retryable"/> when a non-unreadable read failure (such as
    /// a held file) should keep the row marked owed for a later open, and skips re-reading paths already recorded in
    /// <paramref name="skipPaths"/> during the same open.
    /// </summary>
    private static MediaFacts? Header(
        StoreContext store, string path, IReadOnlySet<string>? skipPaths, List<Failure> named, HashSet<string> failedPaths, out bool retryable, out bool missing)
    {
        if (skipPaths is not null && skipPaths.Contains(path))
        {
            retryable = true;
            missing = false;
            return null;
        }

        retryable = false;
        if (!File.Exists(path))
        {
            missing = true;
            return null;
        }

        missing = false;
        var read = PictureHeader.Read(path, Path.GetFileName(path), store.RetryDuration);
        if (!read.Succeeded)
        {
            named.Add(read.Failure);
            retryable = read.Failure.Reason != MediaDecoder.UnreadableReason;
            if (retryable)
            {
                failedPaths.Add(path);
            }
        }

        return read.Value;
    }
}
