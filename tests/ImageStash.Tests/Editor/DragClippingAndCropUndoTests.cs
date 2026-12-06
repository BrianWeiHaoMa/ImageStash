using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// Outside-bounds Crop/Hide/Draw drag guards, freehand edge clipping, and Crop 1:1 undo/redo sync (G22, G23, G25).
/// </summary>
[TestClass]
public sealed class DragClippingAndCropUndoTests
{
    [TestMethod]
    public async Task OutsideBoundsDragsAddNoCropHideOrDrawLayerWhileSurroundHandleDragsStillWork()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;

        // Crop: drags wholly in top surround (caption band) or right surround add no crop.
        session.Tool = session.Crop();
        session.DragThrough((-5, -10), (40, -2));
        session.DragThrough((70, 5), (90, 40));
        Assert.IsTrue(session.Layers.IsEmpty, "outside-bounds crop drags add no crop layer");

        // Crop handle drag starting in surround still works (left handle at x=0, tolerance reaches x=-1).
        session.DragThrough((-1, 24), (10, 30));
        Assert.AreEqual(new PixelRect(11, 0, 53, 48), session.Layers.Crop?.Rect, "surround handle drag still resizes crop");

        // Hide: drag wholly outside adds no hide; drag starting outside, entering, then retreating outside adds no hide.
        session.Crop().Reset();
        session.Tool = session.Hide();
        session.DragThrough((-10, -8), (-2, -1));
        session.DragThrough((-10, 10), (20, 20), (-8, 12));
        Assert.IsTrue(session.Layers.IsEmpty, "outside hide drags add no hide layer");

        // Draw: Box, Arrow, Pen, Marker wholly outside add no mark layer.
        foreach (var kind in new[] { MarkKind.Box, MarkKind.Arrow, MarkKind.Pen, MarkKind.Marker })
        {
            session.Drawing(kind);
            session.DragThrough((-12, -10), (-4, -2));
            session.DragThrough((70, 10), (80, 30));
            Assert.IsTrue(session.Layers.IsEmpty, $"outside {kind} drag adds no mark layer");
        }
    }

    [TestMethod]
    public async Task FreehandPenAndMarkerStrokesClipCleanlyAtEdgesWithoutStampingBorderLines()
    {
        using var editing = await CatInTheEditor.Open();
        var session = editing.Session;

        // Pen exits right edge at (7, 2), wanders outside to (12, 5), and releases outside: no border line along x = 7.
        session.Drawing(MarkKind.Pen);
        session.DragThrough((3.5f, 2.5f), (12f, 2.5f), (12f, 5.5f));
        var exited = (DrawMarkLayer)session.Layers.Layers.Single();
        CollectionAssert.AreEqual(new[] { new PixelPoint(3, 2), new PixelPoint(7, 2) }, exited.Points.ToArray(),
            "exiting and moving outside stamps no border segment");

        // Pen starts outside (-5, 1), moves outside to (-5, 4), then enters to (3, 4): no border line along x = 0.
        session.Deselect();
        session.DragThrough((-5f, 1.5f), (-5f, 4.5f), (3.5f, 4.5f));
        var entered = (DrawMarkLayer)session.Layers.Layers[1];
        CollectionAssert.AreEqual(new[] { new PixelPoint(0, 4), new PixelPoint(3, 4) }, entered.Points.ToArray(),
            "moving outside before entering stamps no border segment");

        // Marker exits at (7, 1), moves outside down to y = 4, and re-enters at (3, 4): no intermediate (7, 2)/(7, 3) border points.
        session.Deselect();
        session.Drawing(MarkKind.Marker);
        session.DragThrough((3.5f, 1.5f), (12f, 1.5f), (12f, 2.5f), (12f, 3.5f), (12f, 4.5f), (3.5f, 4.5f));
        var reentered = (DrawMarkLayer)session.Layers.Layers[2];
        CollectionAssert.AreEqual(
            new[] { new PixelPoint(3, 1), new PixelPoint(7, 1), new PixelPoint(7, 4), new PixelPoint(3, 4) },
            reentered.Points.ToArray(),
            "re-entering clips at exit and entry without stamping intermediate border points");
    }

    [TestMethod]
    public async Task UndoingAndRedoingBetweenRectangularAndSquareCropSyncsOneToOneToggle()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        var crop = session.Crop();
        session.Tool = crop;

        // Rectangular 40x20 crop with 1:1 off.
        session.DragThrough((10, 10), (50, 30));
        Assert.AreEqual(new PixelRect(10, 10, 40, 20), session.Layers.Crop?.Rect);
        Assert.IsFalse(crop.Square);

        // Turn 1:1 on -> squares to 20x20.
        crop.ChooseSquare(true);
        Assert.AreEqual(new PixelRect(20, 10, 20, 20), session.Layers.Crop?.Rect);
        Assert.IsTrue(crop.Square);

        // Undo restores 40x20 AND unchecks 1:1.
        session.Undo();
        Assert.AreEqual(new PixelRect(10, 10, 40, 20), session.Layers.Crop?.Rect);
        Assert.IsFalse(crop.Square, "Undo of 1:1 restores 1:1 off");

        ControlThread.Run(() =>
        {
            var row = new CropOptionRow(crop);
            var toggle = row.GetLogicalDescendants().OfType<ToggleButton>().Single();
            Assert.IsFalse(toggle.IsChecked, "CropOptionRow reflects 1:1 off after Undo");

            session.Redo();
            row.Refresh();
            Assert.AreEqual(new PixelRect(20, 10, 20, 20), session.Layers.Crop?.Rect);
            Assert.IsTrue(crop.Square, "Redo restores 1:1 on");
            Assert.IsTrue(toggle.IsChecked, "CropOptionRow reflects 1:1 on after Redo");

            crop.Reset();
            row.Refresh();
            Assert.IsNull(session.Layers.Crop);
            Assert.IsFalse(crop.Square);
            Assert.IsFalse(toggle.IsChecked);

            session.Undo();
            row.Refresh();
            Assert.AreEqual(new PixelRect(20, 10, 20, 20), session.Layers.Crop?.Rect);
            Assert.IsTrue(crop.Square, "Undo of Reset restores 1:1 on");
            Assert.IsTrue(toggle.IsChecked);

            // Undoing an unrelated mark edit when 1:1 was toggled on an already-square crop keeps 1:1 on.
            crop.ChooseSquare(false);
            session.Drawing(MarkKind.Box);
            session.DragThrough((22, 12), (30, 20));
            session.Tool = crop;
            crop.ChooseSquare(true);
            session.Undo();
            row.Refresh();
            Assert.IsTrue(crop.Square, "Undo of an unrelated mark leaves 1:1 on when the crop did not change");
            Assert.IsTrue(toggle.IsChecked);
        });
    }
}
