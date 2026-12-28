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
        // The write this began is over before its folder goes.
        await keeper.Flush();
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

    [TestMethod]
    public async Task RefusedToggleBackToStartupModeStillCommunicatesSavedNextStartModeAcrossReopenAndClearsOnRetry()
    {
        // Direction 1: Started accelerated (On) -> saved Off -> held settings -> toggle On (refused) -> reopen -> retry -> restart.
        using (var scratch = new ScratchFolder())
        {
            var notices = new Notices(new SetClock());
            var load = Settings.Load(scratch.Path, ShortRetry);
            SettingsPage? active = null;
            var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, failure => App.SettingsWriteFailed(failure, notices, active));
            active = Page(keeper, load);

            active.SetHardwareAcceleration(false);
            await keeper.Flush();
            Assert.IsFalse(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);

            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                active.SetHardwareAcceleration(true);
                await keeper.Flush();
            }

            Assert.IsTrue(active.HardwareAcceleration, "visible pending intent stays On");
            Assert.IsNotNull(active.HardwareAccelerationLine, "saved Off still differs from startup On, so restart note stays visible (G32)");
            var warning = active.WarningOf(SettingsPage.HardwareAccelerationTitle);
            Assert.IsNotNull(warning, "row warning must explain the persisted next-start mode (G32, G35)");
            StringAssert.Contains(warning, "off");

            active.Close();
            var reopened = Page(keeper, load);
            active = reopened;
            Assert.IsTrue(reopened.HardwareAcceleration, "reopened page preserves visible pending intent");
            Assert.IsNotNull(reopened.WriteFailure, "reopened page still names the unsaved settings write");
            Assert.IsNotNull(reopened.HardwareAccelerationLine, "reopened page still shows restart note for persisted Off");
            StringAssert.Contains(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle), "off");
            Assert.IsFalse(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration, "restarting now really uses software mode");

            // Retry succeeds once the file is free.
            var retried = await keeper.Flush();
            Assert.IsTrue(retried.Succeeded, retried.Failure?.Sentence);
            Assert.IsTrue(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);
            Assert.IsNull(reopened.WriteFailure);
            Assert.IsNull(reopened.HardwareAccelerationLine);
            Assert.IsNull(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle));
            reopened.Close();
        }

        // Direction 2: Started software (Off) -> saved On -> held settings -> toggle Off (refused) -> reopen -> retry -> restart.
        using (var scratch = new ScratchFolder())
        {
            File.WriteAllText(scratch.File(Settings.FileName), """{"version":1,"hardwareAcceleration":false}""");
            var notices = new Notices(new SetClock());
            var load = Settings.Load(scratch.Path, ShortRetry);
            SettingsPage? active = null;
            var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, failure => App.SettingsWriteFailed(failure, notices, active));
            active = Page(keeper, load);

            active.SetHardwareAcceleration(true);
            await keeper.Flush();
            Assert.IsTrue(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);

            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                active.SetHardwareAcceleration(false);
                await keeper.Flush();
            }

            Assert.IsFalse(active.HardwareAcceleration, "visible pending intent stays Off");
            Assert.IsNotNull(active.HardwareAccelerationLine, "saved On still differs from startup Off, so restart note stays visible (G32)");
            StringAssert.Contains(active.WarningOf(SettingsPage.HardwareAccelerationTitle), "on");

            active.Close();
            var reopened = Page(keeper, load);
            active = reopened;
            Assert.IsFalse(reopened.HardwareAcceleration);
            Assert.IsNotNull(reopened.WriteFailure);
            Assert.IsNotNull(reopened.HardwareAccelerationLine);
            StringAssert.Contains(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle), "on");
            Assert.IsTrue(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration, "restarting now really uses accelerated mode");

            var retried = await keeper.Flush();
            Assert.IsTrue(retried.Succeeded, retried.Failure?.Sentence);
            Assert.IsFalse(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);
            Assert.IsNull(reopened.WriteFailure);
            Assert.IsNull(reopened.HardwareAccelerationLine);
            Assert.IsNull(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle));
            reopened.Close();
        }
    }

    [TestMethod]
    public async Task SameDirectionRefusedWritePreservesPendingIntentAndExplainsPersistedModeAcrossReopenAndRetry()
    {
        using var scratch = new ScratchFolder();
        var notices = new Notices(new SetClock());
        var load = Settings.Load(scratch.Path, ShortRetry);
        SettingsPage? active = null;
        var keeper = new SettingsKeeper(scratch.Path, load, ShortRetry, TimeSpan.Zero, failure => App.SettingsWriteFailed(failure, notices, active));
        active = Page(keeper, load);

        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            active.SetHardwareAcceleration(false);
            await keeper.Flush();
        }

        Assert.IsFalse(active.HardwareAcceleration);
        Assert.IsTrue(active.SavedHardwareAcceleration);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, active.HardwareAccelerationLine);
        StringAssert.Contains(active.WarningOf(SettingsPage.HardwareAccelerationTitle), "on");

        active.Close();
        var reopened = Page(keeper, load);
        active = reopened;
        Assert.IsFalse(reopened.HardwareAcceleration, "pending Off intent survives reopen");
        Assert.IsNotNull(reopened.WriteFailure);
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, reopened.HardwareAccelerationLine);
        StringAssert.Contains(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle), "on");

        // Another setting change retries and persists both settings.
        reopened.SetRecordPointer(false);
        await keeper.Flush();
        Assert.IsFalse(reopened.SavedHardwareAcceleration);
        Assert.IsFalse(Settings.Load(scratch.Path, ShortRetry).Settings.HardwareAcceleration);
        Assert.IsNull(reopened.WriteFailure);
        Assert.IsNull(reopened.WarningOf(SettingsPage.HardwareAccelerationTitle));
        Assert.AreEqual(SettingsPage.HardwareAccelerationRestartWords, reopened.HardwareAccelerationLine);
        reopened.Close();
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
