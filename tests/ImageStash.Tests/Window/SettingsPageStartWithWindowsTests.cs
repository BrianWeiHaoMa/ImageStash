using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="SettingsPage.SetStartWithWindows"/> persistence ordering and serialization (F1, G28, G32, G35):
/// disabling writes <c>StartWithWindows = false</c> to <c>settings.json</c> before calling
/// <see cref="IStartWithWindows.Clear"/>, leaves <c>Clear</c> uncalled when persistence is refused, and serializes
/// rapid toggles in order.
/// </summary>
[TestClass]
public sealed class SettingsPageStartWithWindowsTests
{
    private const string Executable = @"C:\Apps\ImageStash\ImageStash.Windows.exe";
    private static readonly TimeSpan ShortRetry = TimeSpan.FromMilliseconds(300);

    private static SettingsKeeper Keeper(ScratchFolder scratch) =>
        new(scratch.Path, Settings.Load(scratch.Path, ShortRetry), ShortRetry, TimeSpan.FromSeconds(30), _ => { });

    private static Settings Saved(ScratchFolder scratch) => Settings.Load(scratch.Path, ShortRetry).Settings;

    private static SettingsPage Page(SettingsKeeper keeper, IStartWithWindows run, Notices? notices = null)
    {
        var shortcuts = new GlobalShortcuts(keeper, GlobalShortcuts.Bindings(() => { }, () => { }, () => { }, () => { }), new RecordingShortcuts(), _ => { }, action => action());
        var dialogs = new RecordingDialogs();
        var moving = MovingStash.NeverOpened(keeper, dialogs);
        var transferring = MovingStash.NeverOpenedTransfers(keeper, dialogs, moving);
        return new SettingsPage(keeper, new SettingsLoad(keeper.Current, null, AsSaved: true), shortcuts, new TestLocations(@"C:\Default\stash", @"C:\Default"), run, dialogs,
            moving, transferring, new ThumbnailSizing(keeper), new Listing(_ => { }), _ => { }, Executable, notices);
    }

    [TestMethod]
    public async Task DisablingStartWithWindowsPersistsFalseBeforeClearingRunEntry()
    {
        using var scratch = new ScratchFolder();
        var keeper = Keeper(scratch);
        bool? savedWhenClearRan = null;
        var run = new ObservingStartWithWindows(() => savedWhenClearRan = Saved(scratch).StartWithWindows);
        var page = Page(keeper, run);

        var outcome = await page.SetStartWithWindows(false);

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.IsFalse(savedWhenClearRan, "settings.json already holds StartWithWindows = false before Clear() runs");
        CollectionAssert.AreEqual(new[] { "clear" }, run.Calls);
    }

    [TestMethod]
    public async Task DisablingStartWithWindowsLeavesClearUncalledWhenPersistenceIsRefused()
    {
        using var scratch = new ScratchFolder();
        var keeper = Keeper(scratch);
        var run = new RecordingStartWithWindows();
        var page = Page(keeper, run);

        Outcome outcome;
        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = await page.SetStartWithWindows(false);
        }

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsEmpty(run.Calls, "Clear() must not run when settings.json persistence fails");
        Assert.IsTrue(page.StartWithWindows, "Current stays true when ChangeNow is refused");
        Assert.AreEqual(outcome.Failure!.Sentence, page.WarningOf(SettingsPage.StartWithWindowsTitle));
    }

    [TestMethod]
    public async Task RapidStartWithWindowsTogglesSerializeInOrder()
    {
        using var scratch = new ScratchFolder();
        var keeper = Keeper(scratch);
        var run = new RecordingStartWithWindows();
        var page = Page(keeper, run);

        var first = page.SetStartWithWindows(false);
        var second = page.SetStartWithWindows(true);
        var third = page.SetStartWithWindows(false);
        var outcomes = await Task.WhenAll(first, second, third);

        Assert.IsTrue(outcomes.All(o => o.Succeeded));
        CollectionAssert.AreEqual(new[] { "clear", $"set {Executable} {Launch.SignInArgument}", "clear" }, run.Calls);
        Assert.IsFalse(page.StartWithWindows);
        Assert.IsFalse(Saved(scratch).StartWithWindows);
    }

    [TestMethod]
    public async Task TogglesAcrossReopenedSettingsPagesSerializeInOrderOnSharedKeeper()
    {
        using var scratch = new ScratchFolder();
        var keeper = Keeper(scratch);
        var run = new RecordingStartWithWindows();
        var firstPage = Page(keeper, run);
        var reopenedPage = Page(keeper, run);

        var first = firstPage.SetStartWithWindows(false);
        var second = firstPage.SetStartWithWindows(true);
        firstPage.Close();
        var third = reopenedPage.SetStartWithWindows(false);
        var outcomes = await Task.WhenAll(first, second, third);

        Assert.IsTrue(outcomes.All(o => o.Succeeded));
        CollectionAssert.AreEqual(new[] { "clear", $"set {Executable} {Launch.SignInArgument}", "clear" }, run.Calls);
        Assert.IsFalse(reopenedPage.StartWithWindows);
        Assert.IsFalse(Saved(scratch).StartWithWindows);
    }

    [TestMethod]
    public async Task EnablingStartWithWindowsRollsBackRunEntryWhenPersistenceIsRefused()
    {
        using var scratch = new ScratchFolder();
        File.WriteAllText(scratch.File(Settings.FileName), """{"version":1,"startWithWindows":false}""");
        var keeper = Keeper(scratch);
        var run = new RecordingStartWithWindows();
        var page = Page(keeper, run);
        Assert.IsFalse(page.StartWithWindows);

        Outcome outcome;
        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = await page.SetStartWithWindows(true);
        }

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsFalse(page.StartWithWindows, "saved setting remains Off");
        Assert.IsFalse(Saved(scratch).StartWithWindows);
        CollectionAssert.AreEqual(
            new[] { $"set {Executable} {Launch.SignInArgument}", "clear" },
            run.Calls,
            "failed Off -> On persistence must roll back the Windows Run entry (F1, G32)");
        Assert.AreEqual(outcome.Failure!.Sentence, page.WarningOf(SettingsPage.StartWithWindowsTitle));
    }

    [TestMethod]
    public async Task EnablingStartWithWindowsWarnsActionablyWhenRollbackClearAlsoFails()
    {
        using var scratch = new ScratchFolder();
        File.WriteAllText(scratch.File(Settings.FileName), """{"version":1,"startWithWindows":false}""");
        var keeper = Keeper(scratch);
        var run = new FailingClearStartWithWindows(new Failure("Stop starting with Windows", "Run entry ImageStash", "Access is denied"));
        var page = Page(keeper, run);

        Outcome outcome;
        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = await page.SetStartWithWindows(true);
        }

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsFalse(page.StartWithWindows);
        CollectionAssert.AreEqual(new[] { $"set {Executable} {Launch.SignInArgument}", "clear" }, run.Calls);
        var warning = page.WarningOf(SettingsPage.StartWithWindowsTitle);
        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "settings.json");
        StringAssert.Contains(warning, "Access is denied");
        StringAssert.Contains(warning, "Startup");
    }

    [TestMethod]
    public async Task ReopenedSettingsPageReceivesInFlightStartWithWindowsCompletionAndRefusal()
    {
        // 1. Success delivered to reopened page while original page is closed.
        using (var scratch = new ScratchFolder())
        {
            var keeper = new SettingsKeeper(scratch.Path, Settings.Load(scratch.Path, TimeSpan.FromSeconds(5)), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), _ => { });
            var run = new RecordingStartWithWindows();
            var firstPage = Page(keeper, run);
            var firstChanges = 0;
            firstPage.Changed += () => firstChanges++;

            Task<Outcome> toggling;
            SettingsPage reopenedPage;
            var reopenedChanges = 0;
            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                toggling = firstPage.SetStartWithWindows(false);
                firstPage.Close();
                reopenedPage = Page(keeper, run);
                reopenedPage.Changed += () => reopenedChanges++;
                await Task.Delay(50);
            }

            var outcome = await toggling.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
            Assert.AreEqual(0, firstChanges, "closed page must not receive late refreshes");
            Assert.IsGreaterThanOrEqualTo(1, reopenedChanges, "reopened page must refresh when in-flight toggle settles");
            Assert.IsFalse(reopenedPage.StartWithWindows);
            Assert.IsNull(reopenedPage.WarningOf(SettingsPage.StartWithWindowsTitle));
            reopenedPage.Close();
        }

        // 2. Refusal delivered to reopened page while original page is closed.
        using (var scratch = new ScratchFolder())
        {
            var keeper = Keeper(scratch);
            var run = new RecordingStartWithWindows();
            var firstPage = Page(keeper, run);
            var firstChanges = 0;
            firstPage.Changed += () => firstChanges++;

            Outcome outcome;
            SettingsPage reopenedPage;
            var reopenedChanges = 0;
            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var toggling = firstPage.SetStartWithWindows(false);
                firstPage.Close();
                reopenedPage = Page(keeper, run);
                reopenedPage.Changed += () => reopenedChanges++;
                outcome = await toggling.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.IsFalse(outcome.Succeeded);
            Assert.AreEqual(0, firstChanges, "closed page must not receive late refusals");
            Assert.IsGreaterThanOrEqualTo(1, reopenedChanges, "reopened page must refresh when in-flight toggle is refused");
            Assert.AreEqual(outcome.Failure!.Sentence, reopenedPage.WarningOf(SettingsPage.StartWithWindowsTitle));
            reopenedPage.Close();
        }
    }

    [TestMethod]
    public async Task RefusedStartWithWindowsWhenSettingsStaysClosedRaisesANotice()
    {
        // 1. With in-window Notices wired (as App and ListedStash wire SettingsPage).
        using (var scratch = new ScratchFolder())
        {
            var keeper = Keeper(scratch);
            var run = new RecordingStartWithWindows();
            var notices = new Notices(new SetClock());
            var page = Page(keeper, run, notices);

            Outcome outcome;
            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var toggling = page.SetStartWithWindows(false);
                page.Close();
                outcome = await toggling.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.IsFalse(outcome.Succeeded);
            var notice = notices.Shown.Single();
            Assert.IsTrue(notice.NamesAProblem);
            Assert.AreEqual(outcome.Failure!.Sentence, notice.Text);

            // Reopening Settings after a detached refusal still explains why the row stayed unchanged until the next success.
            var reopened = Page(keeper, run, notices);
            Assert.AreEqual(outcome.Failure.Sentence, reopened.WarningOf(SettingsPage.StartWithWindowsTitle));
            Assert.IsTrue((await reopened.SetStartWithWindows(false)).Succeeded);
            Assert.IsNull(reopened.WarningOf(SettingsPage.StartWithWindowsTitle));
            reopened.Close();
        }

        // 2. Without closedNotices, falls back to SettingsKeeper's failed callback.
        using (var scratch = new ScratchFolder())
        {
            var reported = new List<Failure>();
            var keeper = new SettingsKeeper(scratch.Path, Settings.Load(scratch.Path, ShortRetry), ShortRetry, TimeSpan.FromSeconds(30), reported.Add);
            var run = new RecordingStartWithWindows();
            var page = Page(keeper, run);

            Outcome outcome;
            using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var toggling = page.SetStartWithWindows(false);
                page.Close();
                outcome = await toggling.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.IsFalse(outcome.Succeeded);
            Assert.AreEqual(outcome.Failure, reported.Single());
        }
    }

    [TestMethod]
    public async Task EnablingStartWithWindowsAlreadySavedOnDoesNotClearRunEntryWhenWriteIsRefused()
    {
        using var scratch = new ScratchFolder();
        var keeper = Keeper(scratch);
        var run = new RecordingStartWithWindows();
        var page = Page(keeper, run);
        Assert.IsTrue(page.StartWithWindows);

        Outcome outcome;
        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = await page.SetStartWithWindows(true);
        }

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsTrue(page.StartWithWindows);
        CollectionAssert.AreEqual(new[] { $"set {Executable} {Launch.SignInArgument}" }, run.Calls, "Clear must not undo an already-saved On Run entry");
    }

    [TestMethod]
    public async Task DelayedWriteFailureCallbackAfterSuccessfulRetryDoesNotRestoreSettingsBanner()
    {
        using var scratch = new ScratchFolder();
        var notices = new Notices(new SetClock());
        var delayedCallbacks = new List<Action>();
        SettingsPage? page = null;
        var keeper = new SettingsKeeper(
            scratch.Path,
            Settings.Load(scratch.Path, ShortRetry),
            ShortRetry,
            TimeSpan.Zero,
            failure => delayedCallbacks.Add(() => App.SettingsWriteFailed(failure, notices, page)));
        var run = new RecordingStartWithWindows();
        page = Page(keeper, run, notices);

        using (new FileStream(scratch.File(Settings.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            page.SetHardwareAcceleration(false);
            await keeper.Flush();
        }

        Assert.HasCount(1, delayedCallbacks, "failed write posted a UI callback");
        Assert.IsNotNull(page.WriteFailure);

        // Retry succeeds before the posted UI callback executes.
        Assert.IsTrue((await keeper.Flush()).Succeeded);
        Assert.IsNull(page.WriteFailure);

        // Delivering the earlier posted callback must not resurrect the cleared banner.
        delayedCallbacks[0]();
        Assert.IsNull(page.WriteFailure, "a delayed callback from an already-superseded write failure must not restore the banner (G35)");
        page.Close();
    }

    private sealed class FailingClearStartWithWindows(Failure clearFailure) : IStartWithWindows
    {
        public List<string> Calls { get; } = [];

        public Outcome Set(string executablePath, string argument)
        {
            Calls.Add($"set {executablePath} {argument}");
            return Outcome.Done;
        }

        public Outcome Clear()
        {
            Calls.Add("clear");
            return clearFailure;
        }
    }

    private sealed class ObservingStartWithWindows(Action onClear) : IStartWithWindows
    {
        public List<string> Calls { get; } = [];

        public Outcome Set(string executablePath, string argument)
        {
            Calls.Add($"set {executablePath} {argument}");
            return Outcome.Done;
        }

        public Outcome Clear()
        {
            onClear();
            Calls.Add("clear");
            return Outcome.Done;
        }
    }
}
