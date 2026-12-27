using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Sibling helper for <see cref="ItemMenu.SaveACopy"/> (G9, G27, G28, G29, G35, R3): resolves symlinked/extended paths
/// for containment checks and delegates the copy through <see cref="StashStore.SaveACopyCoordinatingOpenWith"/> so
/// overwriting another item's watched <c>Open with…</c> copy stays coordinated live and across restarts and any
/// non-matching target (including an NTFS hard link outside the stash) is replaced atomically via staging and move.
/// </summary>
internal static class SaveACopySessionGuard
{
    public static string ResolvePath(string path) => OpenWithSelfWrite.ResolvePath(path);

    public static Task<Outcome> Copy(StashStore store, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry) =>
        store.SaveACopyCoordinatingOpenWith(current, chosen, confirmed, heldFileRetry);
}
