using System.Runtime.InteropServices;
using Avalonia;

namespace ImageStash.Windows.Seams;

/// <summary>Which of G1's caret lookups found the caret (T1).</summary>
public enum CaretStep
{
    /// <summary>The Windows caret of the window's thread.</summary>
    WindowsCaret,

    /// <summary>The accessibility caret object of that thread's focused window.</summary>
    AccessibleCaret,

    /// <summary>Through UI Automation, the bounds of the focused text control's collapsed selection.</summary>
    Selection,

    /// <summary>Through UI Automation, the bounds of that selection expanded to one character.</summary>
    SelectionCharacter,
}

/// <summary>A caret found: its rectangle on the screen in physical pixels, and the lookup that found it.</summary>
public sealed record CaretFound(PixelRect Rectangle, CaretStep Step);

/// <summary>
/// The text caret of the focused control in a window, by G1's chain in its order (How the guarantees hold, G1; S15):
/// the Windows caret of the window's thread; else the accessibility caret object of that thread's focused window; else,
/// through UI Automation, the bounds of the focused text control's collapsed selection, then of that selection expanded
/// to one character; else none. A step answers only for that window: the thread's caret and focus count only inside
/// it, and UI Automation's focused element only while the window is in front and only from its process, so another
/// window, of the same thread or one that took the focus since, lends no caret; and selected text is no caret. Step 1
/// (<c>GetGUIThreadInfo</c>) runs synchronously under <c>PerMonitorAwareV2</c> before acquiring an accessibility slot so
/// Win32 carets resolve immediately even when stuck providers occupy the pool; Steps 2 and 3 run on a bounded pool of at
/// most two multithreaded-apartment worker threads, each holding its slot until the worker exits.
/// </summary>
public static partial class WindowsCaret
{
    private static readonly TimeSpan DefaultUiAutomationBound = TimeSpan.FromMilliseconds(250);
    private const uint ObjectIdCaret = 0xFFFFFFF8;
    private const int ChildSelf = 0;
    private const int NativeWindowHandleProperty = 30020;
    private const int MaxAncestorHops = 64;
    private const int TextPattern = 10014;
    private const int CharacterUnit = 0;
    private const int StartEndpoint = 0;
    private const int EndEndpoint = 1;
    private const uint RootAncestor = 2;
    private const nint PerMonitorAwareV2 = -4;
    private const uint MonitorNearest = 2;
    private const int EffectiveDpi = 0;

    /// <summary>The caret of the focused control in <paramref name="window"/> and the step that found it, or null when none is found within <paramref name="bound"/>.</summary>
    public static Task<CaretFound?> Find(nint window, TimeSpan bound) =>
        SharedPool.Find(window, bound, Step1WindowsCaret, Step2And3Accessibility);

    /// <summary>The chain itself, on the calling thread, unbounded.</summary>
    internal static CaretFound? Lookup(nint window)
    {
        var first = Step1WindowsCaret(window);
        if (first.Found is { } found)
        {
            return found;
        }

        return first.Accessibility is { } context ? Step2And3Accessibility(context, DefaultUiAutomationBound) : null;
    }

    private static Step1Result Step1WindowsCaret(nint window)
    {
        var thread = GetWindowThreadProcessId(window, out var process);
        if (thread == 0)
        {
            return default;
        }

        var root = GetAncestor(window, RootAncestor);
        if (root == 0)
        {
            root = window;
        }

        var hosted = HostedAppWindow.Find(root);
        var inFront = InFront(root);

        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var known = GetGUIThreadInfo(thread, ref info);
        if (known && Within(info.Caret, root) && WindowsCaretOf(info) is { } windowsCaret)
        {
            return new Step1Result(new CaretFound(windowsCaret, CaretStep.WindowsCaret), null);
        }

        var hostedInfo = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var hostedKnown = hosted is { } app && app.ThreadId != thread && GetGUIThreadInfo(app.ThreadId, ref hostedInfo);
        if (hostedKnown && Within(hostedInfo.Caret, root) && WindowsCaretOf(hostedInfo) is { } hostedCaret)
        {
            return new Step1Result(new CaretFound(hostedCaret, CaretStep.WindowsCaret), null);
        }

        var frontInfo = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var frontKnown = inFront && GetGUIThreadInfo(0, ref frontInfo);
        if (frontKnown && Within(frontInfo.Caret, root) && WindowsCaretOf(frontInfo) is { } frontCaret)
        {
            return new Step1Result(new CaretFound(frontCaret, CaretStep.WindowsCaret), null);
        }

        // Candidate focused windows inside root, preferring the live foreground focus, then hosted CoreWindow, then
        // the frame thread's focus, then the window itself (deduplicated).
        var focusedCandidates = new List<nint>(4);
        if (frontKnown && Within(frontInfo.Focus, root))
        {
            AddDistinct(focusedCandidates, frontInfo.Focus);
        }

        if (hosted is { } hostedApp)
        {
            if (hostedKnown && Within(hostedInfo.Focus, root))
            {
                AddDistinct(focusedCandidates, hostedInfo.Focus);
            }

            AddDistinct(focusedCandidates, hostedApp.Window);
        }

        if (known && Within(info.Focus, root))
        {
            AddDistinct(focusedCandidates, info.Focus);
        }

        AddDistinct(focusedCandidates, window);

        var primaryFocus = focusedCandidates[0];
        GetWindowThreadProcessId(primaryFocus, out var focusedProcess);
        return new Step1Result(null, new AccessibilityContext(root, process, focusedCandidates, focusedProcess));
    }

    private static CaretFound? Step2And3Accessibility(AccessibilityContext context, TimeSpan bound)
    {
        foreach (var candidate in context.FocusedCandidates)
        {
            if (Attempt(() => AccessibleCaretOf(candidate)) is { } accessible)
            {
                return accessible;
            }
        }

        return Attempt(() => SelectionCaretOf(context.Root, context.Process, context.FocusedProcess, bound));
    }

    private static void AddDistinct(List<nint> list, nint value)
    {
        if (value != 0 && !list.Contains(value))
        {
            list.Add(value);
        }
    }

    private static bool Within(nint child, nint root) => child != 0 && GetAncestor(child, RootAncestor) == root;

    /// <summary>Whether the window in front is <paramref name="root"/>, which then holds the keyboard focus.</summary>
    private static bool InFront(nint root) => GetAncestor(GetForegroundWindow(), RootAncestor) == root;

    /// <summary>
    /// The Windows caret of a thread, from its client coordinates to the screen's (GUITHREADINFO). Its rectangle is in
    /// the caret window's own logical coordinates, "not virtualized into the mode of the calling thread"
    /// (GetGUIThreadInfo, DPI Virtualization), so it is scaled from that window's DPI to its display's before it is
    /// placed at the client area's origin, which this per-monitor aware thread reads in physical pixels.
    /// </summary>
    internal static PixelRect? WindowsCaretOf(GuiThreadInfo info)
    {
        var caret = info.CaretRectangle;
        if (info.Caret == 0 || caret.Bottom <= caret.Top)
        {
            return null;
        }

        var origin = new NativePoint();
        return ClientToScreen(info.Caret, ref origin) ? OnScreen(new PixelPoint(origin.X, origin.Y), caret, PhysicalPerLogical(info.Caret)) : null;
    }

    /// <summary>A caret rectangle in its window's logical client coordinates, on the screen in physical pixels.</summary>
    internal static PixelRect OnScreen(PixelPoint clientOrigin, Rectangle caret, double physicalPerLogical)
    {
        int Scaled(int logical) => (int)Math.Round(logical * physicalPerLogical);
        return new PixelRect(clientOrigin.X + Scaled(caret.Left), clientOrigin.Y + Scaled(caret.Top), Math.Max(0, Scaled(caret.Right - caret.Left)), Scaled(caret.Bottom - caret.Top));
    }

    /// <summary>
    /// The window's display DPI over its own: 1 for a per-monitor aware window, whose DPI is its display's; 2 for a
    /// DPI-unaware one, whose DPI is 96, on a 200 % display (GetDpiForWindow; GetDpiForMonitor's effective DPI, the
    /// actual one for a per-monitor aware process). 1 when either cannot be read.
    /// </summary>
    private static double PhysicalPerLogical(nint window)
    {
        var logical = GetDpiForWindow(window);
        return logical > 0 && GetDpiForMonitor(MonitorFromWindow(window, MonitorNearest), EffectiveDpi, out var physical, out _) == 0 && physical > 0
            ? physical / (double)logical
            : 1;
    }

    /// <summary>The accessibility caret object of <paramref name="focused"/>, located on the screen.</summary>
    internal static CaretFound? AccessibleCaretOf(nint focused)
    {
        var iid = typeof(IAccessible).GUID;
        if (AccessibleObjectFromWindow(focused, ObjectIdCaret, ref iid, out var caret) < 0 || caret is null)
        {
            return null;
        }

        try
        {
            return caret.AccLocation(out var left, out var top, out var width, out var height, ChildSelf) >= 0 && height > 0
                ? new CaretFound(new PixelRect(left, top, Math.Max(0, width), height), CaretStep.AccessibleCaret)
                : null;
        }
        finally
        {
            Marshal.ReleaseComObject(caret);
        }
    }

    /// <summary>
    /// The collapsed selection of the focused text control in the top-level window <paramref name="root"/> through UI
    /// Automation, else that selection expanded to one character; none unless <paramref name="root"/> is in front
    /// throughout, belongs to <paramref name="process"/> or <paramref name="focusedProcess"/>, and the focused element
    /// (including a cross-process UWP <c>CoreWindow</c> or WebView2 child) is contained under <paramref name="root"/>
    /// by <c>GA_ROOT</c>.
    /// </summary>
    internal static CaretFound? SelectionCaretOf(nint root, uint process, uint focusedProcess) =>
        SelectionCaretOf(root, process, focusedProcess, DefaultUiAutomationBound);

    internal static CaretFound? SelectionCaretOf(nint root, uint process, uint focusedProcess, TimeSpan bound)
    {
        var held = new List<object>();
        try
        {
            if (!InFront(root))
            {
                return null;
            }

            if (GetWindowThreadProcessId(root, out var rootProcess) == 0 || !RootMatchesProcess(rootProcess, process, focusedProcess))
            {
                return null;
            }

            var automation = CreateAutomation();
            held.Add(automation);
            ConfigureTimeouts(automation, bound);
            if (automation.GetFocusedElement(out var element) < 0 || element is null)
            {
                return null;
            }

            held.Add(element);
            if (!ElementBelongsToRoot(automation, element, root, held) || !InFront(root))
            {
                return null;
            }

            if (element.GetCurrentPattern(TextPattern, out var found) < 0 || found is null)
            {
                return null;
            }

            held.Add(found);
            if (found is not IUIAutomationTextPattern pattern || pattern.GetSelection(out var ranges) < 0 || ranges is null)
            {
                return null;
            }

            held.Add(ranges);
            if (ranges.GetLength(out var count) < 0 || count == 0 || ranges.GetElement(0, out var selection) < 0 || selection is null)
            {
                return null;
            }

            held.Add(selection);
            if (selection.CompareEndpoints(StartEndpoint, selection, EndEndpoint, out var order) < 0 || order != 0)
            {
                return null;
            }

            if (BoundsOf(selection) is { } collapsed)
            {
                return new CaretFound(collapsed, CaretStep.Selection);
            }

            // A degenerate range answers no rectangle (GetBoundingRectangles); a copy of it expanded to the character at it does.
            if (selection.Clone(out var character) < 0 || character is null)
            {
                return null;
            }

            held.Add(character);
            return character.ExpandToEnclosingUnit(CharacterUnit) >= 0 && BoundsOf(character) is { } bounds ? new CaretFound(bounds, CaretStep.SelectionCharacter) : null;
        }
        finally
        {
            for (var at = held.Count - 1; at >= 0; at--)
            {
                Marshal.ReleaseComObject(held[at]);
            }
        }
    }

    private static IUIAutomation CreateAutomation()
    {
        try
        {
            return (IUIAutomation)new CUIAutomation8();
        }
        catch (Exception)
        {
            return (IUIAutomation)new CUIAutomation();
        }
    }

    internal static (bool Supported, uint ConnectionTimeoutMs, uint TransactionTimeoutMs) ConfigureTimeouts(object automation, TimeSpan bound)
    {
        if (automation is not IUIAutomation2 automation2)
        {
            return (false, 0, 0);
        }

        var timeoutMs = (uint)Math.Clamp((long)Math.Ceiling(bound.TotalMilliseconds), 1, uint.MaxValue);
        automation2.PutConnectionTimeout(timeoutMs);
        automation2.PutTransactionTimeout(timeoutMs);
        automation2.GetConnectionTimeout(out var connection);
        automation2.GetTransactionTimeout(out var transaction);
        return (true, connection, transaction);
    }

    internal static (bool Supported, uint ConnectionTimeoutMs, uint TransactionTimeoutMs) ProbeUiAutomationTimeouts(TimeSpan bound)
    {
        var automation = CreateAutomation();
        try
        {
            return ConfigureTimeouts(automation, bound);
        }
        finally
        {
            Marshal.ReleaseComObject(automation);
        }
    }

    internal static bool RootMatchesProcess(uint rootProcess, uint process, uint focusedProcess) =>
        rootProcess != 0 && (rootProcess == process || rootProcess == focusedProcess);

    /// <summary>
    /// Verifies that an element's nearest non-zero <c>NativeWindowHandle</c> (walking UIA ancestors) has
    /// <c>GA_ROOT == root</c>, admitting cross-process WebView2/<c>CoreWindow</c> children while rejecting sibling
    /// top-level windows and foreign roots.
    /// </summary>
    internal static bool ElementContainedInRoot(nint root, IEnumerable<nint> ancestorHandles, Func<nint, nint> rootOf)
    {
        foreach (var hwnd in ancestorHandles)
        {
            if (hwnd != 0)
            {
                return rootOf(hwnd) == root;
            }
        }

        return false;
    }

    private static bool ElementBelongsToRoot(IUIAutomation automation, IUIAutomationElement element, nint root, List<object> held)
    {
        return ElementContainedInRoot(root, AncestorNativeWindowHandles(automation, element, held), hwnd => GetAncestor(hwnd, RootAncestor));
    }

    private static IEnumerable<nint> AncestorNativeWindowHandles(IUIAutomation automation, IUIAutomationElement element, List<object> held)
    {
        var own = NativeWindowHandleOf(element);
        if (own != 0)
        {
            yield return own;
            yield break;
        }

        if (automation.GetControlViewWalker(out var walker) < 0 || walker is null)
        {
            yield break;
        }

        held.Add(walker);
        var current = element;
        for (var hop = 0; hop < MaxAncestorHops; hop++)
        {
            if (walker.GetParentElement(current, out var parent) < 0 || parent is null)
            {
                yield break;
            }

            held.Add(parent);
            var hwnd = NativeWindowHandleOf(parent);
            if (hwnd != 0)
            {
                yield return hwnd;
                yield break;
            }

            current = parent;
        }
    }

    private static nint NativeWindowHandleOf(IUIAutomationElement element)
    {
        if (element.GetCurrentPropertyValue(NativeWindowHandleProperty, out var raw) < 0 || raw is null)
        {
            return 0;
        }

        return raw switch
        {
            int h => (nint)h,
            nint h => h,
            long h => (nint)h,
            _ => 0,
        };
    }

    /// <summary>A range's first rectangle, packed as left, top, width and height in physical screen coordinates; null for none.</summary>
    private static PixelRect? BoundsOf(IUIAutomationTextRange range)
    {
        if (range.GetBoundingRectangles(out var packed) < 0 || packed is not { Length: >= 4 })
        {
            return null;
        }

        var bounds = new PixelRect((int)Math.Round(packed[0]), (int)Math.Round(packed[1]), Math.Max(0, (int)Math.Round(packed[2])), (int)Math.Round(packed[3]));
        return bounds.Height > 0 ? bounds : null;
    }

    /// <summary>
    /// One step of the chain: another program's accessibility answers fail in whatever exception its HRESULT maps to,
    /// and a step that failed found no caret, so the chain goes on to the next (G1: "when no caret can be found").
    /// </summary>
    private static CaretFound? Attempt(Func<CaretFound?> step)
    {
        try
        {
            return step();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
