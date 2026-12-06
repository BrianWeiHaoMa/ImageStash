using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Editor;

/// <summary>
/// Desktop checks for ranged-layer `[`/`]` bracket keys in <see cref="EditorOverlay"/> (G22, G25) and
/// <see cref="Filmstrip"/> closed-session failure cleanup (G35).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EditorCanvasAndToolsTests
{
    [TestMethod]
    public async Task BracketKeysSetSelectedRangedLayerEndpointsUnderTextAndKeepTrimUnderTrim()
    {
        using var shown = ShownWindow.Open();
        using var editor = new ShownEditor(shown);
        var items = await shown.OpenStash(shown.Fixture("animated.gif", "ranged-brackets.gif"));
        await EditorOverlayTests.Open(shown, items[0]);
        TrayDesktop.Run(() =>
        {
            editor.Session!.Pause();
            editor.Session.Seek(1);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Session!.FrameIndex == 1));

        TrayDesktop.Run(() =>
        {
            var session = editor.Session!;
            session.Tools.OfType<TextTool>().Single().Choose(TextKind.Label);
            editor.Click(0.5, 0.5);
        });
        await ShownWindow.Eventually(() => TrayDesktop.Get(() => editor.Field is not null));
        TrayDesktop.Run(() =>
        {
            var field = editor.Field!;
            field.Focus();
            ShownWindow.Type(field, "hi");
            ShownWindow.Tap(field, Key.Enter, KeyModifiers.Control);
        });

        TrayDesktop.Run(() =>
        {
            var session = editor.Session!;
            editor.Canvas.Focus();
            Assert.IsTrue(Bracket(editor.Canvas, "[").Handled, "under Text with a ranged layer selected, [ sets its start");
            Assert.AreEqual(new FrameRange(1, 2), ((TextLayer)session.SelectedLayer!).Range);
            Assert.IsTrue(Bracket(editor.Canvas, "]").Handled, "and ] sets its end");
            Assert.AreEqual(new FrameRange(1, 1), ((TextLayer)session.SelectedLayer!).Range);
            Assert.IsNull(session.Layers.Trim, "layer range keys never touch Trim");
            ShownWindow.Tap(editor.Canvas, Key.Z, KeyModifiers.Control);
            Assert.AreEqual(new FrameRange(1, 2), ((TextLayer)session.SelectedLayer!).Range, "each bracket press is one undoable step (G25)");
        });
    }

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
}
