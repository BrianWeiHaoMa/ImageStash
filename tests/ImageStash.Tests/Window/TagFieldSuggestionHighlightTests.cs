using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// TagField suggestion highlight stability across background carrier-count refreshes (G17, G19).
/// </summary>
[TestClass]
public sealed class TagFieldSuggestionHighlightTests
{
    [TestMethod]
    public void CountRefreshPreservesKeyboardHighlightedSuggestionSoEnterCommitsIt()
    {
        ControlThread.Run(() =>
        {
            var field = new TagField();
            var box = field.GetVisualDescendants().OfType<TextBox>().Single();
            string? committed = null;
            field.Committed += text => committed = text;
            field.Show([], [new TagCount("cat", 2), new TagCount("car", 1)], []);
            box.Text = "ca";

            Press(box, Key.Down);
            Assert.AreEqual("cat", field.Chosen);

            // Background refresh changes counts and swaps suggestion order while user has "cat" highlighted.
            field.Show([], [new TagCount("car", 5), new TagCount("cat", 3)], []);

            CollectionAssert.AreEqual(new[] { "car", "cat" }, field.Suggestions.ToList());
            Assert.AreEqual("cat", field.Chosen, "keyboard highlight follows the chosen tag across count refreshes");

            Press(box, Key.Enter);
            Assert.AreEqual("cat", committed, "Enter commits the highlighted suggestion rather than raw prefix 'ca'");

            // Editing the box text still clears the highlight as intended.
            box.Text = "c";
            Assert.IsNull(field.Chosen);
            box.Text = "ca";
            Press(box, Key.Down);
            Assert.AreEqual("car", field.Chosen);
            box.Text = "cat";
            Assert.IsNull(field.Chosen);
        });
    }

    private static void Press(TextBox box, Key key) =>
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
}
