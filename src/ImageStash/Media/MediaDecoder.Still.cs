using System.Security.Cryptography;
using ImageStash.Files;
using SkiaSharp;

namespace ImageStash.Media;

public sealed partial class MediaDecoder
{
    /// <summary>
    /// Opens a single still at <paramref name="path"/> once for clipboard handoff (G8, G35): captures the open
    /// handle's identity via <paramref name="identify"/> before the handle closes, reads a PNG's raw bytes once from
    /// that same handle (catching <see cref="OutOfMemoryException"/>) and decodes from those exact bytes so the PNG
    /// stream, bitmap, and file identity always come from one revision of the file.
    /// </summary>
    internal static Outcome<(MediaDecoder Decoder, byte[]? PngBytes, object? FileIdentity)> OpenStill(
        string path,
        string name,
        TimeSpan heldFileRetry,
        Func<FileStream, object?>? identify,
        Func<FileStream, byte[]>? readBytes = null)
    {
        try
        {
            var opened = HeldFileRetry.Run(Action, path, heldFileRetry, () =>
            {
                var source = Source.OpenCore(path, hash: false, inMemory: false, identify, readBytes ?? ReadWholeBytes, out _, out var pngBytes, out var identity);
                return source is null ? ((Source Source, byte[]? PngBytes, object? FileIdentity)?)null : (source, pngBytes, identity);
            });
            if (!opened.Succeeded)
            {
                return opened.Failure with { Subject = name };
            }

            if (opened.Value is not var (source, pngBytes, identity))
            {
                return Unreadable(name);
            }

            if (Allocate(new SKImageInfo(source.Codec.Info.Width, source.Codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, Srgb)) is not { } canvas)
            {
                source.Dispose();
                return Unreadable(name);
            }

            try
            {
                return Outcome<(MediaDecoder, byte[]?, object?)>.Of((new MediaDecoder(path, name, heldFileRetry, source, sha256: null, canvas), pngBytes, identity));
            }
            catch (Exception)
            {
                canvas.Dispose();
                source.Dispose();
                return Unreadable(name);
            }
        }
        catch (OutOfMemoryException)
        {
            return new Failure(Action, name, "there is not enough memory to read it");
        }
    }

    private bool MatchesInitial(Source reopened)
    {
        if (source.Identity is { } initial && (reopened.Identity is not { } current || !initial.Matches(current)))
        {
            return false;
        }

        if (reopened.Format != source.Format
            || reopened.Codec.Info.Width != canvas.Width
            || reopened.Codec.Info.Height != canvas.Height
            || EncodedOrientation.Of(reopened.Codec) != origin)
        {
            return false;
        }

        var reopenedFrames = reopened.Format == ImageFormat.Png ? 1 : Math.Max(1, reopened.Codec.FrameCount);
        return reopenedFrames == FrameCount && SameFrames(frames, reopened.Codec.FrameInfo);
    }

    private static bool SameFrames(SKCodecFrameInfo[] initial, SKCodecFrameInfo[] current)
    {
        if (initial.Length != current.Length)
        {
            return false;
        }

        for (var i = 0; i < initial.Length; i++)
        {
            if (initial[i].Duration != current[i].Duration
                || initial[i].RequiredFrame != current[i].RequiredFrame
                || initial[i].DisposalMethod != current[i].DisposalMethod
                || initial[i].AlphaType != current[i].AlphaType
                || initial[i].Blend != current[i].Blend
                || initial[i].FrameRect != current[i].FrameRect)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Portable source identity for unhashed held-file reopens: file length, timestamps, and a bounded SHA-256 over
    /// the first and last 4 KiB so even same-length, same-timestamp color-table or pixel swaps are caught.
    /// </summary>
    internal readonly struct SourceIdentity(long length, DateTime lastWriteUtc, DateTime creationUtc, byte[] sampleHash)
    {
        private const int SampleEdge = 4096;

        public long Length { get; } = length;

        public DateTime LastWriteUtc { get; } = lastWriteUtc;

        public DateTime CreationUtc { get; } = creationUtc;

        public byte[] SampleHash { get; } = sampleHash;

        public bool Matches(SourceIdentity other) =>
            Length == other.Length
            && LastWriteUtc == other.LastWriteUtc
            && CreationUtc == other.CreationUtc
            && SampleHash.AsSpan().SequenceEqual(other.SampleHash);

        public static SourceIdentity Of(FileStream file)
        {
            var length = file.Length;
            var lastWrite = File.GetLastWriteTimeUtc(file.SafeFileHandle);
            var creation = File.GetCreationTimeUtc(file.SafeFileHandle);
            var position = file.Position;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[SampleEdge];
            file.Position = 0;
            var head = file.ReadAtLeast(buffer, (int)Math.Min(SampleEdge, length), throwOnEndOfStream: false);
            hash.AppendData(buffer, 0, head);
            if (length > SampleEdge)
            {
                var tailStart = Math.Max(head, length - SampleEdge);
                file.Position = tailStart;
                var tail = file.ReadAtLeast(buffer, (int)Math.Min(SampleEdge, length - tailStart), throwOnEndOfStream: false);
                hash.AppendData(buffer, 0, tail);
            }

            file.Position = position;
            return new SourceIdentity(length, lastWrite, creation, hash.GetHashAndReset());
        }
    }

    private static byte[] ReadWholeBytes(FileStream file)
    {
        var remaining = file.Length - file.Position;
        if (remaining > Array.MaxLength)
        {
            throw new OutOfMemoryException();
        }

        using var buffer = new MemoryStream((int)Math.Max(0, remaining));
        file.CopyTo(buffer);
        return buffer.ToArray();
    }
}
