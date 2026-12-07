using ImageStash.Windows.Seams;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// <see cref="WindowsCaret"/> root-process and <c>GA_ROOT</c> containment checks for UWP
/// <c>ApplicationFrameHost.exe</c> <c>CoreWindow</c> and cross-process WebView2 children (G1, T1), plus
/// <see cref="HostedAppWindow"/> host-path detection.
/// </summary>
[TestClass]
public sealed class WindowsCaretContainmentTests
{
    private const nint HostRoot = 0x1000;
    private const nint ChildWebViewHwnd = 0x1001;
    private const nint CoreWindowHwnd = 0x1002;
    private const nint SiblingTopLevel = 0x2000;
    private const nint ForeignRoot = 0x3000;

    [TestMethod]
    public void ChildProcessWebView2AndCoreWindowElementsContainedInRootAreAdmitted()
    {
        // Simulated Teams 2.0 / UWP hierarchy: leaf textarea has NativeWindowHandle == 0, parent container has
        // NativeWindowHandle belonging to msedgewebview2.exe / CoreWindow whose GA_ROOT is HostRoot.
        nint RootOf(nint hwnd) => hwnd switch
        {
            ChildWebViewHwnd or CoreWindowHwnd or HostRoot => HostRoot,
            SiblingTopLevel => SiblingTopLevel,
            _ => ForeignRoot,
        };

        Assert.IsTrue(WindowsCaret.RootMatchesProcess(rootProcess: 500, process: 500, focusedProcess: 600));
        Assert.IsTrue(WindowsCaret.ElementContainedInRoot(HostRoot, [0, 0, ChildWebViewHwnd], RootOf),
            "cross-process WebView2 child inside HostRoot is admitted");
        Assert.IsTrue(WindowsCaret.ElementContainedInRoot(HostRoot, [0, CoreWindowHwnd], RootOf),
            "hosted UWP CoreWindow inside ApplicationFrameHost root is admitted");
    }

    [TestMethod]
    public void MismatchedRootProcessSiblingTopLevelWindowForeignRootAndHandlelessElementsAreRejected()
    {
        nint RootOf(nint hwnd) => hwnd switch
        {
            ChildWebViewHwnd or HostRoot => HostRoot,
            SiblingTopLevel => SiblingTopLevel,
            _ => ForeignRoot,
        };

        // Mirrors WindowsTargetTests: SelectionCaretOf(edge.Window, Environment.ProcessId, Environment.ProcessId) == null.
        Assert.IsFalse(WindowsCaret.RootMatchesProcess(rootProcess: 500, process: 999, focusedProcess: 999),
            "mismatched-root caller is rejected");
        Assert.IsFalse(WindowsCaret.RootMatchesProcess(rootProcess: 0, process: 500, focusedProcess: 500));

        // Mirrors AnotherTopLevelWindowOfTheSameThreadLendsNoCaret and foreign roots.
        Assert.IsFalse(WindowsCaret.ElementContainedInRoot(HostRoot, [0, SiblingTopLevel], RootOf),
            "sibling top-level window of the same process is rejected");
        Assert.IsFalse(WindowsCaret.ElementContainedInRoot(HostRoot, [ForeignRoot], RootOf),
            "foreign root is rejected");
        Assert.IsFalse(WindowsCaret.ElementContainedInRoot(HostRoot, [0, 0, 0], RootOf),
            "element with no non-zero NativeWindowHandle ancestor is rejected");
    }

    [TestMethod]
    public void HostedAppWindowRecognizesApplicationFrameHostCaseInsensitively()
    {
        Assert.IsTrue(HostedAppWindow.IsFrameHostPath(@"C:\Windows\System32\ApplicationFrameHost.exe"));
        Assert.IsTrue(HostedAppWindow.IsFrameHostPath(@"C:\WINDOWS\system32\applicationframehost.EXE"));
        Assert.IsFalse(HostedAppWindow.IsFrameHostPath(@"C:\Program Files\Discord\Discord.exe"));
        Assert.IsFalse(HostedAppWindow.IsFrameHostPath(null));
    }
}
