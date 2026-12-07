using System.Runtime.InteropServices;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

public sealed partial class WindowsShortcuts
{
    private const uint RootAncestor = 2;
    private const uint SpiGetDefaultInputLang = 0x0059;
    private const int VkCapital = 0x14;

    /// <summary>Optional native hooks for deterministic seam tests.</summary>
    internal sealed record LayoutProbes
    {
        public Func<nint>? GetForegroundWindow { get; init; }
        public Func<nint, uint>? GetWindowThreadProcessId { get; init; }
        public Func<nint?>? GetFocusedWindow { get; init; }
        public Func<nint, nint>? GetRootAncestor { get; init; }
        public Func<nint, HostedWindow?>? FindHostedWindow { get; init; }
        public Func<uint, nint>? GetKeyboardLayout { get; init; }
        public Func<nint>? GetDefaultInputLang { get; init; }
        public Func<bool>? CapsLockOn { get; init; }
        public Func<Combination, nint, bool, ShortcutRefusal?>? Typing { get; init; }
        public Func<int, uint, uint, (bool Ok, int Error)>? RegisterHotKey { get; init; }
        public Action<int>? UnregisterHotKey { get; init; }
        public bool DisableTimer { get; init; }
    }

    /// <summary>
    /// The keyboard layout of the foreground thread for callers that need a concrete layout handle (S13), falling back
    /// to the system default input language when no foreground window exists.
    /// </summary>
    internal static nint ForegroundLayout()
    {
        var layout = SampleForegroundLayout();
        return layout != 0 ? layout : DefaultLayout();
    }

    /// <summary>
    /// Samples the foreground input thread's keyboard layout (S13): prefers <c>GetGUIThreadInfo(0)</c>'s focused child
    /// window when within the foreground window, else <see cref="HostedAppWindow"/>'s <c>CoreWindow</c> thread for
    /// <c>ApplicationFrameHost.exe</c>, else the foreground window's own thread. Returns <c>0</c> during transient
    /// null-foreground or dead-window transitions so periodic checks do not falsely release shortcuts; for a live thread
    /// whose <c>GetKeyboardLayout</c> returns <c>0</c> (such as a console window), returns <see cref="DefaultLayout"/>.
    /// </summary>
    internal static nint SampleForegroundLayout(LayoutProbes? probes = null)
    {
        var foreground = probes?.GetForegroundWindow is { } getForeground ? getForeground() : GetForegroundWindow();
        if (foreground == 0)
        {
            return 0;
        }

        var foregroundThread = ThreadOf(foreground, probes);
        if (foregroundThread == 0)
        {
            return 0;
        }

        var thread = foregroundThread;
        var focused = probes?.GetFocusedWindow is { } getFocused ? getFocused() : LiveFocusedWindow();
        if (focused is { } focus && focus != 0 && focus != foreground && Within(focus, foreground, probes))
        {
            var focusThread = ThreadOf(focus, probes);
            if (focusThread != 0)
            {
                thread = focusThread;
            }
        }
        else
        {
            var hosted = probes?.FindHostedWindow is { } findHosted ? findHosted(foreground) : HostedAppWindow.Find(foreground);
            if (hosted is { ThreadId: > 0 } app)
            {
                thread = app.ThreadId;
            }
        }

        var layout = probes?.GetKeyboardLayout is { } getLayout ? getLayout(thread) : GetKeyboardLayout(thread);
        return layout != 0 ? layout : DefaultLayout(probes);
    }

    /// <summary>The system default input language (<c>SPI_GETDEFAULTINPUTLANG</c>), else this thread's layout.</summary>
    internal static nint DefaultLayout(LayoutProbes? probes = null)
    {
        var layout = probes?.GetDefaultInputLang is { } getDefault ? getDefault() : LiveDefaultInputLang();
        if (layout != 0)
        {
            return layout;
        }

        return probes?.GetKeyboardLayout is { } getLayout ? getLayout(0) : GetKeyboardLayout(0);
    }

    internal static bool CapsLockOn() => (GetKeyState(VkCapital) & 1) != 0;

    private bool CurrentCapsLock() => probes?.CapsLockOn is { } caps ? caps() : CapsLockOn();

    private (bool Ok, int Error) RegisterNative(int id, uint modifiers, uint virtualKey)
    {
        if (probes?.RegisterHotKey is { } register)
        {
            return register(id, modifiers, virtualKey);
        }

        var ok = RegisterHotKey(0, id, modifiers, virtualKey);
        return (ok, ok ? 0 : Marshal.GetLastPInvokeError());
    }

    private void UnregisterNative(int id)
    {
        if (probes?.UnregisterHotKey is { } unregister)
        {
            unregister(id);
            return;
        }

        UnregisterHotKey(0, id);
    }

    private static uint ThreadOf(nint window, LayoutProbes? probes) =>
        probes?.GetWindowThreadProcessId is { } getThread ? getThread(window) : GetWindowThreadProcessId(window, 0);

    private static bool Within(nint window, nint root, LayoutProbes? probes)
    {
        if (window == 0 || root == 0)
        {
            return false;
        }

        if (window == root)
        {
            return true;
        }

        var ancestor = probes?.GetRootAncestor is { } getRoot ? getRoot(window) : GetAncestor(window, RootAncestor);
        return ancestor == root;
    }

    private static nint? LiveFocusedWindow()
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(0, ref info) ? info.Focus : null;
    }

    private static nint LiveDefaultInputLang() =>
        SystemParametersInfoW(SpiGetDefaultInputLang, 0, out var layout, 0) ? layout : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public NativeRect CaretBounds;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out nint value, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int virtualKey);
}
