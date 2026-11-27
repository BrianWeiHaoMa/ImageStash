using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownSettings;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Settings' Search looks in on the desktop (G32): one list named by its row's title, in the group "Search" right after
/// the shortcuts, offering The chosen scope first and Your whole stash, showing what the settings file holds, and a pick
/// in effect at once.
/// </summary>
[TestClass]
public sealed class SettingsWindowSearchTests
{
    [TestMethod]
    public async Task SearchLooksInShowsTheFilesChoiceAfterTheShortcutsAndAPickIsInEffectAtOnce()
    {
        using var settings = new SettingsFolder("""{"version":1,"searchLooksIn":"wholeStash"}""");
        TrayDesktop.UseProductTheme();
        var window = TrayDesktop.Get(() => SettingsWindow.Open(settings.TitleBars, null, () => settings.Page()));
        try
        {
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => window.IsVisible));
            TrayDesktop.Run(() =>
            {
                var looksIn = (ComboBox)Control(window, SettingsPage.SearchLooksInTitle);
                CollectionAssert.AreEqual(new[] { "The chosen scope first", "Your whole stash" }, looksIn.Items.OfType<ComboBoxItem>().Select(item => item.Content).ToList());
                Assert.AreEqual("Your whole stash", ((ComboBoxItem)looksIn.SelectedItem!).Content, "the file's choice shown");

                double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
                TextBlock Heading(string group) => window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == group);
                Assert.IsTrue(Top(Control(window, SettingsPage.StashClipboardImageTitle)) < Top(Heading("Search")) && Top(Heading("Search")) < Top(looksIn)
                    && Top(looksIn) < Top(Heading("Screenshots and recordings")), "its own group, after the shortcuts and before the capture options");

                looksIn.SelectedIndex = 0;

                Assert.AreEqual(SearchLooksIn.ChosenScopeFirst, settings.Keeper.Current.SearchLooksIn, "in effect at once (G32)");
                Assert.AreEqual("The chosen scope first", ((ComboBoxItem)looksIn.SelectedItem!).Content);
            });
        }
        finally
        {
            TrayDesktop.Run(window.Close);
        }
    }
}
