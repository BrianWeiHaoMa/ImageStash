using ImageStash.Seams;

namespace ImageStash.Window;

/// <summary>
/// The Run entry's one rule (F1, S8): while Start with Windows is on, the entry is set to the running executable's path,
/// so a moved folder still starts, with the argument that marks the start at sign-in (G3, State: Settings), within Windows'
/// 260-character Run command-line limit; while it is off, the entry is removed. Settings' switch, the start and an import's
/// settings taking effect all apply it (G32, G36); each names a refusal in its own place, so the rule only answers it.
/// </summary>
public static class StartWithWindowsRule
{
    /// <summary>Windows' documented Run entry command-line length limit (S8).</summary>
    public const int MaxRunCommandLength = 260;

    /// <summary>The Run entry set to <paramref name="executablePath"/> while <paramref name="on"/>, else cleared; the seam's answer.</summary>
    public static Outcome Apply(bool on, IStartWithWindows startWithWindows, string executablePath) =>
        on ? startWithWindows.Set(executablePath, Launch.SignInArgument) : startWithWindows.Clear();

    /// <summary>
    /// Composes the warning when enabling Start with Windows fails to persist <c>settings.json</c> and clearing the
    /// newly written Windows Run entry also fails (F1, G32, G35).
    /// </summary>
    public static Failure RollbackFailed(Failure saveFailure, Failure clearFailure) =>
        new(
            saveFailure.Action,
            saveFailure.Subject,
            $"{saveFailure.Reason.Trim().TrimEnd('.')}; ImageStash also could not clear the Windows sign-in entry ({clearFailure.Reason.Trim().TrimEnd('.')}), so turn Start with Windows on and off again or remove ImageStash from Windows Startup apps");

    /// <summary>
    /// Formats the quoted Run command line within <see cref="MaxRunCommandLength"/> characters (S8). Valid paths whose
    /// command line already fits are accepted directly; oversized paths use <paramref name="tryShortPath"/> only when it
    /// returns a valid path that <paramref name="sameExistingFile"/> confirms resolves to the same existing file and
    /// brings the full quoted command line within 260 characters.
    /// </summary>
    public static Outcome<string> RunCommand(
        string executablePath,
        string argument,
        string subject,
        Func<string, string?>? tryShortPath = null,
        Func<string, string, bool>? sameExistingFile = null)
    {
        if (!IsValidExecutablePath(executablePath) || argument is null || argument.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            return new Failure("Start with Windows", subject, "its executable path is not valid");
        }

        var command = FormatCommand(executablePath, argument);
        if (command.Length <= MaxRunCommandLength)
        {
            return Outcome<string>.Of(command);
        }

        if (tryShortPath is not null
            && sameExistingFile is not null
            && tryShortPath(executablePath) is { } shortPath
            && IsValidExecutablePath(shortPath))
        {
            var shortCommand = FormatCommand(shortPath, argument);
            if (shortCommand.Length <= MaxRunCommandLength && sameExistingFile(executablePath, shortPath))
            {
                return Outcome<string>.Of(shortCommand);
            }
        }

        return new Failure("Start with Windows", subject, $"its path is too long for Windows' {MaxRunCommandLength}-character Run entry limit");
    }

    private static string FormatCommand(string executablePath, string argument) =>
        string.IsNullOrEmpty(argument) ? $"\"{executablePath}\"" : $"\"{executablePath}\" {argument}";

    private static bool IsValidExecutablePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.IndexOfAny(['"', '\0', '\r', '\n']) >= 0
            || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return false;
        }

        try
        {
            _ = Path.GetFullPath(path);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
