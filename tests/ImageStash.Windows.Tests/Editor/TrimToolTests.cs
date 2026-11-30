using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Editor;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Windows.Tests.Support;
using SkiaSharp;

namespace ImageStash.Windows.Tests.Editor;

/// <summary>
/// Trim and the time ranges as the window draws and drives them (G20, G21, G22, G24, G25, F3): Trim
/// third on the tool row of an animation; at the window's minimum its row, wrapped, with play and pause, the position,
/// the kept range, Reset, Cancel, the size and Save inside the window; a drag of the left handle on the filmstrip changing
/// the trim, the row's words and the size chip, the frame cut away dimmed and the handles drawn under Trim alone; Reset
/// and the hint standing still as the position moves on and the kept range changes; the
/// selected label's bar over the filmstrip under Text, its start dragged; Space, Right and Del under Trim; the saved GIF
/// holding the kept frames at their own timing with the label in its frame only.
/// </summary>
[TestClass]
public sealed class TrimToolTests
{
    [TestMethod]
    public async Task AtTheMinimumTrimsRowFitsAndADragOfTheLeftHandleChangesTheTrimTheWordsTheSizeAndDimsTheFrameCutAway()
    {
        using var shown = ShownWindow.Open();
        var handle = AppliedLook.SelectionMark(shown);
        using var editor = new ShownEditor(shown);
        // Frames of many colours, so the saved file's size, and the size chip with it, follows the frames kept.
        var item = (await shown.OpenStash(Clip(shown, "trimmed", (x, y, frame) => ((byte)(x * 7 + y * 3 + frame * 50), (byte)(x * y + frame * 90), (byte)(y * 11 - x + frame * 30))))).Single();
        TrayDesktop.Run(() =>
        {
            shown.Window.Width = 1;
            shown.Window.Height = 1;
        });
        await EditorOverlayTests.Open(shown, item);
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.TimelineComplete && editor.Filmstrip.Cells.Count == 3));
        TrayDesktop.Run(() =>
        {
            CollectionAssert.AreEqual(new[] { "Text", "Crop", "Trim", "Hide", "Draw" }, editor.Tools(), "Trim third, on an animation (G20)");
            editor.Choose("Trim");
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Texts().Contains("Keeps 0:00.0 – 0:00.6 · 0.6 s of 0.6 s")));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !editor.Size().EndsWith("…", StringComparison.Ordinal)));
        var sizeBefore = TrayDesktop.Get(editor.Size);
        TrayDesktop.Run(() =>
        {
            shown.Window.UpdateLayout();
            WindowMinimum.AssertAt(shown.Window.Bounds.Size, "the window at its minimum");
            var words = editor.Overlay.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
            var position = words.Single(text => (text.Text ?? "").EndsWith(" / 0:00.6", StringComparison.Ordinal));
            var kept = words.Single(text => text.Text == "Keeps 0:00.0 – 0:00.6 · 0.6 s of 0.6 s");
            var hint = words.Single(text => text.Text == "Drag the handles; [ and ] set the start and end here");
            Assert.IsFalse(editor.Shows("Reset"), "Reset absent while there is no trim to reset (G22)");
            foreach (var control in new Control[] { editor.Button(editor.Shows("Pause") ? "Pause" : "Play"), position, kept, hint, editor.Button("Cancel"), editor.Button(EditorOverlay.OutputSize), editor.Button("Save") })
            {
                TextOptionRowTests.AssertInside(shown, control, $"{(control as TextBlock)?.Text ?? Avalonia.Automation.AutomationProperties.GetName(control)} at the minimum (G20, G21)");
            }

            Assert.IsGreaterThan(0.0, hint.TranslatePoint(default, kept)!.Value.Y, "the gesture hint is on its own line below the kept range");
        });
        var before = await RenderedWindow.Of(shown);

        TrayDesktop.Run(() => editor.DragOnStrip(editor.Edge(0), editor.Edge(1)));

        TrayDesktop.Run(() =>
        {
            Assert.AreEqual(new LayerList([new TrimLayer(new FrameRange(1, 2))]), editor.Session!.Layers, "the trim on the original's frames (G22)");
            shown.Window.UpdateLayout();
            TextOptionRowTests.AssertInside(shown, editor.Button("Reset"), "Reset at the minimum once there is a trim to reset (G20, G22)");
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Texts().Contains("Keeps 0:00.1 – 0:00.6 · 0.5 s of 0.6 s")));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Size() != sizeBefore && !editor.Size().EndsWith("…", StringComparison.Ordinal)));
        TrayDesktop.Run(() => StringAssert.StartsWith(editor.Size(), "160 × 120 · ", "the size chip follows the kept frames (G24)"));
        var after = await RenderedWindow.Of(shown);
        var strip = TrayDesktop.Get(editor.FilmstripInRendering);
        var s = after.Scaling;
        var middle = (int)(strip.Y + (Filmstrip.LaneHeight + Filmstrip.CellsHeight / 2) * s);
        var (first, second, end) = TrayDesktop.Get(() => (editor.Filmstrip.CellLeft(0), editor.Filmstrip.CellLeft(1), editor.Filmstrip.CellRight(2)));
        var (inFirst, inSecond) = ((int)(strip.X + (first + (second - first) / 3) * s), (int)(strip.X + (second + (end - second) / 6) * s));
        Assert.AreNotEqual(before.At(inFirst, middle), after.At(inFirst, middle), "the first frame dimmed once the trim cuts it away (G22)");
        Assert.AreEqual(before.At(inSecond, middle), after.At(inSecond, middle), "the second frame, kept, as it was");
        Assert.Contains(handle, after.Colors(strip.X + second * s - 4, middle - 4, 8, 8), "the left handle at the kept frames' start");
        Assert.Contains(handle, after.Colors(strip.X + end * s - 8, middle - 4, 8, 8), "the right handle at their end");

        TrayDesktop.Run(() => editor.Choose("Text"));
        var underText = await RenderedWindow.Of(shown);
        Assert.AreEqual(strip, TrayDesktop.Get(editor.FilmstripInRendering), "the strip stays in place when the tool changes");
        Assert.DoesNotContain(handle, underText.Colors(strip.X + second * s - 4, middle - 4, 8, 8), "the handles are Trim's");
        Assert.AreEqual(after.At(inFirst, middle), underText.At(inFirst, middle), "the frame cut away stays dimmed under every tool");
    }

    [TestMethod]
    public async Task ResetAndTheHintStayPutWhileThePositionMovesOnAndADragChangesTheKeptRange()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var item = (await shown.OpenStash(Clip(shown, "steady", (_, _, frame) => ((byte)(frame * 100), 0, 0)))).Single();
        // Wide enough for Reset and the readings to be on one line.
        TrayDesktop.Run(() => shown.Window.Width = 1000);
        await EditorOverlayTests.Open(shown, item);
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.TimelineComplete && editor.Filmstrip.Cells.Count == 3));
        TrayDesktop.Run(() =>
        {
            editor.Choose("Trim");
            if (editor.Session!.Playing)
            {
                editor.Session.TogglePlaying();
            }
        });
        var places = new List<(Point? Reset, Point Hint)>();
        // The frames start at 0:00.0, 0:00.1 and 0:00.3: digits a face may draw at several widths.
        foreach (var (frame, at) in new[] { (0, "0:00.0"), (1, "0:00.1"), (2, "0:00.3") })
        {
            TrayDesktop.Run(() => editor.Session!.Seek(frame));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Texts().Contains($"{at} / 0:00.6")));
            places.Add(TrayDesktop.Get(() => RowPlaces(shown, editor)));
        }

        Assert.IsTrue(places.All(place => place.Reset is null), "Reset absent while there is no trim to reset (G22)");
        TrayDesktop.Run(() => editor.DragOnStrip(editor.Edge(0), editor.Edge(1)));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Texts().Contains("Keeps 0:00.1 – 0:00.6 · 0.5 s of 0.6 s")));
        var trimmed = places.Count;
        foreach (var (frame, at) in new[] { (1, "0:00.1"), (2, "0:00.3") })
        {
            TrayDesktop.Run(() => editor.Session!.Seek(frame));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Texts().Contains($"{at} / 0:00.6")));
            places.Add(TrayDesktop.Get(() => RowPlaces(shown, editor)));
        }

        TrayDesktop.Run(() =>
        {
            var kept = editor.Overlay.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && (text.Text ?? "").StartsWith("Keeps ", StringComparison.Ordinal));
            var reset = editor.Button("Reset").TranslatePoint(default, kept)!.Value;
            Assert.IsGreaterThanOrEqualTo(kept.Bounds.Width, reset.X, "Reset after the kept range");
            Assert.IsLessThan(kept.Bounds.Height, reset.Y, "on its line, so a wider reading would move it");
        });
        for (var i = 1; i < places.Count; i++)
        {
            Assert.AreEqual(places[0].Hint, places[i].Hint, $"the hint where it came in, reading {i} (G22)");
            Assert.AreEqual(i < trimmed ? null : places[trimmed].Reset, places[i].Reset, $"Reset where it came in once there was a trim, reading {i} (G22)");
        }
    }

    [TestMethod]
    public async Task TheSelectedLabelsBarShowsUnderTextItsStartDragsAndTheTrimmedClipSavesItsKeptFramesAtTheirTimingWithTheLabelInItsFrameOnly()
    {
        using var shown = ShownWindow.Open();
        var handle = AppliedLook.SelectionMark(shown);
        using var editor = new ShownEditor(shown);
        // Flat red, green and blue frames, so the label's white letters are the only white.
        var item = (await shown.OpenStash(Clip(shown, "label clip", (_, _, frame) => frame switch { 0 => (0, 0, 255), 1 => (0, 255, 0), _ => (255, 0, 0) }))).Single();
        await EditorOverlayTests.Open(shown, item);
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.TimelineComplete && editor.Filmstrip.Cells.Count == 3));
        TrayDesktop.Run(() =>
        {
            editor.Choose("Label");
            editor.Click(0.3, 0.3);
            ShownWindow.Type(editor.Field!, "W");
            ShownWindow.Tap(editor.Field!, Key.Enter, KeyModifiers.Control);
            Assert.AreEqual(new FrameRange(0, 2), editor.Session!.SelectedRange, "the whole clip by default (G22)");
        });
        var labelled = await RenderedWindow.Of(shown);
        var strip = TrayDesktop.Get(editor.FilmstripInRendering);
        var s = labelled.Scaling;
        Assert.Contains(handle, labelled.Colors(strip.X, strip.Y + 1 * s, 4 * s, (Filmstrip.LaneHeight - 2) * s), "the bar's start in the lane over the first frame");

        TrayDesktop.Run(() => editor.DragOnStrip(editor.Edge(0, inLane: true), editor.Edge(2, inLane: true)));

        TrayDesktop.Run(() => Assert.AreEqual(new FrameRange(2, 2), ((TextLayer)editor.Session!.SelectedLayer!).Range, "its start dragged to the last frame"));
        var ranged = await RenderedWindow.Of(shown);
        var third = TrayDesktop.Get(() => editor.Filmstrip.CellLeft(2));
        Assert.DoesNotContain(handle, ranged.Colors(strip.X, strip.Y + 1 * s, 4 * s, (Filmstrip.LaneHeight - 2) * s), "no bar over the first frame now");
        Assert.Contains(handle, ranged.Colors(strip.X + third * s, strip.Y + 1 * s, 4 * s, (Filmstrip.LaneHeight - 2) * s), "its start at the third");

        TrayDesktop.Run(() =>
        {
            editor.Choose("Trim");
            editor.DragOnStrip(editor.Edge(0), editor.Edge(1));
            Assert.AreEqual(new FrameRange(2, 2), ((TextLayer)editor.Session!.Layers.Layers[0]).Range, "a trim moved later does not move it (G22)");
            Assert.IsFalse(editor.Session.Playing, "dragging a Trim handle pauses on that frame");
            editor.Canvas.Focus();
            ShownWindow.Press(editor.Canvas, Key.Space);
            ShownWindow.Release(editor.Canvas, Key.Space);
            Assert.IsTrue(editor.Session.Playing, "Space plays under Trim (G25)");
            ShownWindow.Press(editor.Canvas, Key.Space);
            ShownWindow.Release(editor.Canvas, Key.Space);
            Assert.IsFalse(editor.Session.Playing, "Space pauses under Trim (G25)");
        });
        var paused = TrayDesktop.Get(() => editor.Session!.FrameIndex);
        TrayDesktop.Run(() => ShownWindow.Press(editor.Canvas, paused == 2 ? Key.Left : Key.Right));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.FrameIndex == (paused == 2 ? 1 : paused + 1)));
        TrayDesktop.Run(() =>
        {
            ShownWindow.Press(editor.Canvas, Key.Delete);
            Assert.HasCount(2, editor.Session!.Layers.Layers, "Del under Trim removes neither the label nor the trim");
        });

        TrayDesktop.Run(() => ShownWindow.Press(editor.Canvas, Key.S, KeyModifiers.Control));
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.Editing.IsOpen));
        await TrayDesktop.Get(() => shown.Listing.Settle());

        var saved = TrayDesktop.Get(() => shown.Listing.Items.Single());
        Assert.IsTrue(saved.FilePath.EndsWith(".gif", StringComparison.Ordinal), saved.FilePath);
        Assert.AreEqual(new MediaFacts(ImageFormat.Gif, 160, 120, true, 2, 500), saved.Facts, "two frames lasting 500 ms (G19)");
        var frames = CaptureDesk.Frames(saved.FilePath);
        CollectionAssert.AreEqual(new[] { 200, 300 }, frames.Select(frame => frame.DurationMs).ToList(), "the kept frames at their own timing, delays of 20 and 30 cs (F3)");
        Assert.IsEmpty(White(frames[0]), "the first kept frame without the label ranged on the next");
        Assert.IsNotEmpty(White(frames[1]), "the second with its white letters");
        var folder = TrayDesktop.Get(() => shown.Listing.Store!.Folder);
        Assert.HasCount(3, CaptureDesk.Frames(folder.InOriginals("label clip.gif")), "the frame cut away still in the original (G22)");
    }

    /// <summary>
    /// A GIF of three 160 × 120 frames lasting 100, 200 and 300 ms, each pixel's blue, green and red from
    /// <paramref name="colorAt"/>, written by the product's encoder into the check's folder.
    /// </summary>
    [TestMethod]
    public async Task TheBracketKeysSetTheTrimUnderTrimAloneAndInALayersTextTypeTheirCharacter()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var items = await shown.OpenStash(shown.Fixture("animated.gif", "brackets.gif"));
        await EditorOverlayTests.Open(shown, items[0]);
        TrayDesktop.Run(() =>
        {
            editor.Session!.Pause();
            editor.Session.Seek(1);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.FrameIndex == 1));

        TrayDesktop.Run(() =>
        {
            editor.Canvas.Focus();
            Assert.IsFalse(Bracket(editor.Canvas, "[").Handled, "under Text the key is not the editor's");
            Assert.IsTrue(editor.Session!.Layers.IsEmpty, "and sets no trim");
            editor.Click(0.5, 0.5);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Field is not null));
        TrayDesktop.Run(() =>
        {
            var field = editor.Field!;
            field.Focus();
            Assert.IsFalse(Bracket(field, "[").Handled, "in a layer's text the key is the field's");
            Assert.IsFalse(Bracket(field, "]").Handled);
            ShownWindow.Type(field, "[]");
            StringAssert.EndsWith(field.Text, "[]", "and types its character");
            Assert.IsNull(editor.Session!.Layers.Trim, "no trim set from inside the field");
            ShownWindow.Tap(field, Key.Enter, KeyModifiers.Control);
        });

        TrayDesktop.Run(() =>
        {
            var session = editor.Session!;
            editor.Choose("Trim");
            editor.Canvas.Focus();
            Assert.IsTrue(Bracket(editor.Canvas, "[").Handled, "under Trim [ is the editor's");
            Assert.AreEqual(new FrameRange(1, 2), session.Layers.Trim?.Range, "the kept frames start at the frame showing (G25)");
            Assert.IsTrue(Bracket(editor.Canvas, "]").Handled);
            Assert.AreEqual(new FrameRange(1, 1), session.Layers.Trim?.Range, "and end there");
            ShownWindow.Tap(editor.Canvas, Key.Z, KeyModifiers.Control);
            Assert.AreEqual(new FrameRange(1, 2), session.Layers.Trim?.Range, "each key one step");
        });
    }

    /// <summary>The key typing <paramref name="symbol"/> pressed on <paramref name="target"/>, as Windows reports it to the editor.</summary>
    private static KeyEventArgs Bracket(Control target, string symbol)
    {
        var pressed = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = symbol == "[" ? Key.OemOpenBrackets : Key.OemCloseBrackets,
            KeySymbol = symbol,
            Source = target,
        };
        target.RaiseEvent(pressed);
        return pressed;
    }

    private static string Clip(ShownWindow shown, string name, Func<int, int, int, (byte B, byte G, byte R)> colorAt)
    {
        var path = Path.ChangeExtension(shown.Picture(name + ".png", 1, 1, (_, _) => SKColors.Black), ".gif");
        var encoder = GifEncoder.Open(path, 160, 120, name, HeldFileRetry.Duration).Value!;
        for (var frame = 0; frame < 3; frame++)
        {
            var pixels = new byte[160 * 120 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var (b, g, r) = colorAt(i / 4 % 160, i / 4 / 160, frame);
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (b, g, r, 255);
            }

            Assert.IsTrue(encoder.Append(new MediaFrame(160, 120, 0, pixels), new[] { 0L, 100, 300 }[frame]).Succeeded);
        }

        Assert.IsTrue(encoder.Stop(600).Succeeded);
        return path;
    }

    /// <summary>Where Reset, null while it is absent, and the hint after it stand in the editor, laid out afresh.</summary>
    private static (Point? Reset, Point Hint) RowPlaces(ShownWindow shown, ShownEditor editor)
    {
        shown.Window.UpdateLayout();
        var hint = editor.Overlay.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == "Drag the handles; [ and ] set the start and end here");
        return (editor.Shows("Reset") ? editor.Button("Reset").TranslatePoint(default, editor.Overlay)!.Value : null, hint.TranslatePoint(default, editor.Overlay)!.Value);
    }

    /// <summary>The pixels of <paramref name="frame"/> that are white, as the label's letters are.</summary>
    private static List<int> White(MediaFrame frame) =>
        Enumerable.Range(0, frame.Width * frame.Height).Where(i => frame.Pixels[i * 4] == 255 && frame.Pixels[i * 4 + 1] == 255 && frame.Pixels[i * 4 + 2] == 255).ToList();
}
