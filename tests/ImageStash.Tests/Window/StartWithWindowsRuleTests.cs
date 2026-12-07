using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// F1, S8, G32, G35: Windows' Run key executes command lines of at most 260 characters. Valid commands within 260
/// characters are accepted directly; oversized paths use a verified short path only when it resolves to the same
/// existing file within 260 characters, and otherwise return a named Failure before writing.
/// </summary>
[TestClass]
public sealed class StartWithWindowsRuleTests
{
    private const string Subject = "Run entry ImageStash";

    [TestMethod]
    public void ACommandWithin260CharactersIsAcceptedDirectlyWithoutCheckingShortPaths()
    {
        var shortPathCalled = false;
        var sameFileCalled = false;
        // 245 chars + 2 quotes + 1 space + 12 chars ("--at-sign-in") = 260 chars exactly.
        var exactPath = @"C:\" + new string('a', 245 - 3 - 4) + ".exe";
        Assert.AreEqual(245, exactPath.Length);

        var outcome = StartWithWindowsRule.RunCommand(
            exactPath,
            Launch.SignInArgument,
            Subject,
            _ => { shortPathCalled = true; return null; },
            (_, _) => { sameFileCalled = true; return false; });

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.AreEqual(StartWithWindowsRule.MaxRunCommandLength, outcome.Value!.Length);
        Assert.IsFalse(shortPathCalled, "commands within 260 characters must not require File.Exists or short-path lookup");
        Assert.IsFalse(sameFileCalled);
    }

    [TestMethod]
    public void AnOversizedPathUsesAShortPathOnlyWhenItFits260CharactersAndResolvesToTheSameExistingFile()
    {
        // 246 chars -> 261-char quoted command (> 260).
        var longPath = @"C:\" + new string('a', 246 - 3 - 4) + ".exe";
        var shortPath = @"C:\SHORT~1\IMAGE~1.EXE";

        var outcome = StartWithWindowsRule.RunCommand(
            longPath,
            Launch.SignInArgument,
            Subject,
            _ => shortPath,
            (orig, cand) => orig == longPath && cand == shortPath);

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.AreEqual($"\"{shortPath}\" {Launch.SignInArgument}", outcome.Value);
    }

    [TestMethod]
    public void AnOversizedPathIsRefusedWhenShortPathIsMissingTooLongOrNotTheSameFile()
    {
        var longPath = @"C:\" + new string('a', 246 - 3 - 4) + ".exe";
        var stillLong = @"C:\" + new string('b', 246 - 3 - 4) + ".exe";
        var differentFile = @"C:\OTHER~1\IMAGE~1.EXE";

        var noShort = StartWithWindowsRule.RunCommand(longPath, Launch.SignInArgument, Subject, _ => null, (_, _) => true);
        var tooLongShort = StartWithWindowsRule.RunCommand(longPath, Launch.SignInArgument, Subject, _ => stillLong, (_, _) => true);
        var wrongFile = StartWithWindowsRule.RunCommand(longPath, Launch.SignInArgument, Subject, _ => differentFile, (_, _) => false);

        foreach (var outcome in new[] { noShort, tooLongShort, wrongFile })
        {
            Assert.IsFalse(outcome.Succeeded);
            Assert.AreEqual("Start with Windows", outcome.Failure!.Action);
            StringAssert.Contains(outcome.Failure.Reason, "260");
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("C:\\bad\0path\\ImageStash.Windows.exe")]
    [DataRow("C:\\bad\"quote\\ImageStash.Windows.exe")]
    public void AnInvalidExecutablePathReturnsANamedFailureWithoutThrowing(string badPath)
    {
        var outcome = StartWithWindowsRule.RunCommand(badPath, Launch.SignInArgument, Subject);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("Start with Windows", outcome.Failure!.Action);
    }
}
