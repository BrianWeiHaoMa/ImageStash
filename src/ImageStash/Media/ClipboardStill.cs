using ImageStash.Files;

namespace ImageStash.Media;

/// <summary>
/// A still's two clipboard forms beside its file (Composition, Media; G8): its PNG bytes, which are the file's own when
/// it is a PNG and otherwise its picture encoded as PNG, losslessly; and its full-size frame in the boundary pixel
/// contract, for the bitmap, transparency kept.
/// </summary>
public sealed record ClipboardStill(byte[] Png, MediaFrame Frame, object? FileIdentity = null)
{
    /// <summary>
    /// The clipboard forms of the still at <paramref name="path"/>, read through Media's boundary in one file open so
    /// the PNG bytes, decoded frame, and optional <paramref name="identify"/> handle identity all come from the same
    /// file revision; a file that does not decode is unreadable and a held one is retried for
    /// <paramref name="heldFileRetry"/>; failures name <paramref name="name"/> and are never thrown (G8, G35).
    /// </summary>
    public static Outcome<ClipboardStill> Read(string path, string name, TimeSpan heldFileRetry, Func<FileStream, object?>? identify = null) =>
        Read(path, name, heldFileRetry, identify, readBytes: null);

    internal static Outcome<ClipboardStill> Read(string path, string name, TimeSpan heldFileRetry, Func<FileStream, object?>? identify, Func<FileStream, byte[]>? readBytes)
    {
        var opened = MediaDecoder.OpenStill(path, name, heldFileRetry, identify, readBytes);
        if (!opened.Succeeded)
        {
            return opened.Failure;
        }

        var (decoder, pngBytes, identity) = opened.Value!;
        using (decoder)
        {
            // G8: animated items go as files only; if an animated file replaced a still before open, refuse as changed.
            if (decoder.FrameCount > 1)
            {
                return new Failure("Read the picture", name, MediaDecoder.ChangedReason);
            }

            // A bound of the longer edge gives the frame at full size, never enlarged.
            var frame = decoder.NextFrame(Math.Max(decoder.Width, decoder.Height));
            if (!frame.Succeeded)
            {
                return frame.Failure;
            }

            var png = pngBytes is not null ? Outcome<byte[]>.Of(pngBytes) : PngEncoder.Encode(frame.Value!, name);
            return png.Succeeded ? Outcome<ClipboardStill>.Of(new ClipboardStill(png.Value!, frame.Value!, identity)) : png.Failure;
        }
    }
}
