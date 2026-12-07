using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ImageStash.Files;

namespace ImageStash.Store;

/// <summary>The words of every refusal an export or an import gives about the file it is handed (G35, G36).</summary>
public static class TransferReasons
{
    public const string NotAnExport = "it is not an ImageStash export";

    public const string Damaged = "it is damaged or incomplete";

    /// <summary>The words <see cref="StoreOpen"/> gives a newer store, given the archive that carries one.</summary>
    public const string NewerBuild = "it was written by a newer ImageStash, which this one cannot read";

    public const string Unfinished = "its import could not be finished; ImageStash finishes it when it next starts";
}

/// <summary>What an export or an import is doing: writing the archive, extracting it, replacing the stash folder, or writing the settings.</summary>
public enum TransferPhase
{
    Writing,
    Extracting,
    Replacing,
    Finishing,
}

/// <summary>An export's or an import's progress, reported on the store's thread: <paramref name="Done"/> of <paramref name="Total"/> in <paramref name="Phase"/>.</summary>
public sealed record TransferProgress(TransferPhase Phase, int Done, int Total);

/// <summary>What an archive's manifest says: how many items it holds, its store's version and the build that wrote it.</summary>
public sealed record ExportSummary(int Items, long StoreVersion, string Build);

/// <summary>
/// The export archive's format (G36, State: Export stash…), one ZIP file: <c>manifest.json</c> naming the format, its
/// version, the store's version, the build and the item count; <c>stash.db</c>; <c>settings.json</c> holding the
/// travelling values under <c>settings.json</c>'s own names; every root file under its name and every file of
/// <c>originals\</c> as <c>originals/&lt;name&gt;</c>. Read before anything is written: the manifest first, so a newer
/// build's archive is refused as that whatever else it holds, then every entry's name, so none can land outside the
/// folder it is extracted into.
/// </summary>
internal static class StashArchive
{
    public const string Format = "imagestash-export";

    public const int FormatVersion = 1;

    public const string ManifestEntry = "manifest.json";

    public const string StoreEntry = StashFolder.StoreFileName;

    public const string SettingsEntry = Settings.FileName;

    public const string OriginalsFolder = StashFolder.OriginalsFolderName;


    /// <summary>The manifest as the archive carries it, camelCase as <c>settings.json</c> is.</summary>
    public sealed record Manifest(string Format, int FormatVersion, long StoreVersion, string Build, int Items);

    /// <summary>This build, as a manifest names it.</summary>
    public static string Build => RunningBuild.AssemblyVersion;

    /// <summary>An archive is named by its file name, or by the path as given when it has none.</summary>
    public static string Subject(string path)
    {
        try
        {
            return Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    /// <summary>
    /// The archive <paramref name="stream"/> holds, checked: its manifest, its travelling values (a value an earlier build's
    /// archive lacks taking its default, G31), and the entries to extract with the path each takes inside the folder; or
    /// the refusal, naming <paramref name="action"/> and <paramref name="subject"/>. The stream is the archive's, and is
    /// closed with it.
    /// </summary>
    public static Outcome<ReadArchive> Read(Stream stream, string action, string subject, bool computeFingerprint = true, Action? afterChunk = null)
    {
        // A file that is no export, or one a newer build wrote, is refused (G36); one that could not be read failed.
        Failure Refused(string reason) => Failure.Refusal(action, subject, reason);
        Failure Failed(string reason) => new(action, subject, reason);
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // A file another program holds is held, not "not an export": its reader retries it (G35).
            stream.Dispose();
            return HeldFileRetry.IsHeldRefusal(e) ? Failed(HeldFileRetry.HeldReason) : e is IOException io ? Failed(HeldFileRetry.ReasonFor(io)) : Refused(TransferReasons.NotAnExport);
        }

        try
        {
            var manifestEntry = FindUniqueEntry(zip, ManifestEntry);
            var manifest = manifestEntry is null ? null : ReadEntry<Manifest>(manifestEntry);
            if (manifest is null || manifest.Format != Format || manifest.FormatVersion < 1 || manifest.Build is null || manifest.Items < 0 || manifest.StoreVersion < 1)
            {
                zip.Dispose();
                return Refused(TransferReasons.NotAnExport);
            }

            if (manifest.FormatVersion > FormatVersion || manifest.StoreVersion > StoreSchema.CurrentVersion)
            {
                zip.Dispose();
                return Refused(TransferReasons.NewerBuild);
            }

            var settingsEntry = FindUniqueEntry(zip, SettingsEntry);
            var settings = settingsEntry is null ? null : ReadEntry<Settings>(settingsEntry);
            var files = Files(zip);
            if (settings?.Shortcuts is null || files is null || !files.Any(file => file.Path == StoreEntry))
            {
                zip.Dispose();
                return Refused(TransferReasons.NotAnExport);
            }

            // Hash the same open stream only after the manifest and archive layout pass (State: Import stash…).
            var fingerprint = computeFingerprint ? HashAndRewind(stream, afterChunk) : "";
            return Outcome<ReadArchive>.Of(new ReadArchive(zip, manifest, TravellingSettings.Of(settings), files, fingerprint));
        }
        catch (OperationCanceledException)
        {
            zip.Dispose();
            throw;
        }
        catch (InvalidDataException e)
        {
            // A damaged or truncated metadata entry inside a ZIP is refused as damaged, never a crash (G35).
            zip.Dispose();
            return HeldFileRetry.IsHeldRefusal(e) ? Failed(HeldFileRetry.HeldReason) : Refused(TransferReasons.Damaged);
        }
        catch (JsonException)
        {
            zip.Dispose();
            return Refused(TransferReasons.NotAnExport);
        }
        catch (IOException e)
        {
            zip.Dispose();
            return HeldFileRetry.IsHeldRefusal(e) ? Failed(HeldFileRetry.HeldReason) : Failed(HeldFileRetry.ReasonFor(e));
        }
    }

    // Computes the SHA-256 fingerprint of stream on its single open handle and rewinds it.
    private static string HashAndRewind(Stream stream, Action? afterChunk)
    {
        stream.Position = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            afterChunk?.Invoke();
        }

        stream.Position = 0;
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    // The single entry matching name ignoring case, or null when missing or duplicated.
    private static ZipArchiveEntry? FindUniqueEntry(ZipArchive zip, string name)
    {
        ZipArchiveEntry? found = null;
        foreach (var entry in zip.Entries)
        {
            if (string.Equals(entry.FullName, name, StringComparison.OrdinalIgnoreCase))
            {
                if (found is not null)
                {
                    return null;
                }

                found = entry;
            }
        }

        return found;
    }

    // The entry read as JSON after verifying its IEEE CRC-32 and byte length, or null when it holds null.
    private static T? ReadEntry<T>(ZipArchiveEntry entry)
        where T : class
    {
        var bytes = ArchiveEntryIntegrity.ReadVerifiedBytes(entry);
        return JsonSerializer.Deserialize<T>(bytes, Settings.Json);
    }

    // Every entry but the manifest and the settings, with the path it takes inside the extracted folder: the store, a
    // root file, or a file of originals\; null when one is anything else (a path that climbs or nests, a name Windows
    // does not keep as written, a reserved folder/marker/device/journal name) or when two take the same path as Windows
    // compares them.
    private static List<(ZipArchiveEntry Entry, string Path)>? Files(ZipArchive zip)
    {
        var files = new List<(ZipArchiveEntry, string)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (string.Equals(name, ManifestEntry, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, SettingsEntry, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, OriginalsFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = name.Split('/');
            var path = parts switch
            {
                [StoreEntry] => StoreEntry,
                [var file] when IsPlainFileName(file) && !IsReservedRootName(file) => file,
                [OriginalsFolder, var file] when IsPlainFileName(file) && !IsStoreFileName(file) => System.IO.Path.Combine(OriginalsFolder, file),
                _ => null,
            };
            if (path is null || !taken.Add(path))
            {
                return null;
            }

            files.Add((entry, path));
        }

        return files;
    }

    /// <summary>
    /// A name that stays inside the folder it is joined to, as Windows keeps it: no separator, drive or other character a
    /// file name may not hold, no trailing dot or space (which Windows trims), never <c>.</c> or <c>..</c>, and never a
    /// reserved Windows device name.
    /// </summary>
    public static bool IsPlainFileName(string? name) =>
        name is { Length: > 0 } && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
        && !name.EndsWith('.') && !name.EndsWith(' ') && !ItemFileNames.IsDeviceName(name);

    /// <summary>Whether <paramref name="name"/> collides with a reserved stash-root folder, store/journal file, or transfer marker.</summary>
    public static bool IsReservedRootName(string name) =>
        IsStoreFileName(name)
        || string.Equals(name, StashFolder.WorkFolderName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, OriginalsFolder, StringComparison.OrdinalIgnoreCase)
        || StashImportFolders.IsMarkerName(name)
        || MoveFolders.IsMarkerName(name);

    /// <summary>The store's name, or that of a file SQLite keeps beside it: never an item's file, carried only as the store's entry.</summary>
    public static bool IsStoreFileName(string name) => StoreFiles.Contains(name);

    private static readonly HashSet<string> StoreFiles = new(
        [StoreEntry, StoreEntry + "-journal", StoreEntry + "-wal", StoreEntry + "-shm"], StringComparer.OrdinalIgnoreCase);
}

/// <summary>An archive <see cref="StashArchive.Read"/> checked, open until disposed.</summary>
internal sealed class ReadArchive(ZipArchive zip, StashArchive.Manifest manifest, TravellingSettings settings, IReadOnlyList<(ZipArchiveEntry Entry, string Path)> files, string fingerprint) : IDisposable
{
    public StashArchive.Manifest Manifest { get; } = manifest;

    public TravellingSettings Settings { get; } = settings;

    /// <summary>The entries to extract, each with its path inside the folder it is extracted into.</summary>
    public IReadOnlyList<(ZipArchiveEntry Entry, string Path)> Files { get; } = files;

    public string Fingerprint { get; } = fingerprint;

    public ExportSummary Summary => new(Manifest.Items, Manifest.StoreVersion, Manifest.Build);

    public OfferedArchive Offered => new(Summary, Fingerprint);

    public void Dispose() => zip.Dispose();
}
