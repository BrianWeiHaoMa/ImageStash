using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Tests.Support;
using SkiaSharp;

namespace ImageStash.Tests.Media;

/// <summary>
/// E4, G24, G35: pre-Shrink composition bounds in <see cref="FinishedPicture"/> are rejected before allocating
/// surfaces or creating <c>.work\</c> files.
/// </summary>
[TestClass]
public sealed class FinishedPictureBoundsTests
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(200);

    [TestMethod]
    public void RenderAndEstimateRejectPreShrinkCompositionOverArrayMaxLengthBeforeCreatingWorkFile()
    {
        using var scratch = new ScratchFolder();
        var originalPath = scratch.File("wide.png");
        // 100,000 x 1 is 400 KB raw, well within E4's 1,000,000 PNG limit and trivial to decode.
        using (var bitmap = new SKBitmap(new SKImageInfo(100_000, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul)))
        {
            bitmap.Erase(SKColors.SteelBlue);
            File.WriteAllBytes(originalPath, bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }

        // Caption bars push unshrunk height past 5,369 px so 4 * 100,000 * (1 + bands) > Array.MaxLength,
        // while Shrink.Half keeps OutputSize (50,000 x ~3,000 = ~600 MB) well below Array.MaxLength and GIF's 65,535 limit.
        var bar = new CaptionBarLayer("WIDE", "Segoe UI", 4_500, new Rgba(0, 0, 0, 255), Outline.None);
        var layers = new LayerList([bar, bar, new ShrinkLayer(Shrink.Half)]);
        var outputSize = LayerComposer.OutputSize(100_000, 1, layers);
        var placement = LayerComposer.Placement(100_000, 1, layers)!.Value;
        Assert.IsLessThanOrEqualTo(Array.MaxLength, 4L * outputSize.Width * outputSize.Height, "post-Shrink fits Array.MaxLength");
        Assert.IsLessThanOrEqualTo(GifEncoder.LargestSide, Math.Max(outputSize.Width, outputSize.Height), "post-Shrink fits GIF side limit");
        Assert.IsGreaterThan(Array.MaxLength, 4 * (Int128)placement.Shown.Width * ((Int128)placement.Shown.Height + placement.Top), "pre-Shrink exceeds Array.MaxLength");

        var sha256 = MediaDecoder.ReadFacts(originalPath, "wide", Retry).Value!.Sha256;
        var estimate = FinishedPicture.Estimate(originalPath, sha256, "wide", layers, ImageFormat.Gif, Retry);
        Assert.IsFalse(estimate.Succeeded);
        Assert.AreEqual("there is not enough memory to draw it", estimate.Failure!.Reason);

        var workPath = scratch.File("out.gif");
        var render = FinishedPicture.Render(originalPath, "wide", layers, ImageFormat.Gif, workPath, Retry);
        Assert.IsFalse(render.Succeeded);
        Assert.AreEqual("there is not enough memory to draw it", render.Failure!.Reason);
        Assert.IsFalse(File.Exists(workPath), "no .work file is created when pre-Shrink bound fails");
    }
}
