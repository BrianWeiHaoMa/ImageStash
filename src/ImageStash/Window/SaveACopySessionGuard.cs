using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Sibling helper for <see cref="ItemMenu.SaveACopy"/> (G9, G27, G28, G29, G30, G35, R3): delegates containment checks
/// against the live stash and any pending Move folder (<see cref="TransferArchiveGuard"/>) and the copy through
/// <see cref="StashStore.SaveACopyCoordinatingOpenWith"/> so pending-Move destinations are refused, overwriting another
/// item's watched <c>Open with…</c> copy stays coordinated live and across restarts, and any non-matching target
/// (including an NTFS hard link outside the stash) is replaced atomically via staging and move.
/// </summary>
internal static class SaveACopySessionGuard
{
    public static Task<Outcome> Copy(StashStore store, SettingsKeeper? settings, StashItem current, string chosen, bool confirmed, TimeSpan heldFileRetry) =>
        store.SaveACopyCoordinatingOpenWith(settings, current, chosen, confirmed, heldFileRetry);
}
