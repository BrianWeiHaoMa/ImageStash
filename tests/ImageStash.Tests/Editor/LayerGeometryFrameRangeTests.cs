using System.Drawing;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// Frame-gated canvas hit-testing on animated clips (G22, G23, G26): invisible off-frame ranged layers never intercept
/// canvas clicks, hovers, handles, or double-clicks while filmstrip range bars stay interactive across all frames.
/// </summary>
[TestClass]
public sealed class LayerGeometryFrameRangeTests
{
    private static readonly Rgba Black = new(0, 0, 0, 255);

    [TestMethod]
    public async Task ClickingFrameOneOverAFrameZeroBlackBoxSelectsTheMarkBelowAndDelPreservesFrameZeroRedaction()
    {
        var mark = Box(1, 1, 6, 4);
        var blackBox = new HideLayer(new PixelRect(0, 0, 8, 6), HideKind.Black, new FrameRange(0, 0));
        using var clip = await AnimationInTheEditor.Open(
            stash => stash.ImportFixture("clip", "animated.gif"),
            List(mark, blackBox));
        var session = clip.Session;
        session.Pause();
        session.Seek(0);
        await Until(() => session.FrameIndex == 0, "frame 0 never shows");

        // On frame 0, the Black box is visible and sits on top of the mark.
        Assert.IsTrue(LayerGeometry.Hits(session.Layers, 1, new PointF(1, 1), 1, new PixelSize(8, 6), 0));
        Assert.AreEqual(1, LayerGeometry.TopmostAt(session.Layers, new PointF(1, 1), 1, new PixelSize(8, 6), 0));
        Assert.AreEqual(Handle.TopLeft, LayerGeometry.HandleAt(session.Layers, 1, new PointF(0, 0), 1, new PixelSize(8, 6), frameIndex: 0));

        // On frame 1, the frame-0 Black box is off-frame and must not intercept clicks or handles.
        session.Seek(1);
        await Until(() => session.FrameIndex == 1, "frame 1 never shows");
        Assert.IsFalse(LayerGeometry.Hits(session.Layers, 1, new PointF(1, 1), 1, new PixelSize(8, 6), 1));
        Assert.IsNull(LayerGeometry.HandleAt(session.Layers, 1, new PointF(0, 0), 1, new PixelSize(8, 6), frameIndex: 1));
        Assert.AreEqual(0, LayerGeometry.TopmostAt(session.Layers, new PointF(1, 1), 1, new PixelSize(8, 6), 1));

        session.Tool = session.Draw();
        session.Click(1, 1);
        Assert.AreEqual(0, session.Selected, "clicking on frame 1 selects the visible mark underneath");
        Assert.IsInstanceOfType<DrawMarkLayer>(session.SelectedLayer);

        session.DeleteSelected();
        Assert.HasCount(1, session.Layers.Layers, "only the visible mark was deleted");
        Assert.IsInstanceOfType<HideLayer>(session.Layers.Layers[0], "frame 0's Black box stays intact");

        var saved = await session.Save();
        Assert.AreEqual(EditEnding.Saved, saved.Ending, saved.Failure?.Sentence);
        var frames = MediaFixtures.Frames(saved.Item!.FilePath);
        Assert.IsTrue(Pixels(frames[0]).All(p => p == Black), "frame 0 remains fully redacted by the Black box (G23)");
    }

    [TestMethod]
    public async Task AnAlreadySelectedOffFrameLayerKeepsItsFilmstripBarDraggableWhileCanvasHandlesStayInactive()
    {
        var blackBox = new HideLayer(new PixelRect(1, 1, 4, 3), HideKind.Black, new FrameRange(0, 0));
        using var clip = await AnimationInTheEditor.Open(
            stash => stash.ImportFixture("clip", "animated.gif"),
            List(blackBox));
        var session = clip.Session;
        session.Pause();
        session.Seek(0);
        await Until(() => session.FrameIndex == 0, "frame 0 never shows");

        session.Tool = session.Hide();
        session.Click(2, 2);
        Assert.AreEqual(0, session.Selected, "selected while visible on frame 0");

        session.Seek(1);
        await Until(() => session.FrameIndex == 1, "frame 1 never shows");
        Assert.AreEqual(0, session.Selected, "selection stays across frames");
        Assert.AreEqual(new FrameRange(0, 0), session.SelectedRange, "filmstrip range bar stays reachable off-frame");
        Assert.IsNull(LayerGeometry.HandleAt(session.Layers, 0, new PointF(1, 1), 1, new PixelSize(8, 6), frameIndex: 1), "no canvas handle off-frame");

        // Dragging the filmstrip range bar end extends the off-frame layer's range across frames.
        session.DragBarEnd(RangeEnd.Last, 2);
        Assert.IsNull(((HideLayer)session.SelectedLayer!).Range, "dragging end to last frame restores whole-clip range");
        Assert.IsTrue(LayerGeometry.Hits(session.Layers, 0, new PointF(2, 2), 1, new PixelSize(8, 6), 1), "now visible and hittable on frame 1");
    }

    [TestMethod]
    public async Task DoubleClickOnFrameOneIgnoresOffFrameTextLayerAndEditsVisibleTextLayerBelow()
    {
        var allFrames = new TextLayer(TextPreset.Label, "below", "Segoe UI", 4, new Rgba(255, 255, 255, 255), Outline.Auto, new PixelRect(0, 0, 8, 6), 0, null);
        var frameZeroOnly = new TextLayer(TextPreset.Label, "top", "Segoe UI", 4, new Rgba(255, 255, 255, 255), Outline.Auto, new PixelRect(0, 0, 8, 6), 30, new FrameRange(0, 0));
        using var clip = await AnimationInTheEditor.Open(
            stash => stash.ImportFixture("clip", "animated.gif"),
            List(allFrames, frameZeroOnly));
        var session = clip.Session;
        session.Pause();
        session.Seek(1);
        await Until(() => session.FrameIndex == 1, "frame 1 never shows");

        session.DoubleClick(new PointF(3, 3));

        Assert.AreEqual(0, session.Selected, "double-click on frame 1 hits the visible text layer beneath");
        Assert.IsTrue(session.Typing);
    }

    private static IEnumerable<Rgba> Pixels(MediaFrame frame) =>
        Enumerable.Range(0, frame.Width * frame.Height).Select(i => new Rgba(frame.Pixels[i * 4 + 2], frame.Pixels[i * 4 + 1], frame.Pixels[i * 4], frame.Pixels[i * 4 + 3]));
}
