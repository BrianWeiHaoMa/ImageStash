using ImageStash.Media;
using ImageStash.Tests.Support;
using SkiaSharp;

namespace ImageStash.Tests.Media;

/// <summary>
/// G35's entry: a file that ends before its format's own end (PNG's IEND, GIF's trailer, JPEG's end-of-image marker,
/// the length WebP's RIFF header declares) is not whole, wherever it was cut; bytes after the end are tolerated.
/// </summary>
[TestClass]
public sealed class TruncationCheckTests
{
    [TestMethod]
    [DynamicData(nameof(MediaFixtures.Whole), typeof(MediaFixtures))]
    public void AWholeFileIsWholeAndNamesItsFormat(string fixture, ImageFormat format)
    {
        Assert.AreEqual(format, WholeFormat(MediaFixtures.Bytes(fixture)));
    }

    [TestMethod]
    [DynamicData(nameof(MediaFixtures.Whole), typeof(MediaFixtures))]
    public void AFileCutAnywhereIsNotWhole(string fixture, ImageFormat format)
    {
        var bytes = MediaFixtures.Bytes(fixture);
        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.IsNull(WholeFormat(bytes[..length]), $"{fixture} cut to {length} of {bytes.Length} bytes reads as a whole {format}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(MediaFixtures.Whole), typeof(MediaFixtures))]
    public void BytesAfterTheEndAreTolerated(string fixture, ImageFormat format)
    {
        var bytes = MediaFixtures.Bytes(fixture).Concat(Enumerable.Repeat((byte)0xFF, 100)).ToArray();

        Assert.AreEqual(format, WholeFormat(bytes));
    }

    [TestMethod]
    public void AJpegWhoseScanHoldsEveryByteValueIsWholeOnlyAtItsEnd()
    {
        // Noise makes scan data full of escaped 0xFF bytes and restart-like pairs; the walk must not stop inside it.
        using var noise = new SKBitmap(new SKImageInfo(48, 40, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var random = new Random(3);
        for (var y = 0; y < noise.Height; y++)
        {
            for (var x = 0; x < noise.Width; x++)
            {
                noise.SetPixel(x, y, new SKColor((uint)random.Next() | 0xFF000000));
            }
        }

        var bytes = noise.Encode(SKEncodedImageFormat.Jpeg, 100).ToArray();

        Assert.AreEqual(ImageFormat.Jpeg, WholeFormat(bytes));
        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.IsNull(WholeFormat(bytes[..length]), $"cut to {length} of {bytes.Length} bytes");
        }
    }

    [TestMethod]
    public void BytesOfNoFormatAreNotWhole()
    {
        var bytes = new byte[512];
        new Random(5).NextBytes(bytes);

        Assert.IsNull(WholeFormat(bytes));
        Assert.IsNull(WholeFormat([]));
    }

    [TestMethod]
    public void AGifWithAMalformedGraphicControlExtensionIsNotWhole()
    {
        var bytes = MediaFixtures.Bytes("animated.gif").ToArray();
        var secondGce = FindGraphicControlExtensions(bytes)[1];
        // Change the 4-byte GCE block size to 3 bytes (preserving the rest of the stream structure by removing 1 byte).
        var malformed = bytes[..(secondGce + 2)]
            .Concat([(byte)0x03])
            .Concat(bytes[(secondGce + 4)..])
            .ToArray();

        Assert.IsNull(WholeFormat(malformed));
    }

    [TestMethod]
    public void AGifWithZeroPaddingBetweenBlocksAndBeforeTrailerIsWhole()
    {
        var bytes = MediaFixtures.Bytes("animated.gif").ToArray();
        var secondGce = FindGraphicControlExtensions(bytes)[1];
        var padded = bytes[..secondGce]
            .Concat([(byte)0x00, (byte)0x00])
            .Concat(bytes[secondGce..^1])
            .Concat([(byte)0x00, (byte)0x3B])
            .ToArray();

        Assert.AreEqual(ImageFormat.Gif, WholeFormat(padded));
    }

    [TestMethod]
    public void AGifWithZeroPaddingBeforeTrailerDecodesAllFramesAndZeroBeforeSecondGceNeverSilentlyDropsFrames()
    {
        using var scratch = new ScratchFolder();
        var bytes = MediaFixtures.Bytes("animated.gif").ToArray();
        var secondGce = FindGraphicControlExtensions(bytes)[1];

        var paddedBeforeTrailer = bytes[..^1].Concat([(byte)0x00, (byte)0x3B]).ToArray();
        var trailerPath = scratch.File("padded-trailer.gif");
        File.WriteAllBytes(trailerPath, paddedBeforeTrailer);
        var trailerFacts = MediaDecoder.ReadFacts(trailerPath, "padded-trailer.gif", TestStash.ShortRetry);
        Assert.IsTrue(trailerFacts.Succeeded, trailerFacts.Failure?.Sentence);
        Assert.AreEqual(3, trailerFacts.Value!.Facts.FrameCount);

        // If SkWuffsCodec stops at frame 1 on a 0x00 before the second GCE, MediaDecoder refuses it as unreadable
        // rather than silently importing a 3-frame animation as a 1-frame still (F3, G12, G35).
        var paddedBeforeSecondGce = bytes[..secondGce].Concat([(byte)0x00]).Concat(bytes[secondGce..]).ToArray();
        var midPath = scratch.File("padded-mid.gif");
        File.WriteAllBytes(midPath, paddedBeforeSecondGce);
        var midFacts = MediaDecoder.ReadFacts(midPath, "padded-mid.gif", TestStash.ShortRetry);
        Assert.IsFalse(midFacts.Succeeded && midFacts.Value!.Facts.FrameCount == 1, "must never silently import a 3-frame GIF as a 1-frame still");
    }

    [TestMethod]
    public void AZeroPaddedTruncatedGifWithoutTrailerIsNotWhole()
    {
        var bytes = MediaFixtures.Bytes("animated.gif").ToArray();
        var truncated = bytes[..^1].Concat([(byte)0x00, (byte)0x00, (byte)0x00]).ToArray();

        Assert.IsNull(WholeFormat(truncated));
    }

    private static List<int> FindGraphicControlExtensions(byte[] bytes)
    {
        var found = new List<int>();
        for (var i = 0; i + 2 < bytes.Length; i++)
        {
            if (bytes[i] == 0x21 && bytes[i + 1] == 0xF9 && bytes[i + 2] == 0x04)
            {
                found.Add(i);
            }
        }

        return found;
    }

    private static ImageFormat? WholeFormat(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return TruncationCheck.WholeFormat(stream);
    }
}
