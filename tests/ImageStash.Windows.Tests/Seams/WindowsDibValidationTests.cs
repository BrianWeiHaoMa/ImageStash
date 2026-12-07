using ImageStash.Media;
using ImageStash.Windows.Seams;
using static ImageStash.Windows.Tests.Seams.WindowsDibTests;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Sibling checks for <see cref="WindowsDib"/> covering truncated BI_RLE8/BI_RLE4 streams, biSizeImage bounds,
/// explicit zero-alpha V4/V5 BI_BITFIELDS headers, and duplicate-masks-table provenance with trailing slack (F3, G13, G35).
/// </summary>
[TestClass]
public sealed class WindowsDibValidationTests
{
    private const uint Rgb = 0;
    private const uint Rle8 = 1;
    private const uint Rle4 = 2;
    private const uint Bitfields = 3;
    private static readonly uint[] Bgra = [0x00FF0000, 0x0000FF00, 0x000000FF];

    [TestMethod]
    [DataRow(new byte[] { 0x01 }, DisplayName = "dangling command byte")]
    [DataRow(new byte[] { 0x00, 0x02 }, DisplayName = "delta missing both offsets")]
    [DataRow(new byte[] { 0x00, 0x02, 0x01 }, DisplayName = "delta missing dy")]
    [DataRow(new byte[] { 0x00, 0x04, 0x01, 0x02 }, DisplayName = "absolute run truncated mid-pixels")]
    [DataRow(new byte[] { 0x00, 0x03, 0x01, 0x02, 0x03 }, DisplayName = "odd absolute run missing pad and EOB")]
    [DataRow(new byte[] { 0x00, 0x03, 0x01, 0x02, 0x03, 0x00, 0x01 }, DisplayName = "odd absolute run missing word-alignment pad before EOB")]
    [DataRow(new byte[] { 0x04, 0x01 }, DisplayName = "encoded run without EOB")]
    [DataRow(new byte[0], DisplayName = "empty stream without EOB")]
    public void TruncatedRle8StreamsAreRefusedAsUnreadable(byte[] stream)
    {
        var dib = Concat(Header(40, 4, 1, 8, Rle8, colorsUsed: 4), Dwords(0x00000000, 0x00FF0000, 0x0000FF00, 0x000000FF), stream);

        AssertUnreadable(dib);
    }

    [TestMethod]
    [DataRow(new byte[] { 0x04 }, DisplayName = "dangling command byte")]
    [DataRow(new byte[] { 0x00, 0x02, 0x01 }, DisplayName = "delta missing dy")]
    [DataRow(new byte[] { 0x00, 0x05, 0x12, 0x34 }, DisplayName = "absolute run truncated mid-nibbles")]
    [DataRow(new byte[] { 0x00, 0x05, 0x12, 0x34, 0x50 }, DisplayName = "odd-byte absolute run missing pad and EOB")]
    [DataRow(new byte[] { 0x00, 0x05, 0x12, 0x34, 0x50, 0x00, 0x01 }, DisplayName = "odd-byte absolute run missing word-alignment pad before EOB")]
    [DataRow(new byte[] { 0x04, 0x12 }, DisplayName = "encoded run without EOB")]
    public void TruncatedRle4StreamsAreRefusedAsUnreadable(byte[] stream)
    {
        var table = Enumerable.Range(0, 16).Select(i => (uint)(i * 0x101010)).ToArray();
        var dib = Concat(Header(40, 5, 1, 4, Rle4), Dwords(table), stream);

        AssertUnreadable(dib);
    }

    [TestMethod]
    public void RleEobPastDeclaredSizeImageInsideLargerBufferIsRefused()
    {
        // EOB (00 01) sits at bytes 2..3 while biSizeImage declares only 2 bytes inside a larger buffer.
        var rle8 = Concat(Header(40, 2, 1, 8, Rle8, sizeImage: 2, colorsUsed: 2), Dwords(0x00000000, 0x00FF0000), [0x02, 0x01, 0x00, 0x01]);
        AssertUnreadable(rle8);

        var table = Enumerable.Range(0, 16).Select(i => (uint)(i * 0x101010)).ToArray();
        var rle4 = Concat(Header(40, 2, 1, 4, Rle4, sizeImage: 2), Dwords(table), [0x02, 0x12, 0x00, 0x01]);
        AssertUnreadable(rle4);
    }

    [TestMethod]
    public void StatedSizeImageExceedingRemainingBytesIsRefused()
    {
        var uncompressed = Concat(Header(40, 2, 1, 32, Rgb, sizeImage: 12), new byte[8]);
        AssertUnreadable(uncompressed);

        var rle8 = Concat(Header(40, 2, 1, 8, Rle8, sizeImage: 10, colorsUsed: 2), Dwords(0x00000000, 0x00FF0000), [0x02, 0x01, 0x00, 0x01]);
        AssertUnreadable(rle8);

        var table = Enumerable.Range(0, 16).Select(i => (uint)(i * 0x101010)).ToArray();
        var rle4 = Concat(Header(40, 2, 1, 4, Rle4, sizeImage: 10), Dwords(table), [0x02, 0x12, 0x00, 0x01]);
        AssertUnreadable(rle4);
    }

    [TestMethod]
    public void ValidRleStreamsWithEndOfLineAfterLastRowDeltaAndWordAlignedAbsoluteRunsDecodeCleanly()
    {
        // RLE8 2x2 ending its top row with EOL (00 00) before EOB (00 01), with exact biSizeImage and trailing slack.
        byte[] rle8Stream = [0x02, 0x01, 0x00, 0x00, 0x02, 0x02, 0x00, 0x00, 0x00, 0x01];
        var rle8 = Concat(
            Header(40, 2, 2, 8, Rle8, sizeImage: (uint)rle8Stream.Length, colorsUsed: 3),
            Dwords(0x00000000, 0x00FF0000, 0x0000FF00),
            rle8Stream,
            [0xFF, 0xFF]);

        AssertFrame(rle8, 2, 2,
            0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF,
            0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF);

        // RLE8 3x2 with a delta move (1 right, 1 up) and early EOB leaves skipped pixels transparent.
        byte[] rle8Delta = [0x00, 0x02, 0x01, 0x01, 0x01, 0x01, 0x00, 0x01];
        var deltaDib = Concat(Header(40, 3, 2, 8, Rle8, sizeImage: (uint)rle8Delta.Length, colorsUsed: 2), Dwords(0x00000000, 0x00FF0000), rle8Delta);

        AssertFrame(deltaDib, 3, 2,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00);

        // RLE4 5x1 with a 5-pixel absolute run (3 bytes + 1 word-alignment pad byte) then EOB.
        var table = Enumerable.Range(0, 16).Select(i => (uint)(i * 0x101010)).ToArray();
        byte[] rle4Stream = [0x00, 0x05, 0x12, 0x34, 0x50, 0x00, 0x00, 0x01];
        var rle4 = Concat(Header(40, 5, 1, 4, Rle4, sizeImage: (uint)rle4Stream.Length), Dwords(table), rle4Stream);

        var gray = Converted(rle4, 5, 1).Pixels.Chunk(4).Select(pixel => pixel[0] / 0x10).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, gray);
    }

    [TestMethod]
    [DataRow(108, DisplayName = "BITMAPV4HEADER")]
    [DataRow(124, DisplayName = "BITMAPV5HEADER")]
    public void ExplicitZeroAlphaV4AndV5BitfieldsIgnoreNonzeroFourthBytes(int headerSize)
    {
        var dib = Concat(
            Header(headerSize, 2, 1, 32, Bitfields, sizeImage: 8, masks: [.. Bgra, 0]),
            [0x10, 0x20, 0x30, 0x80, 0x40, 0x50, 0x60, 0x42]);

        AssertFrame(dib, 2, 1, 0x10, 0x20, 0x30, 0xFF, 0x40, 0x50, 0x60, 0xFF);
        AssertFrame(dib, 2, 1, fromSynthesizedBitmap: false, 0x10, 0x20, 0x30, 0xFF, 0x40, 0x50, 0x60, 0xFF);
    }

    [TestMethod]
    [DataRow(0u, DisplayName = "biSizeImage 0")]
    [DataRow(16u, DisplayName = "biSizeImage equals rowBytes")]
    public void SynthesizedBitmapV5WithDuplicateMasksAndZeroAlphaMaskPreservesAlpha(uint sizeImage)
    {
        // CF_BITMAP -> CF_DIBV5 synthesis carries the 12-byte duplicate masks table and straight alpha in the 4th byte,
        // even when GlobalSize adds trailing slack and biSizeImage is set.
        var dib = Concat(
            Header(124, 2, 2, 32, Bitfields, sizeImage: sizeImage, masks: [.. Bgra, 0]),
            Dwords(Bgra),
            [0x00, 0xFF, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
            [0xD3, 0xD3, 0xD3, 0x00, 0xE9, 0x69, 0x69, 0x80],
            new byte[12]);

        AssertFrame(dib, 2, 2, fromSynthesizedBitmap: true,
            0xD3, 0xD3, 0xD3, 0x00, 0xE9, 0x69, 0x69, 0x80,
            0x00, 0xFF, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);
    }

    [TestMethod]
    [DataRow(108, DisplayName = "BITMAPV4HEADER")]
    [DataRow(124, DisplayName = "BITMAPV5HEADER")]
    public void HoldsMasksTableDoesNotSkipPixelsWhenNonSynthesizedOrSizedBitfieldsHasTrailingSlack(int headerSize)
    {
        // First three pixels equal the RGB masks (0x00FF0000, 0x0000FF00, 0x000000FF), fourth is white, plus 12 bytes of slack.
        var pixels = Dwords(0x00FF0000, 0x0000FF00, 0x000000FF, 0x00FFFFFF);
        var unsized = Concat(Header(headerSize, 4, 1, 32, Bitfields, sizeImage: 0, masks: [.. Bgra, 0]), pixels, new byte[12]);
        var sized = Concat(Header(headerSize, 4, 1, 32, Bitfields, sizeImage: 16, masks: [.. Bgra, 0]), pixels, new byte[12]);

        byte[] expected =
        [
            0x00, 0x00, 0xFF, 0xFF,
            0x00, 0xFF, 0x00, 0xFF,
            0xFF, 0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF,
        ];

        AssertFrame(unsized, 4, 1, fromSynthesizedBitmap: false, expected);
        AssertFrame(sized, 4, 1, fromSynthesizedBitmap: null, expected);
        AssertFrame(sized, 4, 1, fromSynthesizedBitmap: false, expected);
    }

    private static void AssertFrame(byte[] dib, int width, int height, params byte[] pixels) =>
        AssertFrame(dib, width, height, fromSynthesizedBitmap: null, pixels);

    private static void AssertFrame(byte[] dib, int width, int height, bool? fromSynthesizedBitmap, params byte[] pixels) =>
        CollectionAssert.AreEqual(pixels, Converted(dib, width, height, fromSynthesizedBitmap).Pixels);

    private static MediaFrame Converted(byte[] dib, int width, int height, bool? fromSynthesizedBitmap = null)
    {
        var converted = WindowsDib.Convert(dib, fromSynthesizedBitmap);
        Assert.IsTrue(converted.Succeeded, converted.Failure?.Sentence);
        var frame = converted.Value!;
        Assert.AreEqual((width, height, 0), (frame.Width, frame.Height, frame.DurationMs));
        return frame;
    }

    private static void AssertUnreadable(byte[] dib)
    {
        var converted = WindowsDib.Convert(dib);
        Assert.IsFalse(converted.Succeeded, "expected unreadable failure");
        Assert.IsNotNull(converted.Failure);
        Assert.AreEqual(("Paste", "the clipboard"), (converted.Failure.Action, converted.Failure.Subject));
        Assert.StartsWith("its picture could not be read:", converted.Failure.Reason);
    }
}
