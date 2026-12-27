using System.Drawing;
using ImageStash.Layers;

namespace ImageStash.Editor;

/// <summary>
/// Hide (G23): a dragged rectangle becomes a layer that blurs what is under it, or with Black box covers it fully, and is
/// moved or resized later by the shared rules. A new hide is blurred until Black box is chosen,
/// and takes the style the option row shows as its drag begins: a selected hide's (G20).
/// </summary>
public sealed class HideTool : EditorTool
{
    internal HideTool(EditorSession session)
        : base(session)
    {
    }

    public override string Name => "Hide";

    // G23 promises nothing of a blur, so the words say only which style leaves nothing; the original keeps all of it.
    public override string Hint => Session.SelectedLayer is HideLayer
        ? "Drag to move or resize, elsewhere to hide. Black box leaves nothing."
        : "Drag over what to hide. Black box leaves nothing in the finished picture.";

    /// <summary>The style a new hide gets while no hide is selected.</summary>
    public HideKind Kind { get; private set; } = HideKind.Blur;

    /// <summary>The style the option row shows: the selected hide's, else <see cref="Kind"/>.</summary>
    public HideKind KindShown => OptionShown(layer => ((HideLayer)layer).Kind, Kind);

    /// <summary>Chooses Blur or Black box for the next hide, and for the selected one.</summary>
    public void Choose(HideKind kind) => ChooseOption(() => Kind = kind, layer => (HideLayer)layer with { Kind = kind });

    public override bool Owns(Layer layer) => layer is HideLayer;

    private protected override Layer? Drawn(PointF from, PointF to, IReadOnlyList<IReadOnlyList<PixelPoint>> visitedRuns)
    {
        var picture = LayerGeometry.Picture(Session.Layers, Session.OriginalSize);
        return DragClipping.Intersects(from, to, picture) ? new HideLayer(LayerGeometry.Covering(from, to, picture), KindShown, null) : null;
    }
}
