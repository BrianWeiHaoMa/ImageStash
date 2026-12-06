using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;
using PixelRect = ImageStash.Layers.PixelRect;
using PixelSize = ImageStash.Layers.PixelSize;
using Point = Avalonia.Point;
using Size = Avalonia.Size;

namespace ImageStash.Tests.Editor;

/// <summary>
/// Rotated text geometry/TextField placement under non-uniform Shrink (G21) and closed-session retention in
/// EditorCanvas and Filmstrip (G35).
/// </summary>
[TestClass]
public sealed class CanvasNonUniformShrinkAndRetentionTests
{
    [TestMethod]
    public void RotatedTextSelectionCornersAndTextFieldTransformMatchLayerComposerUnderOddDimensionShrink()
    {
        // 101x3 under Shrink.Half -> Output 51x2, so scaleX = 51/101 (~0.505) and scaleY = 2/3 (~0.667).
        var layers = List(new ShrinkLayer(Shrink.Half));
        var mapping = CanvasMapping.Of(101, 3, layers, new Size(400, 300), scaling: 1)!;
        Assert.AreEqual(new PixelSize(51, 2), mapping.Output);
        Assert.AreEqual(new PixelSize(101, 3), mapping.Composition);

        var text = new TextLayer(TextPreset.Label, "WIDE", "Segoe UI", 2, new Rgba(255, 255, 255, 255), Outline.Auto, new PixelRect(10, 0, 80, 2), 90, null);
        var bounds = new RectangleF(text.Box.X, text.Box.Y, text.Box.Width, text.Box.Height);
        var rotated = mapping.ToCanvasRotated(bounds, 90);

        // An 80-px wide box rotated 90 degrees spans 80 original Y pixels -> 80 * (2/3) = 53.333 canvas pixels vertically
        // (whereas rotating in canvas space with X-scale alone would give 80 * (51/101) = 40.396).
        var verticalSpan = Math.Abs(rotated.TopRight.Y - rotated.TopLeft.Y);
        Assert.AreEqual(80.0 * mapping.Box.Height / mapping.Composition.Height, verticalSpan, 1e-3,
            "rotated selection corners scale vertically by Y-scale after original-space rotation");

        // Corners match LayerGeometry.Handles mapped through ToCanvas.
        var handles = LayerGeometry.Handles(List(text, new ShrinkLayer(Shrink.Half)), 0, new PixelSize(101, 3));
        var tlHandle = mapping.ToCanvas(handles.Single(h => h.Handle == Handle.TopLeft).At.X, handles.Single(h => h.Handle == Handle.TopLeft).At.Y);
        var trHandle = mapping.ToCanvas(handles.Single(h => h.Handle == Handle.TopRight).At.X, handles.Single(h => h.Handle == Handle.TopRight).At.Y);
        var brHandle = mapping.ToCanvas(handles.Single(h => h.Handle == Handle.BottomRight).At.X, handles.Single(h => h.Handle == Handle.BottomRight).At.Y);
        var blHandle = mapping.ToCanvas(handles.Single(h => h.Handle == Handle.BottomLeft).At.X, handles.Single(h => h.Handle == Handle.BottomLeft).At.Y);
        AssertPointNear(tlHandle, rotated.TopLeft);
        AssertPointNear(trHandle, rotated.TopRight);
        AssertPointNear(brHandle, rotated.BottomRight);
        AssertPointNear(blHandle, rotated.BottomLeft);

        // TextFieldMatrix transforms all 4 local TextBox corners (sized at scaleX) to the exact same canvas corners.
        var place = mapping.ToCanvas(bounds);
        var scaleX = mapping.Box.Width / mapping.Composition.Width;
        var boxW = bounds.Width * scaleX;
        var boxH = bounds.Height * scaleX;
        var matrix = mapping.TextFieldMatrix(bounds, 90);
        Point LocalToCanvas(double u, double v) => new Point(u, v).Transform(matrix) + new Vector(place.X, place.Y);
        AssertPointNear(rotated.TopLeft, LocalToCanvas(0, 0));
        AssertPointNear(rotated.TopRight, LocalToCanvas(boxW, 0));
        AssertPointNear(rotated.BottomRight, LocalToCanvas(boxW, boxH));
        AssertPointNear(rotated.BottomLeft, LocalToCanvas(0, boxH));
    }

    [TestMethod]
    public async Task EditorCanvasAndFilmstripRetainNoClosedFailingSessionAndIgnoreLateCompositorFailures()
    {
        var canvasFailures = new List<Failure>();
        var filmstripFailures = new List<Failure>();
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var item = await stash.ImportFixture("still", "still.png");
        using var session1 = await Open(stash, item);
        using var session2 = await Open(stash, item);

        ControlThread.Run(() =>
        {
            var canvas = new EditorCanvas(canvasFailures.Add) { Width = 200, Height = 150 };
            canvas.Measure(new Size(200, 150));
            canvas.Arrange(new Rect(0, 0, 200, 150));
            var filmstrip = new Filmstrip(filmstripFailures.Add);

            var noLease = DispatchProxy.Create<IDrawingContextImpl, NoLeaseDrawingContextProxy>();
            var ctor = typeof(ImmediateDrawingContext).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(c => c.GetParameters().Length >= 1 && c.GetParameters()[0].ParameterType == typeof(IDrawingContextImpl));
            var context = (ImmediateDrawingContext)ctor.Invoke(ctor.GetParameters().Length == 2 ? [noLease, false] : [noLease]);

            canvas.Show(session1);
            filmstrip.Show(session1);
            var op1 = canvas.DrawOperation()!;
            var op1Late = canvas.DrawOperation()!;
            op1.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.HasCount(1, canvasFailures, "compositor failure is named once while open");

            // Close session1: late queued compositor failure must be ignored and must not re-assign/retain session1.
            canvas.Show(null);
            filmstrip.Show(null);
            op1Late.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.HasCount(1, canvasFailures, "a queued compositor failure from a closed session is ignored");
            AssertNoSessionReference(canvas, "EditorCanvas after Show(null) and late compositor failure");
            AssertNoSessionReference(filmstrip, "Filmstrip after Show(null)");

            // Reopen on session2: a late op from session1 must not suppress session2's own failure.
            canvas.Show(session2);
            op1Late.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.HasCount(1, canvasFailures, "stale session1 failure arriving after Show(session2) is ignored");

            var op2 = canvas.DrawOperation()!;
            op2.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.HasCount(2, canvasFailures, "session2's own failure is named once");

            canvas.Show(null);
            AssertNoSessionReference(canvas, "EditorCanvas after second Show(null)");
        });
    }

    private static void AssertNoSessionReference(object control, string context)
    {
        foreach (var field in control.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            Assert.IsFalse(field.GetValue(control) is EditorSession, $"{context}: field '{field.Name}' still holds an EditorSession (G35)");
        }
    }

    public class NoLeaseDrawingContextProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }

    private static void AssertPointNear(Point expected, Point actual)
    {
        Assert.AreEqual(expected.X, actual.X, 1e-3, $"X mismatch: expected {expected}, actual {actual}");
        Assert.AreEqual(expected.Y, actual.Y, 1e-3, $"Y mismatch: expected {expected}, actual {actual}");
    }
}
