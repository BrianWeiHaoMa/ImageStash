using System.Drawing;

namespace ImageStash.Editor;

/// <summary>
/// What a press on the picture would do and what the option row says (G20–G23): askable of the session directly, without
/// mutating selection, layers, undo history, or any drag in progress.
/// </summary>
public sealed partial class EditorSession
{
    /// <summary>What the option row states: Esc's asking words while they show, else the current tool's hint (G20, G21).</summary>
    public string OptionHint => Asking ?? Tool.Hint;

    /// <summary>
    /// What a press at <paramref name="point"/> on the original's grid would take under the current tool, selection and
    /// tolerance, without changing any session state; <see cref="EditorPointer.Cross"/> while Compare is held or the
    /// session is not accepting edits.
    /// </summary>
    public EditorPointer PointerAt(PointF point) => PointerAt(point, HitTolerance, HandleRoom);

    internal EditorPointer PointerAt(PointF point, float tolerance, RectangleF? room) =>
        !Accepts || Compare ? EditorPointer.Cross : tool.PointerAt(point, tolerance, room);
}
