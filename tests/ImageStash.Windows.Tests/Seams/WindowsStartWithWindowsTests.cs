using ImageStash.Windows.Seams;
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

    private string? RunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(valueName) as string;
    }
}
