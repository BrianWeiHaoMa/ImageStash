using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ImageStash.Media;

/// <summary>A frame in the boundary pixel contract as Avalonia draws it on screen, for the grid, the preview, a capture card and the capture overlay.</summary>
public static class FrameBitmap
{
    public const string NoMemoryReason = "there is not enough memory to draw it";

    /// <summary>The frame's pixels copied row by row into a bitmap of its size, straight alpha kept (G6).</summary>
    public static Bitmap Of(MediaFrame frame)
    {
        var bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var pixels = bitmap.Lock();
            var rowBytes = frame.Width * 4;
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(frame.Pixels, y * rowBytes, pixels.Address + y * pixels.RowBytes, rowBytes);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Like <see cref="Of"/>, turning an <see cref="OutOfMemoryException"/> or invalid size into a named
    /// <see cref="Failure"/> (G35), disposing any partial bitmap so UI-thread callers never crash.
    /// </summary>
    public static Outcome<Bitmap> TryOf(MediaFrame frame, string subject, string action = "Read the picture")
    {
        var byteLength = 4L * frame.Width * frame.Height;
        if (frame.Width < 1 || frame.Height < 1 || byteLength > Array.MaxLength || frame.Pixels.LongLength < byteLength)
        {
            return NoMemory(subject, action);
        }

        try
        {
            return Outcome<Bitmap>.Of(Of(frame));
        }
        catch (OutOfMemoryException)
        {
            return NoMemory(subject, action);
        }
    }

    public static Failure NoMemory(string subject, string action = "Read the picture") => new(action, subject, NoMemoryReason);
}
