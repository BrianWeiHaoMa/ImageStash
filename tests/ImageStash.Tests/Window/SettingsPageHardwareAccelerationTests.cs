using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Settings' Hardware acceleration (G32): sits in Appearance and startup, on by default, written through the keeper,
/// and shows a quiet restart note under its row whenever the saved choice differs from the mode this run started with,
/// including across closing and reopening Settings within the same run.
/// </summary>
[TestClass]
public sealed class SettingsPageHardwareAccelerationTests
{
    private const string Executable = @"C:\Apps\ImageStash\ImageStash.Windows.exe";
    private const string DefaultStash = @"C:\Users\someone\AppData\Local\ImageStash\stash";
    private static readonly TimeSpan ShortRetry = TimeSpan.FromMilliseconds(300);
    private static readonly TestLocations Locations = new(DefaultStash, @"C:\Users\someone\AppData\Local\ImageStash");

    [TestMethod]
    public async Task TogglingOffShowsRestartNoteAndWritesFalseAndTogglingBackClearsIt()
    {
        using var scratch = new ScratchFolder();
        var load = Settings.Load(scratch.Path, ShortRetry);
        var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, _ => { });
        var page = Page(keeper, load);
        var changes = 0;
        page.Changed += () => changes++;

        var row = page.Rows.Single(r => r.Title == SettingsPage.HardwareAccelerationTitle);
        Assert.AreEqual("Appearance and startup", row.Group);
        Assert.IsFalse(string.IsNullOrWhiteSpace(row.Description));
        Assert.IsTrue(page.HardwareAcceleration);
        Assert.IsNull(page.HardwareAccelerationLine);

        page.SetHardwareAcceleration(false);

        Assert.IsFalse(page.HardwareAcceleration);
        Assert.IsFalse(keeper.Current.HardwareAcceleration);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, page.HardwareAccelerationLine);
        Assert.AreEqual(1, changes);
        await keeper.Flush();
        Assert.IsFalse(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);

        // Reopening Settings in the same run compares against the startup load, so the restart note stays visible.
        var reopened = Page(keeper, load);
        Assert.IsFalse(reopened.HardwareAcceleration);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, reopened.HardwareAccelerationLine);

        reopened.SetHardwareAcceleration(true);

        Assert.IsTrue(reopened.HardwareAcceleration);
        Assert.IsNull(reopened.HardwareAccelerationLine);
        await keeper.Flush();
        Assert.IsTrue(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);
    }

    [TestMethod]
    public async Task StartingWithHardwareAccelerationOffShowsNoNoteUntilToggledOn()
    {
        using var scratch = new ScratchFolder();
        File.WriteAllText(scratch.File(Settings.FileName), """{"version":1,"hardwareAcceleration":false}""");
        var load = Settings.Load(scratch.Path, ShortRetry);
        var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, _ => { });
        var page = Page(keeper, load);

        Assert.IsFalse(page.HardwareAcceleration);
        Assert.IsNull(page.HardwareAccelerationLine, "matches the software mode this run started with");

        page.SetHardwareAcceleration(true);

        Assert.IsTrue(page.HardwareAcceleration);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, page.HardwareAccelerationLine);
        await keeper.Flush();
        Assert.IsTrue(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);

        page.SetHardwareAcceleration(false);

        Assert.IsFalse(page.HardwareAcceleration);
        Assert.IsNull(page.HardwareAccelerationLine, "matches startup mode again");
    }

    [TestMethod]
    public async Task ARefusedWriteIsNamedAtTheTopWhileKeepingTheToggledChoiceAndRestartNote()
    {
        using var scratch = new ScratchFolder();
        var notices = new Notices(new SetClock());
        var load = Settings.Load(scratch.Path, ShortRetry);
        SettingsPage? page = null;
        var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, failure => App.SettingsWriteFailed(failure, notices, page));
        page = Page(keeper, load);

        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            page.SetHardwareAcceleration(false);
            await keeper.Flush();
        }

        Assert.AreEqual(("Save settings", Settings.FileName), (page.WriteFailure?.Action, page.WriteFailure?.Subject));
        Assert.IsFalse(page.HardwareAcceleration);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, page.HardwareAccelerationLine);
    }

    [TestMethod]
    public void WhileTheStartCouldNotReadSettingsTogglingShowsNoRestartNote()
    {
        using var scratch = new ScratchFolder();
        File.WriteAllText(scratch.File(Settings.FileName), """{"version":1,"theme":""");
        var load = Settings.Load(scratch.Path, ShortRetry);
        Assert.IsFalse(load.AsSaved);
        var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, _ => { });
        var page = Page(keeper, load);

        page.SetHardwareAcceleration(false);

        Assert.IsFalse(page.HardwareAcceleration);
        Assert.IsNull(page.HardwareAccelerationLine, "nothing is saved when settings could not be read, so restarting will not apply the change (G35)");
    }

    private static SettingsPage Page(SettingsKeeper keeper, SettingsLoad load)
    {
        var dialogs = new RecordingDialogs();
        var moving = MovingStash.NeverOpened(keeper, dialogs);
        return new(keeper, load, new GlobalShortcuts(keeper, GlobalShortcuts.Bindings(() => { }, () => { }, () => { }, () => { }), new RecordingShortcuts(), _ => { }, action => action()),
            Locations, new RecordingStartWithWindows(), dialogs, moving, MovingStash.NeverOpenedTransfers(keeper, dialogs, moving),
            new ThumbnailSizing(keeper), new Listing(_ => { }, () => keeper.Current.SearchLooksIn), _ => { }, Executable);
    }
}
