using ImageStash.Files;
using ImageStash.Media;

namespace ImageStash.Window;

/// <summary>
/// What a capture's card says while it shows (G13, G16, G24), the name in its field aside: its title, its one line of
/// facts and a stashed clipboard image's sentence, by <see cref="CaptureNotification"/>'s rule. The size joins the line
/// once measured from the saved file on disk, never taken from the item's facts. A picture changed while the card shows
/// (an edit saved or reverted, an Open with… rewrite adopted or undone) says its own length at once, an animation's, or
/// for a clip recorded as one image the length its recorder closed it at, and none for another still; and it leaves the
/// size out until its own is measured, so the line never says one picture's length beside another's size.
/// </summary>
public sealed class CaptureCardWords
{
    private readonly CaptureKind kind;
    private readonly Action? verifyClipboardAtDisplay;
    // A clip of one image is a still to Media, so only its recorder knows how long it lasted; an edit keeps that (G16).
    private readonly long? stillLengthMs;
    private readonly Lock gate = new();
    private bool onClipboard;
    private long? lengthMs;
    private long? bytes;
    private int asked;

    /// <param name="lengthMs">A recording's length as its recorder closed it; null for any other capture.</param>
    /// <param name="raisedAsStill">Whether the item was a still when raised, as a clip of one image is.</param>
    internal CaptureCardWords(CaptureKind kind, bool onClipboard, long? lengthMs, bool raisedAsStill, Action? verifyClipboardAtDisplay = null)
    {
        this.kind = kind;
        this.onClipboard = onClipboard;
        this.lengthMs = lengthMs;
        stillLengthMs = raisedAsStill ? lengthMs : null;
        this.verifyClipboardAtDisplay = verifyClipboardAtDisplay;
    }

    internal bool OnClipboard
    {
        get
        {
            lock (gate)
            {
                return onClipboard;
            }
        }
    }

    internal long? CurrentLengthMs
    {
        get
        {
            lock (gate)
            {
                return lengthMs;
            }
        }
    }

    /// <summary>One-way retirement of this card's clipboard paste claim once ImageStash's write is no longer current (G16, G26).</summary>
    internal bool RetireClipboardClaim()
    {
        lock (gate)
        {
            if (!onClipboard)
            {
                return false;
            }

            onClipboard = false;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Re-checks clipboard ownership and sequence once when the card displays (G16, G26, N9, R5).</summary>
    internal void VerifyClipboardAtDisplay() => verifyClipboardAtDisplay?.Invoke();

    /// <summary>Raised when the line changes: a size measured, or a picture changed.</summary>
    public event Action? Changed;

    public string Title => CaptureNotification.Title(kind);

    /// <summary>The editor's button: Edit, or Trim for a recording (<see cref="CaptureNotification.EditLabel"/>).</summary>
    public string EditLabel => CaptureNotification.EditLabel(kind);

    public string Line
    {
        get
        {
            lock (gate)
            {
                return CaptureNotification.Line(lengthMs, onClipboard, bytes);
            }
        }
    }

    public string? Aside => CaptureNotification.Aside(kind);

    /// <summary>The saved file's measured size in words, or null until it has been measured.</summary>
    public string? Size
    {
        get
        {
            lock (gate)
            {
                return bytes is { } length ? FileSize.Words(length) : null;
            }
        }
    }

    /// <summary>
    /// The saved file's size, measured from its length on disk, which a program holding the file does not hide (G24). A
    /// measure asked again, or a change of picture, meanwhile wins over it; a file no longer where it was leaves what is
    /// known.
    /// </summary>
    public async Task Measure(string path)
    {
        int mine;
        lock (gate)
        {
            mine = ++asked;
        }

        var measured = await Task.Run(() => PreviewFacts.FileLength(path));
        lock (gate)
        {
            if (mine != asked || measured is null)
            {
                return;
            }

            bytes = measured;
        }

        Changed?.Invoke();
    }

    /// <summary>The picture shown is another: its own length, and no size until <see cref="Measure"/> reads its file.</summary>
    public void PictureChanged(MediaFacts facts)
    {
        lock (gate)
        {
            asked++;
            lengthMs = facts.Animated ? facts.DurationMs : stillLengthMs;
            bytes = null;
        }

        Changed?.Invoke();
    }
}
