using System.Runtime.InteropServices;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Tests.Support;
using SkiaSharp;

namespace ImageStash.Tests.Media;

/// <summary>
/// A still's clipboard forms (G8): a PNG's own bytes, or any other still's picture encoded as PNG without loss; and its
/// frame at full size with its transparency; every failure named, never thrown (G35).
/// </summary>
[TestClass]
public sealed class ClipboardStillTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [TestMethod]
    public void APngGoesAsItsOwnBytesWithItsFrameAtFullSizeAndItsTransparency()
    {
        var still = Read("transparent.png");

        CollectionAssert.AreEqual(MediaFixtures.Bytes("transparent.png"), still.Png, "a PNG's clipboard bytes are its file's");
        Assert.AreEqual((8, 6), (still.Frame.Width, still.Frame.Height));
        Assert.AreEqual(128, MediaFixtures.Alpha(still.Frame, 1, 1), "the half-transparent pixel keeps its alpha");
        Assert.AreEqual(255, MediaFixtures.Alpha(still.Frame, 0, 0));
    }

    [TestMethod]
    public void AFullyTransparentPixelStaysTransparent()
    {
        var still = Read("invisible-blue.png");

        Assert.AreEqual(255, MediaFixtures.Alpha(still.Frame, 0, 0));
        Assert.AreEqual(0, MediaFixtures.Alpha(still.Frame, 1, 0));
    }

    [TestMethod]
    [DataRow("photo.jpg")]
    [DataRow("still.gif")]
    [DataRow("still.webp")]
    [DataRow("transparent.webp")]
    public void EveryOtherStillGoesAsItsPictureEncodedAsPngWithoutLoss(string name)
    {
        var still = Read(name);

        CollectionAssert.AreEqual(PngSignature, still.Png.Take(8).ToArray());
        Assert.AreEqual((8, 6), (still.Frame.Width, still.Frame.Height), "at full size");
        CollectionAssert.AreEqual(still.Frame.Pixels, Decoded(still.Png), "the PNG holds the frame's pixels exactly, alpha included");
    }

    [TestMethod]
    public void AStillWebPKeepsItsTransparencyInBothForms()
    {
        var still = Read("transparent.webp");

        Assert.AreEqual(128, MediaFixtures.Alpha(still.Frame, 1, 1));
        using var codec = SKCodec.Create(new SKMemoryStream(still.Png));
        Assert.AreEqual(SKAlphaType.Unpremul, codec.Info.AlphaType, "the PNG carries an alpha channel");
    }

    [TestMethod]
    public void AFileThatDoesNotDecodeIsUnreadableByItsName()
    {
        using var scratch = new ScratchFolder();
        var path = Path.Combine(scratch.Path, "broken.png");
        File.WriteAllBytes(path, MediaFixtures.Bytes("transparent.png")[..40]);

        var read = ClipboardStill.Read(path, "broken", TestStash.ShortRetry);

        Assert.IsFalse(read.Succeeded);
        Assert.AreEqual(("Read the picture", "broken"), (read.Failure.Action, read.Failure.Subject));
        Assert.IsTrue(MediaDecoder.IsUnreadable(read.Failure));
    }

    [TestMethod]
    public void AMissingFileIsAFailureByItsNameNotAnException()
    {
        using var scratch = new ScratchFolder();

        var read = ClipboardStill.Read(Path.Combine(scratch.Path, "gone.png"), "gone", TestStash.ShortRetry);

        Assert.IsFalse(read.Succeeded);
        Assert.AreEqual("Couldn't read the picture (gone): the file does not exist.", read.Failure.Sentence);
    }

    [TestMethod]
    public void AFileHeldOpenIsRetriedThenNamedAsHeld()
    {
        using var scratch = new ScratchFolder();
        var path = Path.Combine(scratch.Path, "held.png");
        File.WriteAllBytes(path, MediaFixtures.Bytes("transparent.png"));
        using var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var read = ClipboardStill.Read(path, "held", TestStash.ShortRetry);

        Assert.IsFalse(read.Succeeded);
        Assert.AreEqual(("held", HeldFileRetry.HeldReason), (read.Failure.Subject, read.Failure.Reason));
    }

    [TestMethod]
    public void AnOrientedPhotoGoesUprightAsItsBitmapAndItsPngBytes()
    {
        // G8 and Composition, Media: a JPEG's clipboard forms are upright as the camera meant it, its PNG encoded from the
        // upright frame without loss.
        var still = Read("oriented-6.jpg");

        Assert.AreEqual((24, 40), (still.Frame.Width, still.Frame.Height));
        using var codec = SKCodec.Create(new SKMemoryStream(still.Png));
        Assert.AreEqual((24, 40), (codec.Info.Width, codec.Info.Height));
        CollectionAssert.AreEqual(still.Frame.Pixels, Decoded(still.Png), "the PNG holds the upright frame");
        CollectionAssert.AreEqual(MediaFixtures.FirstFrame(MediaFixtures.Path("oriented-6.jpg")).Pixels, still.Frame.Pixels, "the bitmap is the decoder's upright frame");
    }

    [TestMethod]
    public void ARacingSwapNeverMixesPngBytesAndDecodedFrame()
    {
        using var scratch = new ScratchFolder();
        var path = scratch.File("swap.png");
        var staging = scratch.File("staging.png");
        var large = SolidPng(300, 300, SKColors.Red);
        var small = SolidPng(16, 16, SKColors.LimeGreen);
        File.WriteAllBytes(path, large);

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() =>
        {
            var useSmall = true;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    File.WriteAllBytes(staging, useSmall ? small : large);
                    File.Move(staging, path, overwrite: true);
                    useSmall = !useSmall;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        });

        var succeededReads = 0;
        try
        {
            for (var i = 0; i < 30; i++)
            {
                var read = ClipboardStill.Read(path, "swap", TestStash.ShortRetry);
                if (!read.Succeeded)
                {
                    continue;
                }

                succeededReads++;
                var still = read.Value!;
                using var codec = SKCodec.Create(new SKMemoryStream(still.Png));
                Assert.AreEqual((codec.Info.Width, codec.Info.Height), (still.Frame.Width, still.Frame.Height), "PNG bytes and decoded frame must come from one open");
                CollectionAssert.AreEqual(still.Frame.Pixels, Decoded(still.Png));
            }
        }
        finally
        {
            stop.Cancel();
            swapper.Wait();
        }

        Assert.IsGreaterThan(0, succeededReads, "the race must exercise at least one successful read");
    }

    [TestMethod]
    public void AnOutOfMemoryExceptionReadingPngBytesReturnsANamedFailure()
    {
        var read = ClipboardStill.Read(MediaFixtures.Path("transparent.png"), "huge", TestStash.ShortRetry, identify: null, readBytes: _ => throw new OutOfMemoryException());

        Assert.IsFalse(read.Succeeded);
        Assert.AreEqual(("Read the picture", "huge", "there is not enough memory to read it"), (read.Failure.Action, read.Failure.Subject, read.Failure.Reason));
    }

    [TestMethod]
    public void AnAnimatedGifPassedToClipboardStillReadIsRefusedAsChanged()
    {
        var read = ClipboardStill.Read(MediaFixtures.Path("animated.gif"), "animated", TestStash.ShortRetry);

        Assert.IsFalse(read.Succeeded);
        Assert.AreEqual(MediaDecoder.ChangedReason, read.Failure!.Reason);
    }

    [TestMethod]
    [DataRow("transparent.png", "invisible-blue.png")]
    [DataRow("photo.jpg", "oriented-6.jpg")]
    [DataRow("still.gif", "still.gif")]
    [DataRow("still.webp", "transparent.webp")]
    public async Task SwappingAnyStillBetweenReadAndClipboardWriteOrWriteAgainIsRejectedBeforePublication(string firstFixture, string secondFixture)
    {
        using var scratch = new ScratchFolder();
        var path = scratch.File("still" + Path.GetExtension(firstFixture));
        var staging = scratch.File("staging" + Path.GetExtension(firstFixture));
        var firstBytes = MediaFixtures.Bytes(firstFixture);
        var secondBytes = firstFixture == secondFixture ? SolidPng(10, 10, SKColors.Orange) : MediaFixtures.Bytes(secondFixture);
        File.WriteAllBytes(path, firstBytes);

        var clipboard = new RecordingClipboard(new SetClock()) { VerifyFileIdentity = true };
        var read = ClipboardStill.Read(path, "still", TestStash.ShortRetry, clipboard.IdentifyFile);
        Assert.IsTrue(read.Succeeded, read.Failure?.Sentence);
        Assert.IsNotNull(read.Value!.FileIdentity);

        var content = new ClipboardContent([path], read.Value.Png, read.Value.Frame, [1], read.Value.FileIdentity);
        // Replace the file at the same path via rename (R2) before Write runs.
        File.WriteAllBytes(staging, secondBytes);
        File.Move(staging, path, overwrite: true);

        var write = await clipboard.Write(null!, content, TimeSpan.FromMilliseconds(50));
        Assert.IsFalse(write.Succeeded, "Write must refuse a still whose file swapped after decode");
        StringAssert.Contains(write.Failure!.Reason, "was replaced by another file");
        Assert.IsEmpty(clipboard.Written);

        // Now establish a clean prior write, then swap via rename before WriteAgain.
        var fresh = ClipboardStill.Read(path, "still", TestStash.ShortRetry, clipboard.IdentifyFile);
        Assert.IsTrue(fresh.Succeeded);
        var clean = new ClipboardContent([path], fresh.Value!.Png, fresh.Value.Frame, [1], fresh.Value.FileIdentity);
        Assert.IsTrue((await clipboard.Write(null!, clean, TimeSpan.FromMilliseconds(50))).Succeeded);

        File.WriteAllBytes(staging, firstBytes);
        File.Move(staging, path, overwrite: true);
        var again = await clipboard.WriteAgain(1, clean, TimeSpan.FromMilliseconds(50));
        Assert.IsFalse(again.Succeeded, "WriteAgain must refuse a still whose file swapped after decode");
        StringAssert.Contains(again.Failure!.Reason, "was replaced by another file");
    }

    private static byte[] SolidPng(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        bitmap.Erase(color);
        return bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static ClipboardStill Read(string fixture)
    {
        var read = ClipboardStill.Read(MediaFixtures.Path(fixture), fixture, TestStash.ShortRetry);
        Assert.IsTrue(read.Succeeded, read.Failure?.Sentence);
        return read.Value!;
    }

    /// <summary>The PNG decoded into the boundary pixel contract: BGRA, straight alpha, sRGB, rows packed.</summary>
    private static byte[] Decoded(byte[] png)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(png));
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb());
        using var bitmap = new SKBitmap(info);
        Assert.AreEqual(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
        var pixels = new byte[info.BytesSize];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return pixels;
    }
}
