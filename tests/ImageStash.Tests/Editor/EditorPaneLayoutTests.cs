using System.Drawing;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Store;
using ImageStash.Tests.Support;
using LayerPixelPoint = ImageStash.Layers.PixelPoint;
using Size = Avalonia.Size;

namespace ImageStash.Tests.Editor;

/// <summary>
/// The editor's pane placement rule and below-docked colour picker (G20, G21, F8, L2): beside the picture where the
/// editor has room; below the picture (clear of it, never overlapping Save/Cancel, hiding the tool and option rows until
/// closed) for the colour picker in a flyout-sized or minimum-sized window; floating for All fonts…; and refitted
/// coordinates mapping accurately while open and after closing.
/// </summary>
[TestClass]
public sealed class EditorPaneLayoutTests
{
    private const double BesideCardWidth = EditorPane.ContentWidth + 2 * EditorPaneLayout.CardPadding;

    // Editor chrome heights at the flyout and minimum widths (head 54, foot 44, paste line 20; animated filmstrip 72).
    private const double HeadHeight = 54, FilmstripHeight = 72, FootAndPasteHeight = 64;

    // Compact two-column below-docked outline picker height (Auto/None + 120 square + 14 strip + padding).
    private const double TallestBelowCardHeight = 218;

    [TestMethod]
    public void ColourPickerDocksBesideWhenWideAndBelowAtFlyoutAndMinimumWidthsWhileAllFontsFloatsWhenNarrow()
    {
        var threshold = 2 * BesideCardWidth + EditorPaneLayout.DockGap;

        Assert.AreEqual(EditorPanePlace.Beside, EditorPaneLayout.Place(WindowSize.PinnedDefault.Width, BesideCardWidth, docksBelowWhenNarrow: true));
        Assert.AreEqual(EditorPanePlace.Beside, EditorPaneLayout.Place(threshold, BesideCardWidth, docksBelowWhenNarrow: true));
        Assert.AreEqual(EditorPanePlace.Below, EditorPaneLayout.Place(threshold - 1, BesideCardWidth, docksBelowWhenNarrow: true));
        Assert.AreEqual(EditorPanePlace.Below, EditorPaneLayout.Place(WindowSize.FlyoutDefault.Width, BesideCardWidth, docksBelowWhenNarrow: true));
        Assert.AreEqual(EditorPanePlace.Below, EditorPaneLayout.Place(WindowSize.Minimum.Width, BesideCardWidth, docksBelowWhenNarrow: true));

        Assert.AreEqual(EditorPanePlace.Beside, EditorPaneLayout.Place(WindowSize.PinnedDefault.Width, BesideCardWidth, docksBelowWhenNarrow: false));
        Assert.AreEqual(EditorPanePlace.Float, EditorPaneLayout.Place(WindowSize.FlyoutDefault.Width, BesideCardWidth, docksBelowWhenNarrow: false));
        Assert.AreEqual(EditorPanePlace.Float, EditorPaneLayout.Place(WindowSize.Minimum.Width, BesideCardWidth, docksBelowWhenNarrow: false));
    }

    [TestMethod]
    [DataRow(460, 640, 0, DisplayName = "flyout default, still")]
    [DataRow(460, 640, FilmstripHeight, DisplayName = "flyout default, animated")]
    [DataRow(458, 508, 0, DisplayName = "minimum size, still")]
    [DataRow(458, 508, FilmstripHeight, DisplayName = "minimum size, animated")]
    public void BelowDockedTallestPickerAndPictureFitInsideTheWindowWithoutOverlappingEachOtherOrTheFooter(
        double width, double height, double filmstripHeight)
    {
        var window = new Rect(0, 0, width, height);
        var footer = new Rect(0, height - FootAndPasteHeight, width, FootAndPasteHeight);

        var (picture, card) = EditorPaneLayout.BelowBounds(new Size(width, height), HeadHeight, filmstripHeight, FootAndPasteHeight, TallestBelowCardHeight);

        Assert.IsTrue(window.Contains(card), $"card {card} inside window {window}");
        Assert.IsTrue(window.Contains(picture), $"picture {picture} inside window {window}");
        var minPicture = filmstripHeight > 0 && height <= WindowSize.Minimum.Height ? 80 : 100;
        Assert.IsGreaterThanOrEqualTo(minPicture, picture.Height, $"picture has usable height ({picture.Height})");
        Assert.IsFalse(picture.Intersects(card), $"picture {picture} and card {card} do not overlap");
        Assert.IsFalse(card.Intersects(footer), $"card {card} and footer {footer} do not overlap");
    }

    [TestMethod]
    public void FloatingAllFontsCardStaysWhollyInsideTheWindowAtFlyoutAndMinimumSizes()
    {
        foreach (var size in new[] { WindowSize.FlyoutDefault, WindowSize.Minimum })
        {
            var window = new Rect(0, 0, size.Width, size.Height);
            var cardSize = new Size(BesideCardWidth, 380);
            var anchor = new Rect(180, size.Height - 140, 140, 32);

            var placed = EditorPaneLayout.FloatingBounds(new Size(size.Width, size.Height), cardSize, anchor);

            Assert.IsTrue(window.Contains(placed), $"floating card {placed} inside {window}");
        }
    }

    [TestMethod]
    public async Task RefittedPictureMapsPressesAndEyedropperToTheSameOriginalPixelsBeforeDuringAndAfterTheCard()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;
        var still = StillInTheEditor.Size;
        var (fullPicture, _) = EditorPaneLayout.BelowBounds(new Size(WindowSize.FlyoutDefault.Width, WindowSize.FlyoutDefault.Height), HeadHeight, 0, FootAndPasteHeight, 142);
        var (shrunkPicture, _) = EditorPaneLayout.BelowBounds(new Size(WindowSize.FlyoutDefault.Width, WindowSize.FlyoutDefault.Height), HeadHeight, 0, FootAndPasteHeight, TallestBelowCardHeight);

        var before = CanvasMapping.Of(still.Width, still.Height, session.ShownLayers, fullPicture.Size, 1)!;
        var during = CanvasMapping.Of(still.Width, still.Height, session.ShownLayers, shrunkPicture.Size, 1)!;
        var after = CanvasMapping.Of(still.Width, still.Height, session.ShownLayers, fullPicture.Size, 1)!;

        // A pixel at (20, 15) sampled through the refitted mapping and through the restored mapping lands on (20, 15) and reads the same colour.
        var onShrunk = during.ToCanvas(20.5f, 15.5f);
        var backDuring = during.ToOriginal(onShrunk);
        Assert.AreEqual(20.5f, backDuring.X, 0.01f);
        Assert.AreEqual(15.5f, backDuring.Y, 0.01f);
        var colorDuring = session.SampleColor(new LayerPixelPoint((int)MathF.Floor(backDuring.X), (int)MathF.Floor(backDuring.Y)));

        var onRestored = after.ToCanvas(20.5f, 15.5f);
        var backAfter = after.ToOriginal(onRestored);
        Assert.AreEqual(20.5f, backAfter.X, 0.01f);
        Assert.AreEqual(15.5f, backAfter.Y, 0.01f);
        Assert.AreEqual(before, after, "closing restores the exact fit");
        var colorAfter = session.SampleColor(new LayerPixelPoint((int)MathF.Floor(backAfter.X), (int)MathF.Floor(backAfter.Y)));
        Assert.AreEqual(colorDuring, colorAfter);
        Assert.IsNotNull(colorDuring);
    }

    [TestMethod]
    public async Task OpeningThePickerInANarrowOverlayDocksItBelowHidesToolAndOptionRowsAndRestoresThemOnClose()
    {
        using var editing = await StillInTheEditor.Open();
        var session = editing.Session;

        ControlThread.Run(() =>
        {
            var shown = EditorShown.Over(session);
            shown.Overlay.Width = WindowSize.FlyoutDefault.Width;
            shown.Overlay.Height = WindowSize.FlyoutDefault.Height;
            var pane = shown.Overlay.GetVisualDescendants().OfType<EditorPane>().Single();
            pane.Arrange(new Rect(0, 0, WindowSize.FlyoutDefault.Width, WindowSize.FlyoutDefault.Height));

            var toolsRow = (Control)shown.Button("Text").Parent!;
            var optionsRow = shown.Overlay.GetVisualDescendants().OfType<EditorOptions>().Single();
            shown.Click(OutlineSwatch.Called);
            Assert.IsTrue(pane.IsOpen, "outline picker opened");
            Assert.IsTrue(pane.IsDockedBelow, "docked below in a flyout-width editor");
            Assert.IsFalse(toolsRow.IsVisible, "tool row hidden while below-docked picker shows");
            Assert.IsFalse(optionsRow.IsVisible, "option row hidden while below-docked picker shows");
            Assert.AreEqual(EditorPointer.Cross, shown.Overlay.Canvas.Pointer, "canvas promises no move/resize while a card is open");

            // Widening moves the open picker beside the picture and brings the rows back.
            pane.Arrange(new Rect(0, 0, WindowSize.PinnedDefault.Width, WindowSize.PinnedDefault.Height));
            Assert.IsTrue(pane.IsDocked, "widened: docked beside the picture");
            Assert.IsFalse(pane.IsDockedBelow);
            Assert.IsTrue(toolsRow.IsVisible, "tool row back when docked beside");
            Assert.IsTrue(optionsRow.IsVisible, "option row back when docked beside");

            // Narrowing again docks below; closing restores the rows.
            pane.Arrange(new Rect(0, 0, WindowSize.Minimum.Width, WindowSize.Minimum.Height));
            Assert.IsTrue(pane.IsDockedBelow);
            pane.Hide();
            Assert.IsFalse(pane.IsOpen);
            Assert.IsTrue(toolsRow.IsVisible, "tool row restored on close");
            Assert.IsTrue(optionsRow.IsVisible, "option row restored on close");
        });
    }
}
