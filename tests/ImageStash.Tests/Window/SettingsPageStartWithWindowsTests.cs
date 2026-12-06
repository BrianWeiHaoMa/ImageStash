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

    private static SettingsPage Page(SettingsKeeper keeper, IStartWithWindows run)
    {
        var shortcuts = new GlobalShortcuts(keeper, GlobalShortcuts.Bindings(() => { }, () => { }, () => { }, () => { }), new RecordingShortcuts(), _ => { }, action => action());
        var dialogs = new RecordingDialogs();
        var moving = MovingStash.NeverOpened(keeper, dialogs);
        var transferring = MovingStash.NeverOpenedTransfers(keeper, dialogs, moving);
        return new SettingsPage(keeper, new SettingsLoad(keeper.Current, null, AsSaved: true), shortcuts, new TestLocations(@"C:\Default\stash", @"C:\Default"), run, dialogs,
            moving, transferring, new ThumbnailSizing(keeper), new Listing(_ => { }), _ => { }, Executable);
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
