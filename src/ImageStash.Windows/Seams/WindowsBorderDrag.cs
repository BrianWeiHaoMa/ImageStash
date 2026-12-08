using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

/// <summary>
/// Answers WM_SIZING, which only a drag of the border sends, with the rectangle held at the client's minimum plus the
/// frame the window has now. Avalonia 12.1.4 tells Windows a minimum whose frame is the system DPI's, too small on a
/// display of another scaling, and has its layout grow the window back from its top-left: a dragged left or top edge
/// past the minimum would walk the window instead of stopping it. The client is also given a length Avalonia keeps
/// (<see cref="Kept"/>), so its layout never moves the edge opposite the dragged one.
/// </summary>
public sealed class WindowsBorderDrag : IBorderDrag
{
    internal const uint WmGetMinMaxInfo = 0x0024;
    internal const uint WmSizing = 0x0214;

    private const int EdgeLeft = 1;
    private const int EdgeRight = 2;
    private const int EdgeTop = 3;
    private const int EdgeTopLeft = 4;
    private const int EdgeTopRight = 5;
    private const int EdgeBottom = 6;
    private const int EdgeBottomLeft = 7;
    private const int EdgeBottomRight = 8;

    public void StopAtMinimum(Avalonia.Controls.Window window) =>
        Win32Properties.AddWndProcHookCallback(window, (nint handle, uint message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message == WmGetMinMaxInfo)
            {
                // A window with no decorations has no frame. Avalonia 12.1.4 changes a hidden window's style without having
                // Windows recalculate its rectangles, so they still tell of the frame it had: read then, the flyout turned
                // from the pinned window would be held that much wider than its size.
                var frame = default(PixelSize);
                if (window.WindowDecorations != WindowDecorations.None && !TryFrame(handle, out frame))
                {
                    return 0;
                }

                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                Marshal.StructureToPtr(ApplyMinTrackSize(info, new Size(window.MinWidth, window.MinHeight), window.RenderScaling, frame), lParam, fDeleteOld: false);
                handled = true;
                return 0;
            }

            if (message != WmSizing || !TryFrame(handle, out var sizingFrame))
            {
                return 0;
            }

            var least = Least(new Size(window.MinWidth, window.MinHeight), window.RenderScaling, sizingFrame);
            var asked = Marshal.PtrToStructure<Rectangle>(lParam);
            var edge = (int)wParam;
            Marshal.StructureToPtr(Kept(Stopped(asked, edge, least), edge, sizingFrame, window.RenderScaling), lParam, fDeleteOld: false);
            handled = true;
            return 1;
        });

    private static bool TryFrame(nint handle, out PixelSize frame)
    {
        if (!GetWindowRect(handle, out var outer) || !GetClientRect(handle, out var client)
            || outer.Right <= outer.Left || outer.Bottom <= outer.Top)
        {
            frame = default;
            return false;
        }

        frame = new PixelSize(outer.Right - outer.Left - client.Right, outer.Bottom - outer.Top - client.Bottom);
        return true;
    }

    /// <summary>Updates <see cref="MinMaxInfo.MinTrackSize"/> to the exact DPI-scaled outer minimum track size (E1, G2).</summary>
    internal static MinMaxInfo ApplyMinTrackSize(MinMaxInfo info, Size minimum, double scaling, PixelSize frame)
    {
        var least = Least(minimum, scaling, frame);
        info.MinTrackSize = new Point { X = least.Width, Y = least.Height };
        return info;
    }

    /// <summary>The whole window at the client's <paramref name="minimum"/>: rounded up, so the client is never short of it and the layout grows nothing back.</summary>
    internal static PixelSize Least(Size minimum, double scaling, PixelSize frame) =>
        new((int)Math.Ceiling(minimum.Width * scaling) + frame.Width, (int)Math.Ceiling(minimum.Height * scaling) + frame.Height);

    /// <summary><paramref name="asked"/> no smaller than <paramref name="least"/>, the dragged <paramref name="edge"/>'s side giving way and the opposite one left where it is.</summary>
    internal static Rectangle Stopped(Rectangle asked, int edge, PixelSize least)
    {
        var stopped = asked;
        if (asked.Right - asked.Left < least.Width)
        {
            if (edge is EdgeLeft or EdgeTopLeft or EdgeBottomLeft)
            {
                stopped.Left = asked.Right - least.Width;
            }
            else if (edge is EdgeRight or EdgeTopRight or EdgeBottomRight)
            {
                stopped.Right = asked.Left + least.Width;
            }
        }

        if (asked.Bottom - asked.Top < least.Height)
        {
            if (edge is EdgeTop or EdgeTopLeft or EdgeTopRight)
            {
                stopped.Top = asked.Bottom - least.Height;
            }
            else if (edge is EdgeBottom or EdgeBottomLeft or EdgeBottomRight)
            {
                stopped.Bottom = asked.Top + least.Height;
            }
        }

        return stopped;
    }

    /// <summary>
    /// <paramref name="rectangle"/> with a client Avalonia 12.1.4 keeps as it is: it lays a client of c pixels out at
    /// c / scaling units and sizes the window back to (int)(c / scaling × scaling) from its top-left, a pixel short at
    /// some lengths at 175 %, which would move the edge opposite a dragged left or top one. The dragged side gives the pixel.
    /// </summary>
    internal static Rectangle Kept(Rectangle rectangle, int edge, PixelSize frame, double scaling)
    {
        var kept = rectangle;
        while (!Keeps(kept.Right - kept.Left - frame.Width, scaling) && edge is not (EdgeTop or EdgeBottom))
        {
            if (edge is EdgeLeft or EdgeTopLeft or EdgeBottomLeft)
            {
                kept.Left--;
            }
            else
            {
                kept.Right++;
            }
        }

        while (!Keeps(kept.Bottom - kept.Top - frame.Height, scaling) && edge is not (EdgeLeft or EdgeRight))
        {
            if (edge is EdgeTop or EdgeTopLeft or EdgeTopRight)
            {
                kept.Top--;
            }
            else
            {
                kept.Bottom++;
            }
        }

        return kept;
    }

    private static bool Keeps(int client, double scaling) => (int)(client / scaling * scaling) == client;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rectangle rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rectangle rectangle);
}
