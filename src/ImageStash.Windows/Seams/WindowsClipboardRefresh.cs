using System.Runtime.InteropServices;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

/// <summary>
/// G26's refresh on Windows (How G26 holds, S14): the latest completed write remembered as the clipboard's sequence
/// number read once the clipboard was closed, since Windows raises the number again at the close, with the owner then
/// and the identities written; and the same write body run again only while, with the clipboard held open, the number
/// is still that one and the owner is still the window that wrote. The owner closes the instant between the close and
/// the read, in which another program's write would otherwise be remembered as this one's. The number is a counter and
/// the owner a window, neither of them clipboard data, so nothing here reads the clipboard (N9, R5); another program's
/// read of what was written, a format Windows makes from it included, changes neither (probed on Windows 11 build 26300).
/// </summary>
public sealed partial class WindowsClipboardAndDrops
{
    private volatile RememberedWrite? remembered;

    public IReadOnlyList<long> LastWritten => remembered?.Items ?? [];

    public bool StillHolds() => remembered is { } last && StillHolds(last);

    public bool StillHolds(long itemId) =>
        remembered is { Items: [var only] } last && only == itemId && StillHolds(last);

    public Task<Outcome<bool>> WriteAgain(long savedItem, ClipboardContent content, TimeSpan heldClipboardRetry)
    {
        var last = remembered;
        if (last is null || !last.Items.Contains(savedItem) || !StillHolds(last))
        {
            return Task.FromResult(Outcome<bool>.Of(false));
        }

        // Checked before Open, during its retry loop, and again under the write's own open so an already-replaced
        // clipboard never waits or fails while no concurrent write can slip between the check and the write (G26, S14).
        return Task.Run(() => WriteNow(last.Window, content, heldClipboardRetry, onlyWhile: () => StillHolds(last)));
    }

    /// <summary>
    /// Asked with the clipboard held open: <paramref name="last"/> is still the latest write remembered, and nothing has
    /// changed the clipboard since, by its sequence number and its owner (How G26 holds), for the refresh and the emptying alike.
    /// </summary>
    private bool StillHolds(RememberedWrite last) =>
        ReferenceEquals(remembered, last) && GetClipboardSequenceNumber() == last.Number && GetClipboardOwner() == last.Window;

    /// <summary>
    /// After a write's close, with no other open of ImageStash's possible yet: what it wrote, while it is still the
    /// clipboard's. A write with no owner window is not remembered, since another program's could not be told from it.
    /// </summary>
    private void Remember(RememberedWrite pending)
    {
        var number = GetClipboardSequenceNumber();
        if (pending.Window != 0 && GetClipboardOwner() == pending.Window)
        {
            pending.Number = number;
            remembered = pending;
        }
        else
        {
            remembered = null;
        }
    }

    public void ForgetWritten() => Forget();

    /// <summary>As a write empties the clipboard, the write before it is no longer what it holds.</summary>
    private void Forget() => remembered = null;

    /// <summary>A completed write: its owner window, the sequence number after its close, and the identities it put there.</summary>
    private sealed class RememberedWrite(nint window, IReadOnlyList<long> items)
    {
        public nint Window { get; } = window;

        public uint Number { get; set; }

        public IReadOnlyList<long> Items { get; } = items;
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();
}
