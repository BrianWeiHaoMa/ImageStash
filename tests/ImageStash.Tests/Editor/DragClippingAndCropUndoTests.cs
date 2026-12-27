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
    [DataRow(MarkKind.Pen)]
    [DataRow(MarkKind.Marker)]
    public async Task PenAndMarkerDragsTravellingOutsideBetweenEdgesLeaveInteriorUntouchedBeforeAndAfterSaveAsOneMark(MarkKind kind)
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        var draw = session.Drawing(kind);
        draw.Choose(ColorChoices.Red);
        draw.Choose(Thickness.Thin);
        var original = ImageStash.Tests.Support.MediaFixtures.FirstFrame(session.Edit.OriginalPath);
        var greyPixel = ImageStash.Tests.Support.SyntheticFrames.Pixel(original, 34, 20);

        session.DragThrough((4.5f, 10.5f), (4.5f, -4f), (68f, -4f), (68f, 40.5f), (50.5f, 40.5f));

        Assert.HasCount(1, session.Layers.Layers, "the gesture stays one mark layer");
        Assert.AreEqual(0, session.Selected);
        var composed = ImageStash.Tests.Support.Compositions.Compose(original, session.Layers).Frame;
        Assert.AreEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(composed, 34, 20), $"{kind} must not draw a connecting line across the picture interior");
        Assert.AreNotEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(composed, 4, 4), $"{kind} first run draws");
        Assert.AreNotEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(composed, 56, 40), $"{kind} second run draws");

        // Single selectable mark: clicking the empty interior selects nothing; clicking either run selects layer 0.
        session.HitTolerance = 0;
        session.Deselect();
        session.Click(34.5f, 20.5f);
        Assert.IsNull(session.Selected, "empty interior between disconnected runs must not hit");
        session.Click(4.5f, 5.5f);
        Assert.AreEqual(0, session.Selected, "clicking the first run selects the mark");
        session.Deselect();
        session.Click(56.5f, 40.5f);
        Assert.AreEqual(0, session.Selected, "clicking the second run selects the same mark");

        // Dragging moves both runs together without connecting them.
        session.DragThrough((56.5f, 40.5f), (54.5f, 42.5f));
        var moved = ImageStash.Tests.Support.Compositions.Compose(original, session.Layers).Frame;
        Assert.AreEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(moved, 32, 22), "moving keeps runs disconnected");
        Assert.AreNotEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(moved, 2, 6), "first run moved");
        Assert.AreNotEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(moved, 54, 42), "second run moved");

        // Save, reopen, and verify saved pixels and live single-mark reload.
        var savedLayers = session.Layers;
        var saved = await session.Save();
        Assert.AreEqual(EditEnding.Saved, saved.Ending, saved.Failure?.Sentence);
        var finished = ImageStash.Tests.Support.MediaFixtures.FirstFrame(saved.Item!.FilePath);
        Assert.AreEqual(greyPixel, ImageStash.Tests.Support.SyntheticFrames.Pixel(finished, 32, 22), "saved file leaves interior untouched");
        CollectionAssert.AreEqual(moved.Pixels, finished.Pixels, "saved pixels match canvas composition");

        using var reopened = await Open(editing.Stash, saved.Item);
        Assert.AreEqual(savedLayers, reopened.Layers, "multi-run mark round-trips through store");
        reopened.HitTolerance = 0;
        reopened.Click(2.5f, 6.5f);
        Assert.AreEqual(0, reopened.Selected);
        reopened.DeleteSelected();
        Assert.IsTrue(reopened.Layers.IsEmpty, "Del removes the entire multi-run mark");
        reopened.Undo();
        Assert.AreEqual(savedLayers, reopened.Layers, "Ctrl+Z restores the entire multi-run mark in one step");
    }

    [TestMethod]
    [DataRow(MarkKind.Pen)]
    [DataRow(MarkKind.Marker)]
    public async Task DragStartingOutsideAndReleasingOnIncludedEdgeDrawsAVisibleMark(MarkKind kind)
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        session.Drawing(kind);

        session.DragThrough((-10f, 10f), (0f, 10f));

        var mark = (DrawMarkLayer)session.Layers.Layers.Single();
        Assert.AreEqual(kind, mark.Kind);
        Assert.HasCount(1, mark.Runs);
        CollectionAssert.AreEqual(new[] { new PixelPoint(0, 10), new PixelPoint(0, 10) }, mark.Points.ToArray());
    }

    [TestMethod]
    public async Task CornerTouchingArrowDragFromOutsideAddsNoPhantomDiagonalMark()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        session.Drawing(MarkKind.Arrow);

        session.DragThrough((-10f, 10f), (10f, -10f));

        Assert.IsTrue(session.Layers.IsEmpty, "an outside arrow merely grazing corner (0,0) must not create a diagonal mark");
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
