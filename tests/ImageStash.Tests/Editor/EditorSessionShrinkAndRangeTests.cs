using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Tests.Support;
using SkiaSharp;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// Eyedropper sampling under Shrink (G21, G24) and `[`/`]` ranged-layer endpoint keys on animated clips (G22, G25).
/// </summary>
[TestClass]
public sealed class EditorSessionShrinkAndRangeTests
{
    [TestMethod]
    public async Task SampleColorUnderShrinkHalfAndThreeQuarterMatchesDownsampledOutputOnAlternatingGrid()
    {
        var checker = CheckerboardPng(16, 16);
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var item = await stash.ImportPicture("checker", "checker.png", checker);
        using var session = await Open(stash, item);

        Assert.AreEqual(new Rgba(0, 0, 0, 255), session.SampleColor(new PixelPoint(0, 0)), "full size samples black pixel");
        Assert.AreEqual(new Rgba(255, 255, 255, 255), session.SampleColor(new PixelPoint(1, 0)), "full size samples white pixel");

        // Under Shrink.Half, a 16x16 alternating black/white grid linearly resamples to ~#808080 (never pure black or white).
        session.Shrink = Shrink.Half;
        var halfSample = session.SampleColor(new PixelPoint(4, 4));
        Assert.IsNotNull(halfSample);
        var halfRendered = RenderedPixel(session.Frame, session.ShownLayers, 2, 2);
        Assert.AreEqual(halfRendered, halfSample.Value, "SampleColor matches the linearly resampled Shrink.Half output");
        Assert.IsTrue(halfSample.Value.R is >= 120 and <= 136 && halfSample.Value.G == halfSample.Value.R && halfSample.Value.B == halfSample.Value.R,
            $"expected mid-grey under Shrink.Half, got {halfSample.Value}");

        // Under Shrink.ThreeQuarter (16x16 -> 12x12), fractional pointer position maps to exact output column (1.1 -> col 0, not 1).
        session.Shrink = Shrink.ThreeQuarter;
        var tqSample = session.SampleColor(new PixelPoint(5, 5));
        Assert.IsNotNull(tqSample);
        var tqOut = (int)Math.Floor((5 + 0.5) * 12 / 16.0);
        Assert.AreEqual(RenderedPixel(session.Frame, session.ShownLayers, tqOut, tqOut), tqSample.Value, "SampleColor matches Shrink.ThreeQuarter output");
        Assert.AreEqual(RenderedPixel(session.Frame, session.ShownLayers, 0, 0), session.SampleColorAt(new System.Drawing.PointF(1.1f, 0.2f)),
            "fractional pointer at x=1.1 under 16->12 Shrink.ThreeQuarter samples output column 0, not neighbor 1");

        // With a CropLayer and CaptionBarLayer under Shrink.Half, sampling works on both caption band and cropped area.
        var layers = List(
            new CropLayer(new PixelRect(2, 2, 12, 12)),
            new CaptionBarLayer("hi", "Segoe UI", 4, new Rgba(0, 0, 0, 255), Outline.None),
            new ShrinkLayer(Shrink.Half));
        using var cropped = await Open(stash, item, startOn: layers);
        Assert.AreEqual(new Rgba(255, 255, 255, 255), cropped.SampleColor(new PixelPoint(2, -6)), "caption band under Shrink.Half");
        var croppedSample = cropped.SampleColor(new PixelPoint(4, 4));
        Assert.IsNotNull(croppedSample);
        Assert.IsTrue(croppedSample.Value.R is >= 120 and <= 136, $"cropped picture under Shrink.Half resamples to grey, got {croppedSample.Value}");
        Assert.IsNull(cropped.SampleColor(new PixelPoint(0, 0)), "outside crop returns null");
    }

    [TestMethod]
    public async Task BracketKeysSetSelectedRangedLayerEndpointsAsUndoableStepsWithoutBreakingTrimOrTextTyping()
    {
        var label = new TextLayer(TextPreset.Label, "hi", "Segoe UI", 4, new Rgba(255, 255, 255, 255), Outline.Auto, new PixelRect(0, 0, 6, 5), 0, null);
        var hide = new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null);
        var bar = new CaptionBarLayer("cap", "Segoe UI", 4, new Rgba(0, 0, 0, 255), Outline.None);
        using var clip = await AnimationInTheEditor.Open(
            stash => stash.ImportFixture("clip", "animated.gif"),
            List(label, hide, bar));
        var session = clip.Session;
        session.Pause();
        session.Seek(1);
        await Until(() => session.FrameIndex == 1, "frame 1 never shows");

        // Route check: outside a text field [ and ] route to TrimStartHere/TrimEndHere; inside a text field they return None.
        Assert.AreEqual(EditorKeyAction.TrimStartHere, EditorKeys.Route(Key.OemOpenBrackets, KeyModifiers.None, inTextField: false, selected: true, "["));
        Assert.AreEqual(EditorKeyAction.TrimEndHere, EditorKeys.Route(Key.OemCloseBrackets, KeyModifiers.None, inTextField: false, selected: true, "]"));
        Assert.AreEqual(EditorKeyAction.None, EditorKeys.Route(Key.OemOpenBrackets, KeyModifiers.None, inTextField: true, selected: true, "["));
        Assert.AreEqual(EditorKeyAction.None, EditorKeys.Route(Key.OemCloseBrackets, KeyModifiers.None, inTextField: true, selected: true, "]"));

        // Nothing selected under Text: SelectedRange is null and SetRangeEndAtPlayhead is a no-op.
        Assert.IsNull(session.SelectedRange);
        session.SetRangeEndAtPlayhead(RangeEnd.First);
        Assert.IsNull(session.Layers.Trim);
        Assert.IsFalse(session.CanUndo);

        // Caption bar selected: has no range, so SelectedRange is null and SetRangeEndAtPlayhead is a no-op.
        session.Select(2);
        Assert.IsNull(session.SelectedRange, "caption bar has no range");
        session.SetRangeEndAtPlayhead(RangeEnd.First);
        Assert.IsFalse(session.CanUndo);

        // Selected Text layer under TextTool: [ sets start, ] sets end, each as one undoable step.
        session.Select(0);
        Assert.AreEqual(new FrameRange(0, 2), session.SelectedRange);
        session.SetRangeEndAtPlayhead(RangeEnd.First);
        Assert.AreEqual(new FrameRange(1, 2), ((TextLayer)session.SelectedLayer!).Range);
        session.SetRangeEndAtPlayhead(RangeEnd.Last);
        Assert.AreEqual(new FrameRange(1, 1), ((TextLayer)session.SelectedLayer!).Range);
        session.Undo();
        Assert.AreEqual(new FrameRange(1, 2), ((TextLayer)session.SelectedLayer!).Range, "each key is one undoable step (G25)");

        // Selected Hide layer under HideTool: [ sets start without touching Trim.
        session.Select(1);
        session.SetRangeEndAtPlayhead(RangeEnd.First);
        Assert.AreEqual(new FrameRange(1, 2), ((HideLayer)session.SelectedLayer!).Range);
        Assert.IsNull(session.Layers.Trim, "layer range keys never touch Trim");

        // Under TrimTool, EndAtPlayhead still sets the Trim range (G25).
        session.Tool = session.Trim();
        session.Trim().EndAtPlayhead(RangeEnd.First);
        Assert.AreEqual(new FrameRange(1, 2), session.Layers.Trim?.Range, "TrimTool keeps [ for trim start");

        // Verify crossing past the other end is a no-op on a selected ranged layer, and full range clears to null.
        session.Select(1);
        session.Seek(0);
        await Until(() => session.FrameIndex == 0, "frame 0 never shows");
        var before = session.Layers;
        session.SetRangeEndAtPlayhead(RangeEnd.Last);
        Assert.AreEqual(before, session.Layers, "setting end before start is a no-op");
        session.SetRangeEndAtPlayhead(RangeEnd.First);
        Assert.IsNull(((HideLayer)session.SelectedLayer!).Range, "restoring full clip clears explicit range to null");
    }

    private static Rgba RenderedPixel(MediaFrame frame, LayerList layers, int x, int y)
    {
        var size = LayerComposer.OutputSize(frame.Width, frame.Height, layers);
        using var surface = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(surface))
        {
            canvas.Clear(SKColors.Transparent);
            var composed = LayerComposer.Compose(canvas, frame, layers, 0, "checker");
            Assert.IsTrue(composed.Succeeded, composed.Failure?.Sentence);
        }

        var c = surface.GetPixel(x, y);
        return new Rgba(c.Red, c.Green, c.Blue, c.Alpha);
    }

    private static byte[] CheckerboardPng(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = (x + y) % 2 == 0 ? (byte)0 : (byte)255;
                var at = (y * width + x) * 4;
                pixels[at] = value;
                pixels[at + 1] = value;
                pixels[at + 2] = value;
                pixels[at + 3] = 255;
            }
        }

        var encoded = PngEncoder.Encode(new MediaFrame(width, height, 0, pixels), "checker");
        Assert.IsTrue(encoded.Succeeded, encoded.Failure?.Sentence);
        return encoded.Value!;
    }
}
