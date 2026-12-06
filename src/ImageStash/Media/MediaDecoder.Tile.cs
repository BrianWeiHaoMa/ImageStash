using System.Runtime.InteropServices;
using SkiaSharp;

namespace ImageStash.Media;

public sealed partial class MediaDecoder
{
    /// <summary>
    /// The next frame, center-cropped to cover a grid tile of <paramref name="tileWidth"/> ×
    /// <paramref name="tileHeight"/> physical pixels and scaled down to fit within those dimensions without enlarging
    /// (G6, E4): panoramic and tall pictures keep full center sharpness without allocating an uncropped full-width
    /// or full-height frame; null after the last frame.
    /// </summary>
    public Outcome<MediaFrame?> NextTileFrame(int tileWidth, int tileHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(tileHeight, 1);
        if (next == FrameCount)
        {
            return Outcome<MediaFrame?>.Of(null);
        }

        var decoded = Decode(next);
        if (!decoded.Succeeded)
        {
            return decoded.Failure;
        }

        return CopyOutTile(Duration(next++), tileWidth, tileHeight);
    }

    /// <summary>
    /// The center-cropped rectangle of a <paramref name="sourceWidth"/> × <paramref name="sourceHeight"/> picture that
    /// covers a <paramref name="tileWidth"/> × <paramref name="tileHeight"/> tile, and the output pixel dimensions
    /// (scaled down to fit the tile, never enlarged).
    /// </summary>
    internal static (int CropX, int CropY, int CropWidth, int CropHeight, int OutWidth, int OutHeight) TileCrop(
        int sourceWidth,
        int sourceHeight,
        int tileWidth,
        int tileHeight)
    {
        var coverScale = Math.Max((double)tileWidth / sourceWidth, (double)tileHeight / sourceHeight);
        var cropWidth = Math.Clamp((int)Math.Round(tileWidth / coverScale, MidpointRounding.AwayFromZero), 1, sourceWidth);
        var cropHeight = Math.Clamp((int)Math.Round(tileHeight / coverScale, MidpointRounding.AwayFromZero), 1, sourceHeight);
        var cropX = (sourceWidth - cropWidth) / 2;
        var cropY = (sourceHeight - cropHeight) / 2;

        if (cropWidth <= tileWidth && cropHeight <= tileHeight)
        {
            return (cropX, cropY, cropWidth, cropHeight, cropWidth, cropHeight);
        }

        var scale = Math.Min((double)tileWidth / cropWidth, (double)tileHeight / cropHeight);
        var outWidth = Math.Clamp((int)Math.Round(cropWidth * scale, MidpointRounding.AwayFromZero), 1, tileWidth);
        var outHeight = Math.Clamp((int)Math.Round(cropHeight * scale, MidpointRounding.AwayFromZero), 1, tileHeight);
        return (cropX, cropY, cropWidth, cropHeight, outWidth, outHeight);
    }

    private Outcome<MediaFrame?> CopyOutTile(int durationMs, int tileWidth, int tileHeight)
    {
        var (cropX, cropY, cropWidth, cropHeight, width, height) = TileCrop(Width, Height, tileWidth, tileHeight);
        var length = 4L * width * height;
        if (length > Array.MaxLength)
        {
            return new Failure(Action, name, "it is too large to hand over at that size");
        }

        try
        {
            var pixels = new byte[length];
            var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                var target = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul, Srgb);
                if (Upright() is not { } shown)
                {
                    return NoMemory();
                }

                using var composed = shown.PeekPixels();
                using var cropped = composed.ExtractSubset(SKRectI.Create(cropX, cropY, cropWidth, cropHeight));
                if (cropped is null)
                {
                    return NoMemory();
                }

                if (width == cropWidth && height == cropHeight)
                {
                    if (!cropped.ReadPixels(target, pinned.AddrOfPinnedObject(), target.RowBytes))
                    {
                        return NoMemory();
                    }

                    return Outcome<MediaFrame?>.Of(new MediaFrame(width, height, durationMs, pixels));
                }

                // Premultiply only the cropped subset so extreme-aspect pictures never allocate a full-size premul buffer.
                using var weightedBitmap = Allocate(new SKImageInfo(cropWidth, cropHeight, SKColorType.Bgra8888, SKAlphaType.Premul, Srgb));
                using var scaled = Allocate(target.WithAlphaType(SKAlphaType.Premul));
                if (weightedBitmap is null || scaled is null)
                {
                    return NoMemory();
                }

                using var weighted = weightedBitmap.PeekPixels();
                using var scaledPixels = scaled.PeekPixels();
                if (!cropped.ReadPixels(weighted.Info, weighted.GetPixels(), weighted.RowBytes)
                    || !weighted.ScalePixels(scaledPixels, Sampling)
                    || !scaledPixels.ReadPixels(target, pinned.AddrOfPinnedObject(), target.RowBytes))
                {
                    return NoMemory();
                }

                return Outcome<MediaFrame?>.Of(new MediaFrame(width, height, durationMs, pixels));
            }
            finally
            {
                pinned.Free();
            }
        }
        catch (OutOfMemoryException)
        {
            return NoMemory();
        }
    }
}
