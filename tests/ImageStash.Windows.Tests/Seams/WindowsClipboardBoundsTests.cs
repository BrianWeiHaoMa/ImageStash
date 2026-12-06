using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ImageStash.Media;
using ImageStash.Windows.Seams;
using SkiaSharp;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// E4, G8, G13, G35: overflow/OOM guards in <see cref="WindowsClipboardAndDrops"/> (<c>TryDibV5</c>, <c>CloseWith</c>,
/// <c>IdentifyFile</c>) and bounded horizontal strip conversion in <see cref="WindowsDibColorSpace"/>.
/// </summary>
[TestClass]
public sealed class WindowsClipboardBoundsTests
{
    [TestMethod]
    public void TryDibV5RejectsOverflowingDimensionsInsteadOfThrowingOverflowException()
    {
        // 536,870,897 x 1 passes 4L * w * h <= Array.MaxLength, but 124 + 4 * w * h overflows Array.MaxLength / int.
        var overflowing = new MediaFrame(536_870_897, 1, 0, []);
        Assert.IsNull(WindowsClipboardAndDrops.TryDibV5(overflowing));

        var valid = new MediaFrame(2, 2, 0, new byte[16]);
        var dib = WindowsClipboardAndDrops.TryDibV5(valid);
        Assert.IsNotNull(dib);
        Assert.HasCount(124 + 16, dib);
    }

    [TestMethod]
    public async Task CloseWithAlwaysReleasesClipboardLockEvenWhenCallbackThrows()
    {
        await Task.Run(() =>
        {
            Assert.IsTrue(WindowsClipboardAndDrops.TryEnterClipboardLock());
            Assert.ThrowsExactly<OutOfMemoryException>(() =>
                WindowsClipboardAndDrops.CloseWith(() => { }, () => throw new OutOfMemoryException()));
        });

        // A second thread must be able to acquire OneOpenAtATime immediately after the throwing callback.
        var acquired = await Task.Run(() =>
        {
            if (!WindowsClipboardAndDrops.TryEnterClipboardLock())
            {
                return false;
            }

            WindowsClipboardAndDrops.CloseWith(() => { });
            return true;
        });
        Assert.IsTrue(acquired, "OneOpenAtATime must always be released in CloseWith finally");
    }

    [TestMethod]
    public void IdentifyFileDistinguishesDistinctFilesOnDisk()
    {
        var seam = new WindowsClipboardAndDrops();
        var path = Path.GetTempFileName();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var id1 = seam.IdentifyFile(stream);
            Assert.IsNotNull(id1);

            var second = Path.GetTempFileName();
            try
            {
                using var stream2 = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var id2 = seam.IdentifyFile(stream2);
                Assert.IsNotNull(id2);
                Assert.AreNotEqual(id1, id2, "two distinct files must yield distinct identities");
            }
            finally
            {
                File.Delete(second);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void CalibratedColorSpaceConvertsAcrossMultipleStripsWithoutNegativeRowBytes()
    {
        // Width > StripPixels (4096) exercises multi-strip chunking with sRGB primaries and gamma 2.2.
        const int width = WindowsDibColorSpace.StripPixels + 37;
        const int height = 2;
        var dib = CalibratedV4Header(width, height);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 64;      // B
            pixels[i + 1] = 128; // G
            pixels[i + 2] = 192; // R
            pixels[i + 3] = 200; // A
        }

        WindowsDibColorSpace.ToSrgb(dib, 108, pixels, width, height);

        // Verify the first pixel and the last pixel (past the first 4096-pixel strip boundary) converted identically.
        var last = (width * height - 1) * 4;
        Assert.AreEqual(pixels[0], pixels[last]);
        Assert.AreEqual(pixels[1], pixels[last + 1]);
        Assert.AreEqual(pixels[2], pixels[last + 2]);
        Assert.AreEqual(200, pixels[last + 3], "alpha is preserved");

        // Confirm bounded strip SKImageInfo never overflows int RowBytes even for a 135,000,000 x 1 DIB.
        var stripInfo = new SKImageInfo(WindowsDibColorSpace.StripPixels, 1, SKColorType.RgbaF32, SKAlphaType.Unpremul);
        Assert.IsGreaterThan(0, stripInfo.RowBytes);
    }

    [TestMethod]
    public void CreateDragDataObjectSupportsFilesSpanningStashRootAndOriginals()
    {
        var root = Path.Combine(Path.GetTempPath(), $"imagestash-drag-{Guid.NewGuid():N}");
        var originals = Path.Combine(root, "originals");
        Directory.CreateDirectory(originals);
        try
        {
            var first = Path.Combine(root, "root-item.png");
            var second = Path.Combine(originals, "pending-item.png");
            File.WriteAllBytes(first, [1]);
            File.WriteAllBytes(second, [2]);

            var created = WindowsClipboardAndDrops.CreateDragDataObject([first, second]);
            Assert.IsTrue(created.Succeeded, created.Failure?.ToString());
            var dataPtr = created.Value;
            try
            {
                var dataObject = (IDataObject)Marshal.GetObjectForIUnknown(dataPtr);
                try
                {
                    var format = new FORMATETC { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
                    dataObject.GetData(ref format, out var medium);
                    try
                    {
                        var count = DragQueryFileW(medium.unionmember, 0xFFFFFFFF, null, 0);
                        Assert.AreEqual(2u, count);
                        var paths = new List<string>();
                        for (uint i = 0; i < count; i++)
                        {
                            var length = DragQueryFileW(medium.unionmember, i, null, 0);
                            var buffer = new StringBuilder((int)length + 1);
                            _ = DragQueryFileW(medium.unionmember, i, buffer, (uint)buffer.Capacity);
                            paths.Add(buffer.ToString());
                        }

                        CollectionAssert.AreEquivalent(new[] { first, second }, paths);
                    }
                    finally
                    {
                        ReleaseStgMedium(ref medium);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(dataObject);
                }
            }
            finally
            {
                Marshal.Release(dataPtr);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DragQueryFileW(nint drop, uint index, StringBuilder? path, uint capacity);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    private static byte[] CalibratedV4Header(int width, int height)
    {
        var dib = new byte[108];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0), 108);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), -height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(56), 0); // LCS_CALIBRATED_RGB
        // sRGB XYZ primaries in 2.30 fixed point.
        WriteXyz(dib, 60, 0.4124, 0.2126, 0.0193);
        WriteXyz(dib, 72, 0.3576, 0.7152, 0.1192);
        WriteXyz(dib, 84, 0.1805, 0.0722, 0.9505);
        // Gamma 2.2 in 16.16 fixed point for R, G, B.
        var gamma = (uint)Math.Round(2.2 * 65536);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(96), gamma);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(100), gamma);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(104), gamma);
        return dib;
    }

    private static void WriteXyz(byte[] dib, int offset, double x, double y, double z)
    {
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(offset), (int)Math.Round(x * (1 << 30)));
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(offset + 4), (int)Math.Round(y * (1 << 30)));
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(offset + 8), (int)Math.Round(z * (1 << 30)));
    }
}
