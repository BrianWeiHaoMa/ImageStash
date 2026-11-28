namespace ImageStash.Window;

/// <summary>
/// The one list of busy states shown in the stash window's footer while they run (G35, G36): every window act with a
/// busy state and every whole-stash act (Move…, Export stash…, Import stash…). Callable outside <see cref="StashWindow"/>
/// so the window and portable checks read the same list.
/// </summary>
public sealed class WindowBusy
{
    private readonly ClipboardPaste paste;
    private readonly Import import;
    private readonly Handoff handoff;
    private readonly Deletion deletion;
    private readonly Renaming renaming;
    private readonly Editing editing;
    private readonly Moving moving;
    private readonly Transferring transferring;

    public WindowBusy(ClipboardPaste paste, Import import, Handoff handoff, Deletion deletion, Renaming renaming, Editing editing, Moving moving, Transferring transferring)
    {
        this.paste = paste;
        this.import = import;
        this.handoff = handoff;
        this.deletion = deletion;
        this.renaming = renaming;
        this.editing = editing;
        this.moving = moving;
        this.transferring = transferring;
    }

    /// <summary>The busy words of every act currently running, in footer order; empty while nothing runs.</summary>
    public IReadOnlyList<string> Current() =>
        new[] { paste.Busy, import.Busy, handoff.Busy, deletion.Busy, renaming.Busy, editing.Busy, moving.Busy, transferring.Busy }
            .OfType<string>()
            .ToList();

    /// <summary>Calls <paramref name="changed"/> whenever any member's busy state may have changed.</summary>
    public void Follow(Action changed)
    {
        paste.Changed += changed;
        import.Changed += changed;
        handoff.Changed += changed;
        deletion.Changed += changed;
        renaming.Changed += changed;
        editing.Changed += changed;
        moving.Changed += changed;
        transferring.Changed += changed;
    }
}
