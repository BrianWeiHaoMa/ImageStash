using System.Runtime.InteropServices;

namespace ImageStash.Windows.Seams;

public static partial class WindowsCaret
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public Rectangle CaretRectangle;
    }

    // The interfaces below declare every slot before the last one called, in the order of the type libraries Windows
    // carries (oleacc.dll for IAccessible, a dual interface; UIAutomationCore.dll for UI Automation, verified against
    // Windows SDK 10.0.22621.0 UIAutomationClient.h).

    [ComImport]
    [Guid("618736e0-3c3d-11cf-810c-00aa00389b71")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        [PreserveSig] int GetAccParent([MarshalAs(UnmanagedType.IDispatch)] out object? parent);
        [PreserveSig] int GetAccChildCount(out int count);
        [PreserveSig] int GetAccChild([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.IDispatch)] out object? found);
        [PreserveSig] int GetAccName([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? name);
        [PreserveSig] int GetAccValue([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? value);
        [PreserveSig] int GetAccDescription([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? description);
        [PreserveSig] int GetAccRole([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.Struct)] out object? role);
        [PreserveSig] int GetAccState([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.Struct)] out object? state);
        [PreserveSig] int GetAccHelp([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? help);
        [PreserveSig] int GetAccHelpTopic([MarshalAs(UnmanagedType.BStr)] out string? helpFile, [MarshalAs(UnmanagedType.Struct)] object child, out int topic);
        [PreserveSig] int GetAccKeyboardShortcut([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? shortcut);
        [PreserveSig] int GetAccFocus([MarshalAs(UnmanagedType.Struct)] out object? focus);
        [PreserveSig] int GetAccSelection([MarshalAs(UnmanagedType.Struct)] out object? selection);
        [PreserveSig] int GetAccDefaultAction([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? action);
        [PreserveSig] int AccSelect(int flags, [MarshalAs(UnmanagedType.Struct)] object child);
        [PreserveSig] int AccLocation(out int left, out int top, out int width, out int height, [MarshalAs(UnmanagedType.Struct)] object child);
    }

    [ComImport]
    [Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class CUIAutomation
    {
    }

    [ComImport]
    [Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
    private class CUIAutomation8
    {
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(IntPtr first, IntPtr second, out int same);
        [PreserveSig] int CompareRuntimeIds(IntPtr first, IntPtr second, out int same);
        [PreserveSig] int GetRootElement(out IntPtr root);
        [PreserveSig] int ElementFromHandle(IntPtr window, out IntPtr element);
        [PreserveSig] int ElementFromPoint(NativePoint point, out IntPtr element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement? element);
        [PreserveSig] int GetRootElementBuildCache(IntPtr cacheRequest, out IntPtr root);
        [PreserveSig] int ElementFromHandleBuildCache(IntPtr window, IntPtr cacheRequest, out IntPtr element);
        [PreserveSig] int ElementFromPointBuildCache(NativePoint point, IntPtr cacheRequest, out IntPtr element);
        [PreserveSig] int GetFocusedElementBuildCache(IntPtr cacheRequest, out IntPtr element);
        [PreserveSig] int CreateTreeWalker(IntPtr condition, out IntPtr walker);
        [PreserveSig] int GetControlViewWalker(out IUIAutomationTreeWalker? walker);
    }

    // IUIAutomation2 inherits all 55 IUIAutomation methods (vtable slots 3..57) before its own 6 methods (slots 58..63),
    // verified against Windows SDK 10.0.22621.0 UIAutomationClient.h IUIAutomation2Vtbl.
    [ComImport]
    [Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomation2
    {
        void _IUIAutomationSlot03(); void _IUIAutomationSlot04(); void _IUIAutomationSlot05(); void _IUIAutomationSlot06(); void _IUIAutomationSlot07();
        void _IUIAutomationSlot08(); void _IUIAutomationSlot09(); void _IUIAutomationSlot10(); void _IUIAutomationSlot11(); void _IUIAutomationSlot12();
        void _IUIAutomationSlot13(); void _IUIAutomationSlot14(); void _IUIAutomationSlot15(); void _IUIAutomationSlot16(); void _IUIAutomationSlot17();
        void _IUIAutomationSlot18(); void _IUIAutomationSlot19(); void _IUIAutomationSlot20(); void _IUIAutomationSlot21(); void _IUIAutomationSlot22();
        void _IUIAutomationSlot23(); void _IUIAutomationSlot24(); void _IUIAutomationSlot25(); void _IUIAutomationSlot26(); void _IUIAutomationSlot27();
        void _IUIAutomationSlot28(); void _IUIAutomationSlot29(); void _IUIAutomationSlot30(); void _IUIAutomationSlot31(); void _IUIAutomationSlot32();
        void _IUIAutomationSlot33(); void _IUIAutomationSlot34(); void _IUIAutomationSlot35(); void _IUIAutomationSlot36(); void _IUIAutomationSlot37();
        void _IUIAutomationSlot38(); void _IUIAutomationSlot39(); void _IUIAutomationSlot40(); void _IUIAutomationSlot41(); void _IUIAutomationSlot42();
        void _IUIAutomationSlot43(); void _IUIAutomationSlot44(); void _IUIAutomationSlot45(); void _IUIAutomationSlot46(); void _IUIAutomationSlot47();
        void _IUIAutomationSlot48(); void _IUIAutomationSlot49(); void _IUIAutomationSlot50(); void _IUIAutomationSlot51(); void _IUIAutomationSlot52();
        void _IUIAutomationSlot53(); void _IUIAutomationSlot54(); void _IUIAutomationSlot55(); void _IUIAutomationSlot56(); void _IUIAutomationSlot57();
        [PreserveSig] int GetAutoSetFocus(out int autoSetFocus);
        [PreserveSig] int PutAutoSetFocus(int autoSetFocus);
        [PreserveSig] int GetConnectionTimeout(out uint timeout);
        [PreserveSig] int PutConnectionTimeout(uint timeout);
        [PreserveSig] int GetTransactionTimeout(out uint timeout);
        [PreserveSig] int PutTransactionTimeout(uint timeout);
    }

    [ComImport]
    [Guid("4042c624-389c-4afc-a630-9df854a541fc")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTreeWalker
    {
        [PreserveSig] int GetParentElement(IUIAutomationElement element, out IUIAutomationElement? parent);
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out IntPtr runtimeId);
        [PreserveSig] int FindFirst(int scope, IntPtr condition, out IntPtr found);
        [PreserveSig] int FindAll(int scope, IntPtr condition, out IntPtr found);
        [PreserveSig] int FindFirstBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IntPtr found);
        [PreserveSig] int FindAllBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IntPtr found);
        [PreserveSig] int BuildUpdatedCache(IntPtr cacheRequest, out IntPtr updated);
        [PreserveSig] int GetCurrentPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [PreserveSig] int GetCurrentPropertyValueEx(int property, int ignoreDefault, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [PreserveSig] int GetCachedPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [PreserveSig] int GetCachedPropertyValueEx(int property, int ignoreDefault, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [PreserveSig] int GetCurrentPatternAs(int pattern, in Guid iid, out IntPtr found);
        [PreserveSig] int GetCachedPatternAs(int pattern, in Guid iid, out IntPtr found);
        [PreserveSig] int GetCurrentPattern(int pattern, [MarshalAs(UnmanagedType.IUnknown)] out object? found);
    }

    [ComImport]
    [Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextPattern
    {
        [PreserveSig] int RangeFromPoint(NativePoint point, out IntPtr range);
        [PreserveSig] int RangeFromChild(IntPtr child, out IntPtr range);
        [PreserveSig] int GetSelection(out IUIAutomationTextRangeArray? ranges);
    }

    [ComImport]
    [Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRangeArray
    {
        [PreserveSig] int GetLength(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationTextRange? range);
    }

    [ComImport]
    [Guid("a543cc6a-f4ae-494b-8239-c814481187a8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRange
    {
        [PreserveSig] int Clone(out IUIAutomationTextRange? copy);
        [PreserveSig] int Compare(IntPtr range, out int same);
        [PreserveSig] int CompareEndpoints(int endpoint, IUIAutomationTextRange range, int targetEndpoint, out int order);
        [PreserveSig] int ExpandToEnclosingUnit(int unit);
        [PreserveSig] int FindAttribute(int attribute, [MarshalAs(UnmanagedType.Struct)] object value, int backward, out IntPtr found);
        [PreserveSig] int FindText([MarshalAs(UnmanagedType.BStr)] string text, int backward, int ignoreCase, out IntPtr found);
        [PreserveSig] int GetAttributeValue(int attribute, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [PreserveSig] int GetBoundingRectangles([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[]? rectangles);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("oleacc.dll", ExactSpelling = true)]
    private static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);
}
