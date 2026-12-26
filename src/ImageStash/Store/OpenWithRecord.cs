using System.Text.Json;
using System.Text.Json.Serialization;

namespace ImageStash.Store;

/// <summary>What an item's Open with… copy was found to be when it was read (State: Open with…).</summary>
public enum OpenWithCopy
{
    /// <summary>Its bytes are those last recorded, and no rewrite of it awaits adoption.</summary>
    Unchanged,

    /// <summary>Another program still holds it open, or no file is at its path while one may be replacing it: ask again later.</summary>
    StillHeld,

    /// <summary>Another program rewrote it with a picture that decodes, which awaits adoption (G27).</summary>
    AwaitingAdoption,
}

/// <summary>An item's Open with… session, the item listed or marked deleted, and where its copy is.</summary>
public sealed record OpenWithSession(long Id, string CopyPath);

/// <summary>An adoption of a rewritten copy the start made, by the item and the revision the adoption names (G27).</summary>
public sealed record AdoptedAtStart(long Id, long Revision);

/// <summary>Every Open with… session, and the adoptions this start made, which only the first answer after the open carries.</summary>
public sealed record OpenWithSessions(IReadOnlyList<OpenWithSession> Sessions, IReadOnlyList<AdoptedAtStart> Adoptions);

/// <summary>
/// Classification result paired with whether a stopped unlisted adoption or adoption Undo was recovered (or made
/// listable on disk) during the call so the window can refresh the listing on summon without raising duplicate notices.
/// </summary>
internal sealed record OpenWithClassifyResult(Outcome<OpenWithCopy> Outcome, bool Recovered);

/// <summary>A known replaced Open with… copy or staging file still owed deletion (its folder removed only when empty).</summary>
internal sealed record OpenWithCleanup(string Folder, string File);

/// <summary>An in-flight coordinated <c>Save a copy…</c> overwrite of a watched Open with… copy (G9, G27, G28).</summary>
internal sealed record OpenWithSelfWriteRecord(string Sha256, string TempFile);

/// <summary>
/// An item's Open with… session as its row records it (<c>open_with_session</c>, State: Open with…): the session's folder
/// under the root, the copy's file name in it, the SHA-256 last recorded for the copy, whether a rewrite of it awaits
/// adoption, any known replaced copies still owed deletion, and any in-flight coordinated self-write.
/// </summary>
internal sealed record OpenWithRecord(
    string Folder,
    string File,
    string Sha256,
    bool Awaiting,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpenWithCleanup>? PendingDeletes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OpenWithSelfWriteRecord? SelfWrite = null)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string CopyPath(string root) => Path.Combine(root, Folder, File);

    public string Encode() => JsonSerializer.Serialize(this, Json);

    public static OpenWithRecord Decode(string json) => JsonSerializer.Deserialize<OpenWithRecord>(json, Json)!;

    public OpenWithRecord WithPendingDelete(OpenWithCleanup cleanup)
    {
        List<OpenWithCleanup> list = PendingDeletes is null ? [] : [.. PendingDeletes];
        if (!list.Contains(cleanup))
        {
            list.Add(cleanup);
        }

        return this with { PendingDeletes = list };
    }

    public OpenWithRecord WithoutPendingDelete(OpenWithCleanup cleanup)
    {
        if (PendingDeletes is null or { Count: 0 })
        {
            return this;
        }

        var remaining = PendingDeletes.Where(item => item != cleanup).ToList();
        return this with { PendingDeletes = remaining.Count == 0 ? null : remaining };
    }

    public bool Equals(OpenWithRecord? other) =>
        other is not null
        && string.Equals(Folder, other.Folder, StringComparison.Ordinal)
        && string.Equals(File, other.File, StringComparison.Ordinal)
        && string.Equals(Sha256, other.Sha256, StringComparison.Ordinal)
        && Awaiting == other.Awaiting
        && Equals(SelfWrite, other.SelfWrite)
        && SameDeletes(PendingDeletes, other.PendingDeletes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Folder, StringComparer.Ordinal);
        hash.Add(File, StringComparer.Ordinal);
        hash.Add(Sha256, StringComparer.Ordinal);
        hash.Add(Awaiting);
        hash.Add(SelfWrite);
        if (PendingDeletes is { Count: > 0 } deletes)
        {
            foreach (var delete in deletes)
            {
                hash.Add(delete);
            }
        }

        return hash.ToHashCode();
    }

    private static bool SameDeletes(IReadOnlyList<OpenWithCleanup>? left, IReadOnlyList<OpenWithCleanup>? right) =>
        (left is null or { Count: 0 } && right is null or { Count: 0 })
        || (left is not null && right is not null && left.SequenceEqual(right));
}
