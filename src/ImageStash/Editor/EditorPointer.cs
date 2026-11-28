using System.Drawing;
using Avalonia.Input;
using ImageStash.Layers;

namespace ImageStash.Editor;

/// <summary>What the pointer over the editor's picture shows a press there would do (G20–G23).</summary>
public enum EditorPointer
{
    /// <summary>A press draws a mark, adds text, picks a colour, closes an open card, or does nothing.</summary>
    Cross,

    /// <summary>A press drags the layer or crop under it.</summary>
    Move,

    /// <summary>A press drags the round handle that turns a text layer.</summary>
    Turn,

    /// <summary>A press drags a top or bottom handle, or a handle turned to that axis.</summary>
    ResizeVertical,

    /// <summary>A press drags a left or right handle, or a handle turned to that axis.</summary>
    ResizeHorizontal,

    /// <summary>A press drags a top-left or bottom-right handle, or a handle turned to that diagonal.</summary>
    ResizeNwSe,

    /// <summary>A press drags a top-right or bottom-left handle, or a handle turned to that diagonal.</summary>
    ResizeNeSw,
}

/// <summary>
/// Maps what a press at a point would take to its pointer shape and Avalonia cursor, so hover and press share one rule.
/// </summary>
internal static class EditorPointers
{
    public static EditorPointer ForCrop(CropHandle handle) => handle switch
    {
        CropHandle.Top or CropHandle.Bottom => EditorPointer.ResizeVertical,
        CropHandle.Left or CropHandle.Right => EditorPointer.ResizeHorizontal,
        CropHandle.TopLeft or CropHandle.BottomRight => EditorPointer.ResizeNwSe,
        _ => EditorPointer.ResizeNeSw,
    };

    public static EditorPointer ForHandle(Layer layer, Handle handle)
    {
        if (handle == Handle.Rotate)
        {
            return EditorPointer.Turn;
        }

        if (layer is DrawMarkLayer { Kind: MarkKind.Arrow, Points.Count: >= 2 } arrow && handle is Handle.Start or Handle.End)
        {
            var end = handle == Handle.End ? 1 : 0;
            var (from, to) = (arrow.Points[1 - end], arrow.Points[end]);
            var angle = Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;
            return ForAngle(angle);
        }

        var diagonal = handle is Handle.TopLeft or Handle.BottomRight ? 45d : 135d;
        return ForAngle(diagonal + LayerGeometry.Rotation(layer));
    }

    public static StandardCursorType CursorFor(EditorPointer pointer) => pointer switch
    {
        EditorPointer.Move => StandardCursorType.SizeAll,
        EditorPointer.Turn => StandardCursorType.Hand,
        EditorPointer.ResizeVertical => StandardCursorType.SizeNorthSouth,
        EditorPointer.ResizeHorizontal => StandardCursorType.SizeWestEast,
        EditorPointer.ResizeNwSe => StandardCursorType.TopLeftCorner,
        EditorPointer.ResizeNeSw => StandardCursorType.TopRightCorner,
        _ => StandardCursorType.Cross,
    };

    /// <summary>Caches one platform <see cref="Cursor"/> per <see cref="EditorPointer"/> once attached to a visual tree.</summary>
    public static Cursor Cached(ref Dictionary<EditorPointer, Cursor>? cache, EditorPointer pointer)
    {
        cache ??= [];
        if (!cache.TryGetValue(pointer, out var cursor))
        {
            cursor = new Cursor(CursorFor(pointer));
            cache[pointer] = cursor;
        }

        return cursor;
    }

    /// <summary>Quantizes an axis angle in degrees (0° horizontal, 90° vertical, 45° NW–SE, 135° NE–SW) to its resize pointer.</summary>
    private static EditorPointer ForAngle(double degrees)
    {
        var angle = (degrees % 180 + 180) % 180;
        return angle switch
        {
            < 22.5 or >= 157.5 => EditorPointer.ResizeHorizontal,
            < 67.5 => EditorPointer.ResizeNwSe,
            < 112.5 => EditorPointer.ResizeVertical,
            _ => EditorPointer.ResizeNeSw,
        };
    }
}

/// <summary>What a press at a point on the canvas takes: decided once and used by both hover and press.</summary>
internal enum PressKind
{
    Draw,
    Move,
    Resize,
    Rotate,
    Own,
}

/// <summary>The single answer to what a press at a point would do, carrying both its pointer and its drag target.</summary>
internal readonly record struct PressTake(
    PressKind Kind,
    EditorPointer Pointer,
    int? LayerIndex = null,
    Handle? Handle = null,
    bool SelectFirst = false,
    CropHandle? CropHandle = null,
    bool MovesCrop = false);

/// <summary>Tracks hover position, overlay-card blocking, and platform cursor caching for <see cref="EditorCanvas"/>.</summary>
internal sealed class CanvasCursor
{
    private Avalonia.Point? hoveredAt;
    private bool cardOpen;
    private Dictionary<EditorPointer, Cursor>? cache;

    public EditorPointer Pointer { get; private set; } = EditorPointer.Cross;

    public void Move(Avalonia.Point? at) => hoveredAt = at;

    public bool SetCardOpen(bool open)
    {
        if (open == cardOpen)
        {
            return false;
        }

        cardOpen = open;
        return true;
    }

    public void Refresh(Avalonia.Controls.Control host, EditorSession? session, bool picking, bool pressing, Func<CanvasMapping?> mapping, Func<CanvasMapping, RectangleF?> room, double pressReach)
    {
        if (pressing)
        {
            return;
        }

        Pointer = session is { } shown && !picking && !cardOpen && hoveredAt is { } at && mapping() is { } map
            ? shown.PointerAt(map.ToOriginal(at), map.ToOriginal(pressReach), room(map))
            : EditorPointer.Cross;
        Apply(host);
    }

    public void Apply(Avalonia.Controls.Control host)
    {
        if (Avalonia.Controls.TopLevel.GetTopLevel(host) is not null)
        {
            host.Cursor = EditorPointers.Cached(ref cache, Pointer);
        }
    }
}
