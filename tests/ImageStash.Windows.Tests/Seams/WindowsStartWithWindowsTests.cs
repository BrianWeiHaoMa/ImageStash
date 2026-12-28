using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using Microsoft.Win32;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// F1, S8: the user's Run entry, a command line Windows runs at sign-in, names the running executable in quotes, so a
/// path holding a space still starts, then the argument that marks the start at sign-in (State: Settings), after every
/// set; it is gone after a clear.
/// </summary>
[TestClass]
public sealed class WindowsStartWithWindowsTests
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // A value of the check's own in the real Run key, so the product's ImageStash entry is never touched.
    private readonly string valueName = "ImageStash.Tests." + Guid.NewGuid().ToString("N");

    [TestCleanup]
    public void RemoveTheChecksValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    [TestMethod]
    public void SetReplacesAnEarlierBuildsBarePathWithTheQuotedExecutableAndTheArgument()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true))
        {
            key.SetValue(valueName, @"""C:\Moved away\ImageStash.Windows.exe""");
        }

        var executable = @"C:\Users\some one\My Apps\ImageStash\ImageStash.Windows.exe";
        var outcome = new WindowsStartWithWindows(valueName).Set(executable, Launch.SignInArgument);

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual($"\"{executable}\" {Launch.SignInArgument}", RunValue(), "the path in quotes, a space, the argument (S8)");
    }

    [TestMethod]
    public void ClearRemovesTheEntryAndIsDoneWhenThereIsNone()
    {
        var seam = new WindowsStartWithWindows(valueName);
        seam.Set(@"C:\Apps\ImageStash.Windows.exe", Launch.SignInArgument);

        Assert.IsTrue(seam.Clear().Succeeded);
        Assert.IsNull(RunValue());
        Assert.IsTrue(seam.Clear().Succeeded);
        Assert.IsNull(RunValue());
    }

    [TestMethod]
    public void SetRefusesAnOversizedNonExistentPathWithoutWritingToTheRunKey()
    {
        var oversized = @"C:\" + new string('a', 246 - 3 - 4) + ".exe";
        var outcome = new WindowsStartWithWindows(valueName).Set(oversized, Launch.SignInArgument);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("Start with Windows", outcome.Failure!.Action);
        Assert.IsNull(RunValue(), "an oversized path must never be written to the Run key (S8)");
    }

    [TestMethod]
    public void SetUsesVerifiedShortPathForAnOversizedExistingFileOrRefusesWithoutWriting()
    {
        var root = Path.Combine(Path.GetTempPath(), "ImageStash.RunLimit." + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = root;
            while (dir.Length < 235)
            {
                dir = Path.Combine(dir, "LongFolderSegmentName12345");
            }

            Directory.CreateDirectory(@"\\?\" + dir);
            var exe = Path.Combine(dir, "ImageStash.Windows.exe");
            File.WriteAllText(@"\\?\" + exe, "stub");
            Assert.IsGreaterThan(260, $"\"{exe}\" {Launch.SignInArgument}".Length);

            var outcome = new WindowsStartWithWindows(valueName).Set(exe, Launch.SignInArgument);
            if (outcome.Succeeded)
            {
                var written = RunValue();
                Assert.IsNotNull(written);
                Assert.IsLessThanOrEqualTo(260, written.Length, "shortened Run command must stay within 260 characters (S8)");
                StringAssert.EndsWith(written, $" {Launch.SignInArgument}");
            }
            else
            {
                Assert.AreEqual("Start with Windows", outcome.Failure!.Action);
                Assert.IsNull(RunValue(), "when 8.3 short paths are unavailable or still too long, nothing is written");
            }
        }
        finally
        {
            if (Directory.Exists(@"\\?\" + root))
            {
                Directory.Delete(@"\\?\" + root, recursive: true);
            }
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("C:\\bad\0path\\ImageStash.Windows.exe")]
    public void SetRefusesInvalidPathsWithoutThrowing(string badPath)
    {
        var outcome = new WindowsStartWithWindows(valueName).Set(badPath, Launch.SignInArgument);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("Start with Windows", outcome.Failure!.Action);
        Assert.IsNull(RunValue());
    }

    [TestMethod]
    public async Task FailedEnablePersistenceRollsBackTheRealWindowsRunValue()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ImageStash.RunRollback." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var settingsPath = Path.Combine(folder, Settings.FileName);
            File.WriteAllText(settingsPath, """{"version":1,"startWithWindows":false}""");
            var retry = TimeSpan.FromMilliseconds(300);
            var load = Settings.Load(folder, retry);
            var keeper = new SettingsKeeper(folder, load, retry, TimeSpan.FromSeconds(30), _ => { });
            var seam = new WindowsStartWithWindows(valueName);
            var listing = new Listing(_ => { });
            var notices = new Notices(TimeProvider.System);
            var dialogs = new PresetDialogs();
            var handoff = new Handoff(listing, notices, new NotificationStacks(notices), null!, null!, TimeProvider.System, TimeSpan.Zero, TimeSpan.Zero);
            var moving = new Moving(listing, notices, keeper, dialogs, handoff, _ => throw new InvalidOperationException(), () => Task.CompletedTask);
            var editing = new Editing(listing, notices, handoff, FinishedPicture.Render, new ColorChoices(), TimeSpan.Zero);
            var openWith = new OpenWith(listing, notices, editing, handoff, dialogs, TimeProvider.System, action => action());
            var transferring = new Transferring(listing, notices, keeper, dialogs, null!, handoff, openWith, moving, _ => Outcome.Done, TimeProvider.System, TimeSpan.Zero);
            var shortcuts = new GlobalShortcuts(keeper, GlobalShortcuts.Bindings(() => { }, () => { }, () => { }, () => { }), new WindowsShortcuts(), _ => { }, action => action());
            var page = new SettingsPage(keeper, load, shortcuts, new TestLocationsAt(folder), seam, dialogs, moving, transferring,
                new ThumbnailSizing(keeper), listing, _ => { }, @"C:\Apps\ImageStash\ImageStash.Windows.exe");
            try
            {
                Outcome outcome;
                using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    outcome = await page.SetStartWithWindows(true);
                }

                Assert.IsFalse(outcome.Succeeded);
                Assert.IsFalse(page.StartWithWindows);
                Assert.IsNull(RunValue(), "failed Off -> On persistence must clear the real Windows Run value (F1, G32)");
                Assert.AreEqual(outcome.Failure!.Sentence, page.WarningOf(SettingsPage.StartWithWindowsTitle));
            }
            finally
            {
                page.Close();
            }
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private sealed record TestLocationsAt(string SettingsFolder) : ILocations
    {
        public string DefaultStashFolder => Path.Combine(SettingsFolder, "stash");
    }

    private string? RunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(valueName) as string;
    }
}
