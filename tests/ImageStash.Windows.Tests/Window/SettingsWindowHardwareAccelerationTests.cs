using Avalonia.Controls;
using Avalonia.VisualTree;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownSettings;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// Settings' Hardware acceleration on the desktop (G32): one switch named by its row's title under Appearance and
/// startup, on by default, showing the restart note under its row whenever the saved choice differs from the mode this
/// run started with, including after closing and reopening the page, and hiding it once toggled back.
/// </summary>
[TestClass]
public sealed class SettingsWindowHardwareAccelerationTests
{
    [TestMethod]
    public async Task TogglingHardwareAccelerationOffShowsTheRestartNoteAcrossReopenAndTogglingBackHidesIt()
    {
        using var settings = new SettingsFolder();
        TrayDesktop.UseProductTheme();
        var window = TrayDesktop.Get(() => SettingsWindow.Open(null, () => settings.Page()));
        SettingsWindow? reopened = null;
        try
        {
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => window.IsVisible));
            TrayDesktop.Run(() =>
            {
                var toggle = (ToggleSwitch)Control(window, SettingsPage.HardwareAccelerationTitle);
                Assert.IsTrue(toggle.IsChecked, "on by default (G32)");
                Assert.IsFalse(RestartNoteVisible(window), "no restart note while matching startup mode");

                toggle.IsChecked = false;

                Assert.IsFalse(settings.Keeper.Current.HardwareAcceleration);
                Assert.IsTrue(RestartNoteVisible(window), "restart note shown when differing from startup mode");
                var note = window.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.IsEffectivelyVisible && text.Text == SettingsPage.HardwareAccelerationRestartWords);
                note.BringIntoView();
                window.UpdateLayout();
                Assert.IsLessThanOrEqualTo(note.Bounds.Width + 0.5, note.TextLayout.Width, "restart note wraps without clipping");
            });
            await ShownWindow.Eventually(() => !settings.Keeper.HasPendingWrite);

            TrayDesktop.Run(window.Close);
            reopened = TrayDesktop.Get(() => SettingsWindow.Open(null, () => settings.Page()));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => reopened.IsVisible));
            TrayDesktop.Run(() =>
            {
                var toggle = (ToggleSwitch)Control(reopened, SettingsPage.HardwareAccelerationTitle);
                Assert.IsFalse(toggle.IsChecked);
                Assert.IsTrue(RestartNoteVisible(reopened), "reopening in the same run still shows the restart note");

                toggle.IsChecked = true;

                Assert.IsTrue(settings.Keeper.Current.HardwareAcceleration);
                Assert.IsFalse(RestartNoteVisible(reopened), "cleared once matching startup mode again");
            });
        }
        finally
        {
            TrayDesktop.Run(() =>
            {
                window.Close();
                reopened?.Close();
            });
        }
    }

    [TestMethod]
    public async Task StartingWithHardwareAccelerationOffHidesTheNoteUntilToggledOn()
    {
        using var settings = new SettingsFolder("""{"version":1,"hardwareAcceleration":false}""");
        TrayDesktop.UseProductTheme();
        var window = TrayDesktop.Get(() => SettingsWindow.Open(null, () => settings.Page()));
        try
        {
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => window.IsVisible));
            TrayDesktop.Run(() =>
            {
                var toggle = (ToggleSwitch)Control(window, SettingsPage.HardwareAccelerationTitle);
                Assert.IsFalse(toggle.IsChecked);
                Assert.IsFalse(RestartNoteVisible(window));

                toggle.IsChecked = true;

                Assert.IsTrue(settings.Keeper.Current.HardwareAcceleration);
                Assert.IsTrue(RestartNoteVisible(window));

                toggle.IsChecked = false;

                Assert.IsFalse(settings.Keeper.Current.HardwareAcceleration);
                Assert.IsFalse(RestartNoteVisible(window));
            });
        }
        finally
        {
            TrayDesktop.Run(window.Close);
        }
    }

    [TestMethod]
    public async Task RefusedHardwareAccelerationToggleBackToStartupModeShowsRestartNoteAndSavedModeWarningAcrossReopenAndClearsOnRetry()
    {
        using var settings = new SettingsFolder(retry: TimeSpan.FromMilliseconds(300), quiet: TimeSpan.Zero);
        TrayDesktop.UseProductTheme();
        var window = TrayDesktop.Get(() => SettingsWindow.Open(null, () => settings.Page()));
        SettingsWindow? reopened = null;
        try
        {
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => window.IsVisible));
            TrayDesktop.Run(() => ((ToggleSwitch)Control(window, SettingsPage.HardwareAccelerationTitle)).IsChecked = false);
            await ShownWindow.Eventually(() => !settings.Keeper.HasPendingWrite && !settings.Keeper.Saved.HardwareAcceleration);

            using (new FileStream(settings.SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                TrayDesktop.Run(() => ((ToggleSwitch)Control(window, SettingsPage.HardwareAccelerationTitle)).IsChecked = true);
                await settings.Keeper.Flush().WaitAsync(TimeSpan.FromSeconds(10));
            }

            await ShownWindow.Eventually(() => TrayDesktop.Get(() => WarningUnder(window, SettingsPage.HardwareAccelerationTitle) is not null));
            TrayDesktop.Run(() =>
            {
                Assert.IsTrue(((ToggleSwitch)Control(window, SettingsPage.HardwareAccelerationTitle)).IsChecked, "visible pending intent stays On");
                Assert.IsTrue(RestartNoteVisible(window), "persisted Off differs from startup On, so restart note stays visible (G32)");
                StringAssert.Contains(WarningUnder(window, SettingsPage.HardwareAccelerationTitle), "off");
            });

            TrayDesktop.Run(window.Close);
            reopened = TrayDesktop.Get(() => SettingsWindow.Open(null, () => settings.Page()));
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => reopened.IsVisible));
            TrayDesktop.Run(() =>
            {
                Assert.IsTrue(((ToggleSwitch)Control(reopened, SettingsPage.HardwareAccelerationTitle)).IsChecked);
                Assert.IsTrue(RestartNoteVisible(reopened));
                StringAssert.Contains(WarningUnder(reopened, SettingsPage.HardwareAccelerationTitle), "off");
            });

            Assert.IsTrue((await settings.Keeper.Flush().WaitAsync(TimeSpan.FromSeconds(10))).Succeeded);
            await ShownWindow.Eventually(() => TrayDesktop.Get(() => !RestartNoteVisible(reopened) && WarningUnder(reopened, SettingsPage.HardwareAccelerationTitle) is null));
        }
        finally
        {
            TrayDesktop.Run(() =>
            {
                window.Close();
                reopened?.Close();
            });
        }
    }

    private static bool RestartNoteVisible(SettingsWindow window) =>
        window.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsEffectivelyVisible && text.Text == SettingsPage.HardwareAccelerationRestartWords);
}
