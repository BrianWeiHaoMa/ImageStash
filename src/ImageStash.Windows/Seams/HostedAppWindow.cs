using System.Runtime.InteropServices;
using System.Text;

namespace ImageStash.Windows.Seams;

/// <summary>The hosted <c>Windows.UI.Core.CoreWindow</c> child of an <c>ApplicationFrameHost.exe</c> top-level frame.</summary>
internal readonly record struct HostedWindow(nint Window, uint ThreadId, uint ProcessId);

/// <summary>
/// Resolves <c>ApplicationFrameHost.exe</c>'s root-contained <c>Windows.UI.Core.CoreWindow</c> child so
/// <see cref="WindowsTarget"/>, <see cref="WindowsCaret"/>, and <see cref="WindowsShortcuts"/> share one home.
/// </summary>
internal static class HostedAppWindow
{
    private const string FrameHost = "ApplicationFrameHost.exe";
    private const string HostedWindowClass = "Windows.UI.Core.CoreWindow";
    private const uint RootAncestor = 2;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// If <paramref name="window"/>'s root belongs to <c>ApplicationFrameHost.exe</c>, returns its root-contained
    /// <c>Windows.UI.Core.CoreWindow</c> child with its thread and process IDs; otherwise null.
    /// </summary>
    public static HostedWindow? Find(nint window)
    {
        if (window == 0)
        {
            return null;
        }

        var root = GetAncestor(window, RootAncestor);
        if (root == 0)
        {
            root = window;
        }

        if (GetWindowThreadProcessId(root, out var hostProcess) == 0 || hostProcess == 0)
        {
            return null;
        }

        return IsFrameHostPath(ImagePath(hostProcess)) ? FindInFrame(root, hostProcess) : null;
    }

    /// <summary>
    /// Finds the hosted <c>Windows.UI.Core.CoreWindow</c> child inside a known <c>ApplicationFrameHost.exe</c>
    /// <paramref name="frame"/> belonging to <paramref name="hostProcess"/>, verifying <c>GA_ROOT</c> containment.
    /// </summary>
    public static HostedWindow? FindInFrame(nint frame, uint hostProcess)
    {
        for (var child = FindWindowExW(frame, 0, HostedWindowClass, null); child != 0; child = FindWindowExW(frame, child, HostedWindowClass, null))
        {
            var thread = GetWindowThreadProcessId(child, out var process);
            if (thread != 0 && process != 0 && process != hostProcess && GetAncestor(child, RootAncestor) == frame)
            {
                return new HostedWindow(child, thread, process);
            }
        }

        return null;
    }

    internal static bool IsFrameHostPath(string? path) =>
        path is not null && Path.GetFileName(path).Equals(FrameHost, StringComparison.OrdinalIgnoreCase);

    internal static string? ImagePath(uint process)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, process);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            var path = new StringBuilder(32768);
            var size = (uint)path.Capacity;
            return QueryFullProcessImageNameW(handle, 0, path, ref size) ? path.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder path, ref uint size);
}
