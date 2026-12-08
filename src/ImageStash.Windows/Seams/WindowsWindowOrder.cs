using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

/// <summary>
/// The window just in front of one of ImageStash's, found by walking Windows' z-order upwards from it past the windows
/// that do not stand on the screen (hidden, minimised, or cloaked, as a window on another virtual desktop is) and past
/// the windows it owns, a picker among them, which always stand just above it and go and come back with it; the walk
/// ends at the first topmost window, above which there are only topmost ones. Put back behind it, or behind the
/// foreground window when it no longer stands, with SetWindowPos, activating nothing.
/// </summary>
public sealed class WindowsWindowOrder : IWindowOrder
{
    private const uint GwHwndPrev = 3;
    private const uint GwOwner = 4;
    private const int MaxZOrderSteps = 4096;
    private const int MaxOwnerSteps = 256;
    private const int GwlExStyle = -20;
    private const long WsExTopmost = 0x00000008;
    private const uint DwmwaCloaked = 14;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int WhCbt = 5;
    private const int HcbtActivate = 5;
    private const int HcbtSetFocus = 9;
    private const long WsExNoActivate = 0x08000000;
    private const uint WmActivate = 0x0006;
    private const int WaInactive = 0;

    /// <summary>The windows a <see cref="WithoutActivating"/> showing runs for now, by handle. UI thread only.</summary>
    private static readonly HashSet<nint> showingInactive = [];

    /// <summary>The windows given the styles callback and the message hook <see cref="WithoutActivating"/> needs, once each.</summary>
    private readonly ConditionalWeakTable<Avalonia.Controls.Window, object> guarded = [];

    public nint? InFrontOf(Avalonia.Controls.Window window)
    {
        if (window.TryGetPlatformHandle() is not { } handle)
        {
            return null;
        }

        return InFrontOf(
            handle.Handle,
            hwnd => GetWindow(hwnd, GwHwndPrev),
            hwnd => GetWindow(hwnd, GwOwner),
            Topmost,
            Stands);
    }

    internal static nint? InFrontOf(
        nint target,
        Func<nint, nint> previousOf,
        Func<nint, nint> ownerOf,
        Func<nint, bool> isTopmost,
        Func<nint, bool> stands)
    {
        if (target == 0)
        {
            return null;
        }

        var visited = new HashSet<nint> { target };
        var above = previousOf(target);
        for (var steps = 0; above != 0 && steps < MaxZOrderSteps && visited.Add(above); steps++)
        {
            if (isTopmost(above))
            {
                return null;
            }

            if (stands(above) && !Owns(target, above, ownerOf))
            {
                return above;
            }

            above = previousOf(above);
        }

        return null;
    }

    public void PutBack(Avalonia.Controls.Window window, nint inFront)
    {
        if (window.TryGetPlatformHandle() is not { } handle)
        {
            return;
        }

        // The window in front now stands for one that went during the capture: it came in front of every other since.
        var behind = CanGoBehind(handle.Handle, inFront) ? inFront : GetForegroundWindow();
        if (CanGoBehind(handle.Handle, behind))
        {
            SetWindowPos(handle.Handle, behind, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
        }
    }

    public void WithoutActivating(Avalonia.Controls.Window window, Action show)
    {
        if (window.TryGetPlatformHandle() is not { Handle: var target } || target == 0)
        {
            show();
            return;
        }

        // Avalonia's Win32 WindowImpl.ShowWindow calls ShowWindow(SW_MAXIMIZE) even when ShowActivated is false,
        // which activates the window; a thread-local CBT hook refuses HCBT_ACTIVATE/HCBT_SETFOCUS for this handle
        // while still letting Windows maximise and show it (G3). Probed on build 26300, the hook alone is not enough
        // when ImageStash may come in front (a capture's Esc went to its overlay): Windows takes the foreground from the
        // app in front before asking the hook. WS_EX_NOACTIVATE while the showing runs keeps the foreground there, added
        // by Avalonia's styles callback too, since Avalonia rewrites the extended style as it shows; and the WM_ACTIVATE
        // Windows sends even so, without making the window active, is kept from Avalonia, which would read it active.
        if (guarded.TryAdd(window, window))
        {
            Win32Properties.AddWindowStylesCallback(window, (style, extended) => (style, showingInactive.Contains(target) ? extended | (uint)WsExNoActivate : extended));
            Win32Properties.AddWndProcHookCallback(window, ActivationNotTaken);
        }

        var front = GetForegroundWindow();
        nint hook = 0;
        CbtProcedure refuse = (code, wParam, lParam) =>
            code is HcbtActivate or HcbtSetFocus && wParam == target
                ? 1
                : CallNextHookEx(hook, code, wParam, lParam);
        hook = SetWindowsHookExW(WhCbt, refuse, 0, GetCurrentThreadId());
        showingInactive.Add(target);
        SetWindowLongPtrW(target, GwlExStyle, GetWindowLongPtrW(target, GwlExStyle) | (nint)WsExNoActivate);
        try
        {
            show();
            if (hook == 0 && front != 0 && front != target && GetForegroundWindow() == target)
            {
                SetForegroundWindow(front);
            }
        }
        finally
        {
            showingInactive.Remove(target);
            SetWindowLongPtrW(target, GwlExStyle, GetWindowLongPtrW(target, GwlExStyle) & ~(nint)WsExNoActivate);
            if (hook != 0)
            {
                UnhookWindowsHookEx(hook);
            }

            GC.KeepAlive(refuse);
        }
    }

    /// <summary>
    /// A guarded window's message hook: while its <see cref="WithoutActivating"/> showing runs, a WM_ACTIVATE telling it
    /// it is active when Windows has not made it its thread's active window is not passed on. Every other message, and
    /// that one at any other time, goes on as if the hook were not there.
    /// </summary>
    private static nint ActivationNotTaken(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmActivate && (wParam & 0xFFFF) != WaInactive && showingInactive.Contains(window) && GetActiveWindow() != window)
        {
            handled = true;
        }

        return 0;
    }

    /// <summary>Whether <paramref name="window"/> can go directly behind <paramref name="other"/>: it stands, is neither topmost nor the desktop or a taskbar, and is neither the window nor one it owns.</summary>
    private static bool CanGoBehind(nint window, nint other) =>
        other != 0 && other != window && IsWindow(other) && Stands(other) && !Topmost(other) && !Owns(window, other) && !WindowsTarget.DesktopOrTaskbar(other);

    private static bool Owns(nint owner, nint window) => Owns(owner, window, hwnd => GetWindow(hwnd, GwOwner));

    internal static bool Owns(nint owner, nint window, Func<nint, nint> ownerOf)
    {
        if (owner == 0 || window == 0)
        {
            return false;
        }

        var visited = new HashSet<nint> { window };
        var up = ownerOf(window);
        for (var steps = 0; up != 0 && steps < MaxOwnerSteps; steps++)
        {
            if (up == owner)
            {
                return true;
            }

            if (!visited.Add(up))
            {
                return false;
            }

            up = ownerOf(up);
        }

        return false;
    }

    private static bool Topmost(nint window) => (GetWindowLongPtrW(window, GwlExStyle) & (nint)WsExTopmost) != 0;

    private static bool Stands(nint window) =>
        IsWindowVisible(window) && !IsIconic(window) && !(DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWindowLongPtrW(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private delegate nint CbtProcedure(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWindowsHookExW(int hook, CbtProcedure procedure, nint module, uint thread);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
