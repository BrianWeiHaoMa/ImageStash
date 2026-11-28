using ImageStash.Seams;

namespace ImageStash.Window;

/// <summary>The way a picture arrived in the stash, for whether Recent lists it until first used (G4, F9).</summary>
public enum ArrivalKind
{
    Screenshot,
    Recording,
    StashClipboardImage,
    WindowPasteImage,
    WindowPasteFiles,
    Drop,
    ImportFiles,
}

/// <summary>
/// The one home of whether an act's arrivals are listed in Recent while no use of them is recorded (G4, F9):
/// every capture, Stash clipboard image, a clipboard image pasted into the window, and a drop or paste of files into
/// the window that brings at most <see cref="Notices.NamedAtMost"/> files and no folder; Import files…, a larger
/// batch, and any drop or paste carrying a folder do not. Judged on what the act brings before any file is classified,
/// so every item of one act lands alike.
/// </summary>
public static class RecentArrival
{
    /// <summary>Whether an act of <paramref name="kind"/> bringing <paramref name="items"/> lists its added items in Recent until used.</summary>
    public static bool ListedUntilUsed(ArrivalKind kind, IReadOnlyList<DroppedItem>? items = null) => kind switch
    {
        ArrivalKind.Screenshot or ArrivalKind.Recording or ArrivalKind.StashClipboardImage or ArrivalKind.WindowPasteImage => true,
        ArrivalKind.Drop or ArrivalKind.WindowPasteFiles => items is { Count: > 0 and <= Notices.NamedAtMost } && !items.Any(item => item.IsFolder),
        ArrivalKind.ImportFiles => false,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
