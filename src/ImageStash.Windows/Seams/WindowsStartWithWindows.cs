using System.Runtime.InteropServices;
using System.Security;
using ImageStash.Seams;
using ImageStash.Window;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ImageStash.Windows.Seams;

/// <summary>
/// A value in the current user's <c>Run</c> key, which starts it at that user's sign-in without administrator rights (S8):
/// a command line of at most 260 characters, the path in quotes so a folder whose path holds a space still starts, then
/// the argument.
/// </summary>
public sealed class WindowsStartWithWindows : IStartWithWindows
{
    public const string ProductValueName = "ImageStash";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileAttributeDirectory = 0x00000010;

    private readonly string valueName;

    /// <param name="valueName">The Run value's name; checks pass a name of their own so the product's entry is untouched.</param>
    public WindowsStartWithWindows(string valueName) => this.valueName = valueName;

    public Outcome Set(string executablePath, string argument)
    {
        var command = StartWithWindowsRule.RunCommand(executablePath, argument, $"Run entry {valueName}", TryShortPath, SameExistingFile);
        if (!command.Succeeded)
        {
            return command.Failure;
        }

        return Change("Start with Windows", () =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            key.SetValue(valueName, command.Value!, RegistryValueKind.String);
        });
    }

    public Outcome Clear() => Change("Stop starting with Windows", () =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    });

    private Outcome Change(string action, Action change)
    {
        try
        {
            change();
            return Outcome.Done;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException or ArgumentException)
        {
            return new Failure(action, $"Run entry {valueName}", "Windows refused the change");
        }
    }

    private static string? TryShortPath(string path)
    {
        try
        {
            var extended = ToExtendedPath(path);
            var required = GetShortPathNameW(extended, null, 0);
            if (required == 0)
            {
                return null;
            }

            var buffer = new char[required];
            var written = GetShortPathNameW(extended, buffer, required);
            if (written == 0 || written >= required)
            {
                return null;
            }

            return StripExtendedPrefix(new string(buffer, 0, (int)written));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool SameExistingFile(string original, string candidate)
    {
        try
        {
            using var first = OpenMetadataHandle(ToExtendedPath(original));
            using var second = OpenMetadataHandle(ToExtendedPath(candidate));
            if (first.IsInvalid || second.IsInvalid)
            {
                return false;
            }

            if (!GetFileInformationByHandle(first, out var firstInfo) || !GetFileInformationByHandle(second, out var secondInfo))
            {
                return false;
            }

            if ((firstInfo.FileAttributes & FileAttributeDirectory) != 0 || (secondInfo.FileAttributes & FileAttributeDirectory) != 0)
            {
                return false;
            }

            return firstInfo.VolumeSerialNumber == secondInfo.VolumeSerialNumber
                && firstInfo.FileIndexHigh == secondInfo.FileIndexHigh
                && firstInfo.FileIndexLow == secondInfo.FileIndexLow;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static SafeFileHandle OpenMetadataHandle(string path) =>
        CreateFileW(path, 0, FileShareAll, 0, OpenExisting, FileAttributeNormal, 0);

    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return Path.IsPathFullyQualified(full) ? @"\\?\" + full : full;
    }

    private static string StripExtendedPrefix(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..]
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
            : path;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetShortPathNameW(string lpszLongPath, [Out] char[]? lpszShortPath, uint cchBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
