using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Real focus after pasting a clipboard image into the stash window (G13, G17): the preview opens on the pasted item
/// with its name field focused and selected, typing replaces the name and Enter confirms, and Esc leaves focus on the
/// preview so keys act on that item.
/// </summary>
[TestClass]
public sealed class ClipboardPasteNameTests
{
    [TestMethod]
    public async Task CtrlVOfAPictureFocusesItsNameInEditSelectedSoTypingAndEnterRenamesIt()
    {
        using var shown = Open();
        await shown.OpenStash(shown.Picture("older.png"));
        TestClipboard.Put((TestClipboard.Png, File.ReadAllBytes(shown.Picture("pasted.png"))));

        TrayDesktop.Run(() =>
        {
            shown.Search.Focus();
            Press(shown.Search, Key.V, KeyModifiers.Control);
            Release(shown.Search, Key.V);
        });
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.Items.Count == 2 && shown.Import.Busy is null && shown.Preview.IsOpen));

        var expectedName = AutoName.Pasted(shown.Notices.Clock.GetLocalNow());
        TrayDesktop.Run(() =>
        {
            var pasted = shown.Listing.Items[0];
            Assert.AreEqual(expectedName, pasted.Name);
            Assert.AreEqual(pasted.Id, shown.Preview.Item?.Id);
            Assert.IsTrue(shown.Preview.EditingName);
            Assert.IsTrue(shown.NameBox.IsFocused, "the name field holds real keyboard focus");
            Assert.AreEqual(expectedName, shown.NameBox.SelectedText, "the whole auto name is selected so typing replaces it");

            Type(shown.NameBox, "reaction");
            shown.Window.UpdateLayout();
            Tap(shown.NameBox, Key.Enter);
        });

        await Eventually(() => TrayDesktop.Get(() => !shown.Preview.EditingName && shown.Preview.Item?.Name == "reaction"));
        TrayDesktop.Run(() =>
        {
            Assert.IsFalse(shown.Preview.EditingName);
            Assert.IsTrue(shown.Preview.IsOpen);
            Assert.IsTrue(shown.PreviewPicture.IsFocused, "focus returned to the preview after Enter");
        });
    }
}
