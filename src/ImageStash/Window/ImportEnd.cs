using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>What an import's end gives keyboard focus to once its batch shows selected (G12, G13).</summary>
public enum BatchFocus
{
    Keep,
    Grid,
    RenamePastedImage,
}

/// <summary>
/// What an import's end hands to the window once its batch shows selected: <paramref name="PastedImage"/> is the item a
/// window paste of the clipboard's image just added, whose name stands open for renaming where focus would otherwise
/// move to the grid (G13, G17); null for a drop, Import files…, a paste of files, a failed paste, or a notice's Show.
/// </summary>
public readonly record struct BatchEnd(StashItem? PastedImage)
{
    /// <summary>Whether focus stays where it is, moves to the grid, or opens the pasted image's name in edit.</summary>
    public BatchFocus FocusFor(KeyPlace place) =>
        !ImportEnd.TakesFocusFrom(place) ? BatchFocus.Keep
        : PastedImage is not null ? BatchFocus.RenamePastedImage
        : BatchFocus.Grid;
}

/// <summary>
/// The moment the person's act began an import (G12): the drop, the files chosen with Import files…, the paste, read
/// then and not when a batch queued behind another gets its turn. At the batch's end it says whether the person moved on
/// meanwhile by changing the search, scope or selection or opening the preview. A pending chip choice counts at its
/// click once accepted.
/// </summary>
public readonly record struct ImportBegan(long Input)
{
    /// <summary>Read at the person's act.</summary>
    public static ImportBegan In(Listing listing) => new(listing.InputOrder);

    /// <summary>Whether the person has changed the search, the scope, the selection, an active capture-card opening, or opened the preview, since.</summary>
    public bool MovedOn(Listing listing) => listing.LastPersonChange > Input || listing.ActiveSelectionIntentInput > Input;
}

/// <summary>What an import's end shows, and its notice's Show shows again (G12).</summary>
public static class ImportEnd
{
    /// <summary>The import notice's button beside its Undo, offered when the window kept what the person left (G12).</summary>
    public const string Show = "Show";

    /// <summary>What a refused Show names as refused (G35).</summary>
    public const string ShownSubject = "the import's pictures";

    /// <summary>
    /// The items an import's end selects (G12): the ones it added, or, when it added none, each item it reported a file as
    /// already in the stash as, once each.
    /// </summary>
    public static IReadOnlyList<long> ItemsShown(IReadOnlyList<ImportedFile> files)
    {
        var added = files.Where(file => file.Result == ImportResultKind.Added).Select(file => file.Item!.Id).ToList();
        return added.Count > 0 ? added : files.Where(file => file.Result == ImportResultKind.AlreadyInStash).Select(file => file.Item!.Id).Distinct().ToList();
    }

    /// <summary>
    /// Whether a batch shown selected (<see cref="Import.BatchShown"/>) moves keyboard focus to the grid from
    /// <paramref name="place"/>, as Tab would, so Del, Space, F2 and <c>Ctrl+Z</c> act on what was added (G12, G7): only
    /// from the search box or the grid. A name or tag field being typed in, the preview, the editor and Settings keep it.
    /// </summary>
    public static bool TakesFocusFrom(KeyPlace place) => place is KeyPlace.SearchBox or KeyPlace.Grid;

    /// <summary>
    /// The one home of what <see cref="Import.BatchShown"/> does with focus at <paramref name="place"/>: leaves it where
    /// it is, moves it to the grid, or opens the pasted image's name in edit as F2 opens it (G12, G13, G17).
    /// </summary>
    public static BatchFocus ApplyBatchShown(BatchEnd end, KeyPlace place, Action focusGrid, Action<StashItem> renamePastedImage)
    {
        var action = end.FocusFor(place);
        switch (action)
        {
            case BatchFocus.Grid:
                focusGrid();
                break;
            case BatchFocus.RenamePastedImage:
                renamePastedImage(end.PastedImage!);
                break;
        }

        return action;
    }
}
