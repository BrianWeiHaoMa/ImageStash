using Avalonia.Controls;
using Avalonia.VisualTree;
using ImageStash.Files;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownSettings;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// The Settings page's transfers on the desktop: Move… beside Open folder waits, saying why, with the page disabled, and
/// the stash window then lists from the new folder (G30); Export stash… and Import stash… follow the stash location's
/// row, and the import's offer of a chosen file shows inside the page with no window of its own, its three buttons plain and
/// none the default, its Export current stash first… writing the stash and coming back to the offer, its Cancel changing
/// nothing (G32, G36, F4, F10).
/// </summary>
[TestClass]
public sealed class SettingsWindowTransferTests
{
    [TestMethod]
    public async Task MoveBesideOpenFolderWaitsSayingWhyWithThePageDisabledThenTheStashWindowListsFromTheNewFolder()
    {
        using var settings = new SettingsFolder();
        var dialogs = new PresetDialogs();
        var shown = ShownWindow.Open(dialogs: dialogs);
        var chosen = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "imagestash-move-check-" + Guid.NewGuid().ToString("N"))).FullName;
        SettingsWindow? window = null;
        try
        {
            await shown.OpenStash(shown.Picture("move check.png"));
            var old = TrayDesktop.Get(() => shown.Listing.Store!.Folder.Root);
            dialogs.PickedFolder = chosen;
            TransferredStash.CloseNotices(shown);
            // A notice whose Undo still stands, as a Delete's does: the Move waits for it (State: Move).
            var standing = TrayDesktop.Get(() => shown.Notices.Raise("Deleted “move check”.", "Undo", () => Task.FromResult(Outcome.Done)));
            var opened = window = TrayDesktop.Get(() => SettingsWindow.Open(settings.TitleBars, null, () => settings.Page(moving: shown.Moving)));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => opened.IsVisible));

            TrayDesktop.Run(() =>
            {
                var names = Named(opened);
                Assert.AreEqual(names.IndexOf("Open folder") + 1, names.IndexOf(SettingsPage.MoveWords), "Move… beside Open folder on the stash location's row (G32)");
                ShownWindow.RaiseClick((Button)Control(opened, SettingsPage.MoveWords));
            });
            const string waiting = "Waiting for the Undo of a notice before moving your stash…";
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => opened.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == waiting && text.IsEffectivelyVisible)));
            TrayDesktop.Run(() =>
            {
                Assert.IsFalse(Control(opened, SettingsPage.MoveWords).IsEffectivelyEnabled, "Move… disabled while it is asked");
                Assert.IsFalse(Control(opened, SettingsPage.AlsoCopyTitle).IsEffectivelyEnabled, "and every other control of the page");
                Assert.IsFalse(Control(opened, "Open folder").IsEffectivelyEnabled);
                Assert.AreEqual(old, ((TextBox)Control(opened, SettingsPage.StashFolderTitle)).Text, "the folder the Move started from (R9)");
                shown.Notices.Close(standing);
            });

            await ShownWindow.Eventually(() => TrayDesktop.Get(() => !opened.Page.MoveAsked));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled));
            TrayDesktop.Run(() =>
            {
                var said = string.Join(" | ", shown.Notices.Shown.Select(notice => notice.Text));
                Assert.AreEqual(Path.Combine(chosen, "move check.png"), shown.Listing.Items.Single().FilePath, true, "the stash window lists from the new folder (G30): " + said);
                Assert.IsTrue(Control(opened, SettingsPage.AlsoCopyTitle).IsEffectivelyEnabled, "the page takes changes again");
                Assert.IsTrue(opened.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == $"Moved your stash to {chosen}." && text.IsEffectivelyVisible));
            });
            Assert.IsFalse(Directory.Exists(old), "the old folder removed (G30)");
        }
        finally
        {
            if (window is not null)
            {
                TrayDesktop.Run(window.Close);
            }

            shown.Dispose();
            Directory.Delete(chosen, recursive: true);
        }
    }

    [TestMethod]
    public async Task ExportShowsItsBusyWordsInTheStashWindowsFooterAndClearsWhenDone()
    {
        using var settings = new SettingsFolder();
        var dialogs = new PresetDialogs();
        var shown = ShownWindow.Open(dialogs: dialogs);
        var archive = Path.Combine(Path.GetTempPath(), "imagestash-footer-export-" + Guid.NewGuid().ToString("N") + ".zip");
        SettingsWindow? window = null;
        try
        {
            await shown.OpenStash(shown.Picture("export check.png"));
            TransferredStash.CloseNotices(shown);
            dialogs.Saves = archive;
            var standing = TrayDesktop.Get(() => shown.Notices.Raise("Deleted “export check”.", "Undo", () => Task.FromResult(Outcome.Done)));
            var opened = window = TrayDesktop.Get(() => SettingsWindow.Open(settings.TitleBars, null, () => settings.Page(moving: shown.Moving, transferring: shown.Transferring)));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => opened.IsVisible));

            TrayDesktop.Run(() => ShownWindow.RaiseClick((Button)Control(opened, SettingsPage.ExportWords)));
            const string waiting = "Waiting for the Undo of a notice before exporting your stash…";
            await ShownWindow.Eventually(() => TrayDesktop.Get(() =>
                shown.Window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == waiting && text.IsEffectivelyVisible)));

            TrayDesktop.Run(() => shown.Notices.Close(standing));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => !shown.Transferring.Asked));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() =>
                !shown.Window.GetVisualDescendants().OfType<TextBlock>().Any(text => (text.Text ?? "").Contains("exporting your stash", StringComparison.OrdinalIgnoreCase) && text.IsEffectivelyVisible)));
            Assert.IsTrue(File.Exists(archive));
        }
        finally
        {
            if (window is not null)
            {
                TrayDesktop.Run(window.Close);
            }

            shown.Dispose();
            if (File.Exists(archive))
            {
                File.Delete(archive);
            }
        }
    }

    [TestMethod]
    public async Task ExportAndImportFollowTheStashLocationAndTheImportsOfferIsPartOfThePageWithNoWindowOfItsOwn()
    {
        using var settings = new SettingsFolder();
        var shown = ShownWindow.Open();
        SettingsWindow? window = null;
        string? archive = null;
        try
        {
            await shown.OpenStash(shown.Picture("offer check.png", 8, 6, (_, _) => SkiaSharp.SKColors.Red));
            TransferredStash.CloseNotices(shown);
            archive = await TransferredStash.ExportOf(shown, ("one", SkiaSharp.SKColors.Blue), ("two", SkiaSharp.SKColors.Green));
            settings.Dialogs.PickedFile = archive;
            var saved = settings.Dialogs.Saves = Path.Combine(Path.GetDirectoryName(archive)!, "before replacing.zip");
            var transferring = TrayDesktop.Get(() => new Transferring(shown.Listing, shown.Notices, shown.Settings, settings.Dialogs, new WindowsRecycleBin(), shown.Handoff,
                shown.OpenWith, shown.Moving, _ => Outcome.Done, TimeProvider.System, HeldFileRetry.Duration));
            var opened = window = TrayDesktop.Get(() => SettingsWindow.Open(settings.TitleBars, null, () => settings.Page(moving: shown.Moving, transferring: transferring)));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => opened.IsVisible));
            var windows = ProcessWindows.Visible();

            TrayDesktop.Run(() =>
            {
                var names = Named(opened);
                Assert.AreEqual(names.IndexOf(SettingsPage.MoveWords) + 1, names.IndexOf(SettingsPage.ExportWords), "Export stash… right after the stash location's row (G32)");
                Assert.AreEqual(names.IndexOf(SettingsPage.ExportWords) + 1, names.IndexOf(SettingsPage.ImportWords), "then Import stash…");
                Assert.IsFalse(Control(opened, SettingsPage.ConfirmImportWords).IsEffectivelyVisible, "no offer before a file is chosen");
                ShownWindow.RaiseClick((Button)Control(opened, SettingsPage.ImportWords));
            });
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => Control(opened, SettingsPage.ConfirmImportWords).IsEffectivelyVisible));

            Assert.AreEqual(windows, ProcessWindows.Visible(), "choosing the file and the offer change the count of the application's windows by nothing (F4)");
            TrayDesktop.Run(() =>
            {
                CollectionAssert.AreEqual(new[] { Transferring.ImportPickerTitle }, settings.Dialogs.FilePickers, "the one-file picker, once");
                var offer = opened.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text?.StartsWith("Replace your 1 item with the 2 items in export.zip?") == true);
                Assert.IsTrue(offer.IsEffectivelyVisible, "both counts and what it replaces, inside the page (G36, F4)");
                var importRow = Control(opened, SettingsPage.ImportWords).GetVisualAncestors().OfType<Grid>().First();
                Assert.IsTrue(offer.GetVisualAncestors().Contains(importRow), "under the Import row's words");
                var buttons = new[] { SettingsPage.ExportFirstWords, SettingsPage.ConfirmImportWords, SettingsPage.CancelImportWords }.Select(words => (Button)Control(opened, words)).ToList();
                Assert.IsTrue(buttons.All(button => button.IsEffectivelyVisible), "with Export current stash first…, Replace and Cancel");
                var row = (Panel)buttons[0].GetVisualParent()!;
                CollectionAssert.AreEqual(buttons, row.Children.ToList(), "in one row, Export current stash first… first, Replace, then Cancel");
                // F10: Replace is not the invited choice, by its look or by Enter.
                Assert.IsFalse(buttons.Any(button => button.Classes.Contains("accent") || button.IsDefault), "no accent and no default");
                Assert.IsFalse(buttons[1].IsFocused, "Replace not focused as the offer appears");
                Assert.AreEqual(StashState.Open, shown.Listing.State, "nothing replaced before the confirmation");
                ShownWindow.RaiseClick(buttons[0]);
            });
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => opened.Page.ExportLine == Transferring.ExportedWords(saved)), TimeSpan.FromSeconds(20));
            TrayDesktop.Run(() =>
            {
                Assert.AreEqual(1, StashImport.Summary(saved, HeldFileRetry.Duration).Value!.Items, "Export current stash first… wrote the stash");
                Assert.IsTrue(Control(opened, SettingsPage.ConfirmImportWords).IsEffectivelyVisible, "and came back to the offer");
                StringAssert.StartsWith(opened.Page.ImportOffer, "Replace your 1 item with the 2 items in export.zip?", "the same offer");
                Assert.AreEqual("offer check", shown.Listing.Items.Single().Name, "nothing replaced");
                ShownWindow.RaiseClick((Button)Control(opened, SettingsPage.CancelImportWords));
            });
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => !Control(opened, SettingsPage.ConfirmImportWords).IsEffectivelyVisible));
            TrayDesktop.Run(() => Assert.AreEqual("offer check", shown.Listing.Items.Single().Name, "its Cancel changed nothing"));
        }
        finally
        {
            if (window is not null)
            {
                TrayDesktop.Run(window.Close);
            }

            shown.Dispose();
            if (archive is not null)
            {
                Directory.Delete(Path.GetDirectoryName(archive)!, recursive: true);
            }
        }
    }
}
