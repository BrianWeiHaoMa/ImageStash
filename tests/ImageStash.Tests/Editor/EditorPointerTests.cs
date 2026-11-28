using System.Drawing;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// What the pointer over the editor's picture shows a press there would do (G20–G23): one rule shared with press so the
/// two never drift; hovering changes neither selection, layers, undo history nor a drag in progress; Text, Draw, Hide,
/// Crop and Trim each answer by their own gestures; Compare, a closed session, colour picking and an open card show the
/// cross; and the answer at a still point follows selection, tool and layer changes without moving.
/// </summary>
[TestClass]
public sealed class EditorPointerTests
{
    private static readonly PixelSize Still = StillInTheEditor.Size;

    [TestMethod]
    public async Task TextToolShowsMoveOverUnselectedAndSelectedTextResizeOverCornersHandOverTurnAndCrossOverCaptionBodyAndBarePicture()
    {
        var label = TextToolTests.Label("hello", 8, 12, 16);
        var bar = new CaptionBarLayer("top", "Segoe UI", 6, ColorChoices.Swatches[1], Outline.None);
        using var editing = await StillInTheEditor.Open(List(label, bar));
        var session = editing.Session;
        session.HitTolerance = 2;
        var labelMid = new PointF(label.Box.X + label.Box.Width / 2f, label.Box.Y + label.Box.Height / 2f);
        var band = LayerGeometry.Bounds(session.Layers, 1, Still)!.Value;
        var barMid = new PointF(band.X + band.Width / 2f, band.Y + band.Height / 2f);

        // Unselected: a press picks up a text layer, never a caption bar or bare picture.
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(labelMid), "unselected text moves when dragged (G21)");
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(barMid), "caption bar never moves (G21)");
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 42)), "bare picture adds text");

        // Selected text: corners resize diagonally, round handle turns, body moves, bare picture is cross.
        session.Click(labelMid.X, labelMid.Y);
        var handles = LayerGeometry.Handles(session.Layers, 0, Still);
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(HandlePoint(handles, Handle.TopLeft)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(HandlePoint(handles, Handle.TopRight)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(HandlePoint(handles, Handle.BottomLeft)));
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(HandlePoint(handles, Handle.BottomRight)));
        Assert.AreEqual(EditorPointer.Turn, session.PointerAt(HandlePoint(handles, Handle.Rotate)));
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(labelMid));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 42)));

        // Rotated text: corners turn their resize axis with the layer.
        var rotate = HandlePoint(handles, Handle.Rotate);
        var at45 = new PointF(labelMid.X + 20 * MathF.Sin(45 * MathF.PI / 180), labelMid.Y - 20 * MathF.Cos(45 * MathF.PI / 180));
        session.ShiftHeld = true;
        session.DragThrough((rotate.X, rotate.Y), (at45.X, at45.Y));
        session.ShiftHeld = false;
        Assert.AreEqual(45, ((TextLayer)session.SelectedLayer!).Rotation, 0.5);
        var turnedHandles = LayerGeometry.Handles(session.Layers, 0, Still);
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(HandlePoint(turnedHandles, Handle.TopLeft)), "top-left turned 45° lies vertical");
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(HandlePoint(turnedHandles, Handle.TopRight)), "top-right turned 45° lies horizontal");
        Assert.AreEqual(EditorPointer.Turn, session.PointerAt(HandlePoint(turnedHandles, Handle.Rotate)));

        // Selected caption bar: corners resize, body is cross (cannot move).
        session.Click(barMid.X, barMid.Y);
        Assert.IsInstanceOfType<CaptionBarLayer>(session.SelectedLayer);
        var barHandles = LayerGeometry.Handles(session.Layers, 1, Still);
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(HandlePoint(barHandles, Handle.TopLeft)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(HandlePoint(barHandles, Handle.TopRight)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(barMid), "selected caption bar body does not move");
    }

    [TestMethod]
    public async Task DrawAndHideShowCrossOverUnselectedMarksAndMoveOrResizeOverSelectedOnes()
    {
        var box = new DrawMarkLayer(MarkKind.Box, [], new PixelRect(10, 10, 20, 14), ColorChoices.Red, Thickness.Medium, null);
        var horizontalArrow = new DrawMarkLayer(MarkKind.Arrow, [new PixelPoint(8, 36), new PixelPoint(44, 36)], null, ColorChoices.Red, Thickness.Medium, null);
        var verticalArrow = new DrawMarkLayer(MarkKind.Arrow, [new PixelPoint(54, 8), new PixelPoint(54, 40)], null, ColorChoices.Red, Thickness.Medium, null);
        var hide = new HideLayer(new PixelRect(34, 12, 14, 12), HideKind.Blur, null);
        using var editing = await StillInTheEditor.Open(List(box, horizontalArrow, verticalArrow, hide));
        var session = editing.Session;
        session.HitTolerance = 2;

        // Draw: unselected marks show cross because dragging draws a new mark (G23).
        session.Tool = session.Draw();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(10, 17)), "unselected box ink draws a new mark");
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(26, 36)), "unselected arrow draws a new mark");

        // Selected box: corners resize, edge ink moves, empty middle draws.
        session.Click(10, 17);
        Assert.AreEqual(0, session.Selected);
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(new PointF(10, 10)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(new PointF(30, 10)));
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(10, 17)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(20, 17)), "inside hollow box draws a new mark");

        // Selected horizontal arrow: ends show horizontal resize, shaft shows move.
        session.Click(26, 36);
        Assert.AreEqual(1, session.Selected);
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(new PointF(8.5f, 36.5f)));
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(new PointF(44.5f, 36.5f)));
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(26, 36)));

        // Selected vertical arrow: ends show vertical resize.
        session.Click(54, 24);
        Assert.AreEqual(2, session.Selected);
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(new PointF(54.5f, 8.5f)));
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(new PointF(54.5f, 40.5f)));

        // Hide: unselected hide shows cross; selected hide shows corners resize and inside move.
        session.Tool = session.Hide();
        Assert.IsNull(session.Selected);
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(41, 18)), "unselected hide draws a new hide");
        session.Click(41, 18);
        Assert.AreEqual(3, session.Selected);
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(41, 18)));
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(new PointF(34, 12)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(new PointF(48, 12)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)));
    }

    [TestMethod]
    public async Task CropShowsMatchingHandlesAndMoveInsideAnActiveCropAndCrossOutsideOrWithoutACrop()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        session.HitTolerance = 2;
        session.Tool = session.Crop();

        // Without a crop, inside the whole picture draws a new crop; frame edges and corners still resize.
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(32, 24)), "no crop yet: drag draws one");
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(new PointF(0, 0)));
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(new PointF(32, 0)));
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(new PointF(64, 24)));

        // With a crop, inside moves, handles resize, outside draws a new crop.
        session.DragThrough((10, 8), (50, 40));
        Assert.AreEqual(new PixelRect(10, 8, 40, 32), session.Layers.Crop!.Rect);
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(30, 24)), "inside active crop moves it");
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(new PointF(10, 8)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(new PointF(50, 8)));
        Assert.AreEqual(EditorPointer.ResizeNeSw, session.PointerAt(new PointF(10, 40)));
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(new PointF(50, 40)));
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(new PointF(30, 8)));
        Assert.AreEqual(EditorPointer.ResizeVertical, session.PointerAt(new PointF(30, 40)));
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(new PointF(10, 24)));
        Assert.AreEqual(EditorPointer.ResizeHorizontal, session.PointerAt(new PointF(50, 24)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)), "outside crop draws a new one");
    }

    [TestMethod]
    public async Task TrimShowsCrossAndCompareOrClosedSessionAlwaysShowsCross()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var item = await stash.ImportFixture("clip", "animated.gif");
        var hide = new HideLayer(new PixelRect(1, 1, 2, 2), HideKind.Blur, null);
        using var session = await Open(stash, item, startOn: List(hide));
        session.HitTolerance = 0.5f;

        session.Tool = session.Trim();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)));

        session.Click(2, 2);
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(2, 2)));

        session.Compare = true;
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)), "Compare held promises no move");
        session.Compare = false;
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(2, 2)));

        session.Dispose();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)), "closed session promises nothing");
    }

    [TestMethod]
    public async Task AskingThePointerChangesNothingAndDoesNotInterruptADragInProgress()
    {
        var text = TextToolTests.Label("hi", 8, 10, 10);
        var hide = new HideLayer(new PixelRect(35, 25, 14, 12), HideKind.Blur, null);
        using var editing = await StillInTheEditor.Open(List(text, hide));
        var session = editing.Session;
        session.HitTolerance = 2;
        var before = session.Layers;

        // Hover across unselected text, hide, and bare picture.
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(new PointF(text.Box.X + 4, text.Box.Y + 4)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(42, 31)));
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(new PointF(2, 2)));
        Assert.IsNull(session.Selected, "hovering never selects");
        Assert.AreEqual(before, session.Layers, "hovering never changes layers");
        Assert.IsFalse(session.CanUndo, "hovering adds no undo step");

        // Mid-drag hover queries do not abandon the drag.
        session.Click(42, 31);
        session.Press(new PointF(42, 31));
        session.Drag(new PointF(46, 33));
        _ = session.PointerAt(new PointF(text.Box.X + 4, text.Box.Y + 4));
        _ = session.PointerAt(new PointF(2, 2));
        session.Drag(new PointF(50, 35));
        session.Release(new PointF(50, 35));
        Assert.AreEqual(new PixelRect(43, 29, 14, 12), ((HideLayer)session.Layers.Layers[1]).Rect, "drag completed uninterrupted");
        Assert.IsTrue(session.CanUndo);
    }

    [TestMethod]
    public async Task PointerAnswerAtAStillPointUpdatesWhenSelectionToolOrLayersChange()
    {
        var hide = new HideLayer(new PixelRect(20, 14, 18, 14), HideKind.Blur, null);
        using var editing = await StillInTheEditor.Open(List(hide));
        var session = editing.Session;
        session.HitTolerance = 2;
        var stillPoint = new PointF(29, 21);

        session.Tool = session.Hide();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(stillPoint), "before selecting");

        session.Click(stillPoint.X, stillPoint.Y);
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(stillPoint), "after selecting under the same point");

        session.Tool = session.Draw();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(stillPoint), "after switching tool");

        session.Click(stillPoint.X, stillPoint.Y);
        Assert.AreEqual(EditorPointer.Move, session.PointerAt(stillPoint));

        session.DeleteSelected();
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(stillPoint), "after deleting the layer under the pointer");
    }

    [TestMethod]
    public async Task BlankTextDraftDoesNotAdvertiseTurnResizeOrMoveBecauseAPressDismissesIt()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        session.HitTolerance = 2;

        // Newly added blank Meme: pressing anywhere closes the field and dismisses the draft, leaving no layer.
        session.Click(30, 15);
        Assert.IsTrue(session.Typing);
        var handles = LayerGeometry.Handles(session.Layers, 0, Still);
        var box = ((TextLayer)session.SelectedLayer!).Box;
        var body = new PointF(box.X + box.Width / 2f, box.Y + box.Height / 2f);
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(HandlePoint(handles, Handle.Rotate)), "blank draft round handle cannot be turned");
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(HandlePoint(handles, Handle.TopLeft)), "blank draft corner cannot be resized");
        Assert.AreEqual(EditorPointer.Cross, session.PointerAt(body), "blank draft body cannot be moved");
        Assert.IsTrue(session.Typing && session.Layers.Layers.Count == 1, "hovering left the blank draft untouched");

        // Once letters are typed, a press commits the text and can act on its handles/body.
        session.SetTypedText("hi");
        var letteredHandles = LayerGeometry.Handles(session.Layers, 0, Still);
        Assert.AreEqual(EditorPointer.Turn, session.PointerAt(HandlePoint(letteredHandles, Handle.Rotate)));
        Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(HandlePoint(letteredHandles, Handle.TopLeft)));
    }

    private static PointF HandlePoint(IReadOnlyList<(Handle Handle, PointF At)> handles, Handle kind) =>
        handles.Single(each => each.Handle == kind).At;
}
