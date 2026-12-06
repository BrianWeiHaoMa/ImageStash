using System.Runtime.Versioning;
using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using SkiaSharp;

namespace ImageStash.Tests.Window;

/// <summary>
/// E4, G6, G35: center-cropped grid tile decodes for extreme-aspect pictures, <see cref="Thumbnails{TImage}"/>
/// superseded-before-bitmap and OOM cleanup, <see cref="Playback{TImage}"/> OOM handling in Show/Resume,
/// <see cref="FrameBitmap.TryOf"/> bounds, and quiet retry of <see cref="MediaDecoder.ChangedReason"/>.
/// </summary>
[TestClass]
public sealed class ThumbnailBoundsTests
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(500);

    [TestMethod]
    public void ExtremeAspectTileCropPreservesCenterSharpnessWithoutAllocatingFullUncroppedFrame()
    {
        // 800,000 x 300 at Huge/200% (1076 x 512): center crop is 630 x 300 (~756 KB instead of 960 MB).
        var wide = MediaDecoder.TileCrop(800_000, 300, 1076, 512);
        Assert.AreEqual((630, 300), (wide.OutWidth, wide.OutHeight));
        Assert.AreEqual((399_685, 0), (wide.CropX, wide.CropY));

        // 300 x 800,000 at Huge/200% (318 x 512): center crop is 300 x 483 (~580 KB instead of 960 MB).
        var tall = MediaDecoder.TileCrop(300, 800_000, 318, 512);
        Assert.AreEqual((300, 483), (tall.OutWidth, tall.OutHeight));
        Assert.AreEqual((0, 399_758), (tall.CropX, tall.CropY));

        // Verify live decode of a wide panoramic PNG keeps the center pixels sharp and drops the far edges.
        using var scratch = new ScratchFolder();
        var path = scratch.File("pano.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(4000, 100, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            bitmap.Erase(SKColors.Blue);
            using var canvas = new SKCanvas(bitmap);
            using var paint = new SKPaint { Color = SKColors.LimeGreen };
            canvas.DrawRect(1990, 0, 20, 100, paint);
            File.WriteAllBytes(path, bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }

        // Pictures whose aspect ratio lies inside G6's [0.62, 2.1] range return null TileSize so no pixel is cropped.
        Assert.IsNull(Thumbnails<MediaFrame>.TileSize(TestItems.Sized(2, 59, 95).Facts, 96, 1));
        Assert.IsNull(Thumbnails<MediaFrame>.TileSize(TestItems.Sized(3, 400, 300).Facts, 96, 1.5));

        using var decoder = MediaDecoder.Open(path, "pano.png", Retry).Value!;
        var tileSize = Thumbnails<MediaFrame>.TileSize(TestItems.Sized(1, 4000, 100).Facts, 100, 1)!.Value;
        var tile = decoder.NextTileFrame(tileSize.Width, tileSize.Height);
        Assert.IsTrue(tile.Succeeded, tile.Failure?.Sentence);
        Assert.AreEqual((210, 100), (tile.Value!.Width, tile.Value.Height), "cropped to 2.1:1 physical tile at full 100px center height");
        var centerOffset = (50 * tile.Value.Width + tile.Value.Width / 2) * 4;
        Assert.AreEqual(SKColors.LimeGreen.Green, tile.Value.Pixels[centerOffset + 1], "center stripe stays sharp and green");
        Assert.AreEqual(SKColors.Blue.Blue, tile.Value.Pixels[0], "crop edges are blue, not stretched");
    }

    [TestMethod]
    public async Task ThumbnailsArriveChecksSupersededBeforeCallingToImage()
    {
        var item = TestItems.Sized(1, 8, 6);
        var pendingUi = new List<Action>();
        var toImageCalls = 0;
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 1024 * 1024,
            decoders: 1,
            heldFileRetry: TestStash.ShortRetry,
            toImage: frame =>
            {
                Interlocked.Increment(ref toImageCalls);
                return frame;
            },
            onUiThread: action =>
            {
                lock (pendingUi)
                {
                    pendingUi.Add(action);
                }
            },
            release: _ => { },
            failed: _ => { });

        var key = ThumbnailKey.Of(item, ThumbnailSize.Medium);
        thumbnails.Want([new ThumbnailRequest(key, item.FilePath, item.Name, 96)]);

        // Wait until the pool thread posts Arrive to the UI queue.
        await EditorSessions.Until(() =>
        {
            lock (pendingUi)
            {
                return pendingUi.Count == 1;
            }
        }, "Arrive was never posted");

        // Supersede the in-flight request before Arrive runs on the UI thread.
        thumbnails.LetGo();
        Action arrive;
        lock (pendingUi)
        {
            arrive = pendingUi[0];
        }

        arrive();
        await thumbnails.Idle();

        Assert.AreEqual(0, toImageCalls, "a superseded decode must never allocate a bitmap");
    }

    [TestMethod]
    public async Task ThumbnailsArriveCompletesIdleAndReportsFailureWhenToImageThrowsOutOfMemory()
    {
        var item = TestItems.Sized(1, 8, 6);
        var failures = new List<Failure>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 1024 * 1024,
            decoders: 1,
            heldFileRetry: TestStash.ShortRetry,
            toImage: _ => throw new OutOfMemoryException(),
            onUiThread: action => action(),
            release: _ => { },
            failed: failures.Add);

        var key = ThumbnailKey.Of(item, ThumbnailSize.Medium);
        thumbnails.Want([new ThumbnailRequest(key, item.FilePath, item.Name, 96)]);
        await thumbnails.Idle();

        Assert.IsTrue(thumbnails.CouldNotRead(key));
        Assert.HasCount(1, failures);
        Assert.AreEqual(FrameBitmap.NoMemoryReason, failures[0].Reason);
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task ThumbnailsRetriesChangedReasonQuietlyWithoutRaisingAFailureNotice()
    {
        using var scratch = new ScratchFolder();
        var path = scratch.File("live.png");
        var replacement = scratch.File("next.png");
        var first = SolidPng(200, 200, SKColors.Red, noisy: true);
        var second = SolidPng(32, 32, SKColors.Green, noisy: false);
        File.WriteAllBytes(path, first);
        File.WriteAllBytes(replacement, second);

        var failures = new List<Failure>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 1024 * 1024,
            decoders: 1,
            heldFileRetry: Retry,
            toImage: frame => frame,
            onUiThread: action => action(),
            release: _ => { },
            failed: failures.Add);

        var item = TestItems.Sized(1, 200, 200) with { FilePath = path };
        var key = ThumbnailKey.Of(item, ThumbnailSize.Medium);

        // Lock the body of the first PNG so MediaDecoder opens it, hits the lock on Decode, and reopens after swap.
        var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var lockStart = Math.Min(1000L, first.Length / 2);
        var lockLen = first.Length - lockStart;
        locker.Lock(lockStart, lockLen);

        thumbnails.Want([new ThumbnailRequest(key, path, item.Name, 200)]);
        await Task.Delay(120);
        locker.Unlock(lockStart, lockLen);
        locker.Dispose();
        File.Move(path, path + ".old");
        File.Move(replacement, path);

        await thumbnails.Idle();

        Assert.IsEmpty(failures, "a benign G6 swap must never raise a failure notice");
        Assert.IsFalse(thumbnails.CouldNotRead(key));
        var arrived = thumbnails.Get(key);
        Assert.IsNotNull(arrived, "Thumbnails re-read the new file cleanly after ChangedReason");
        Assert.AreEqual((32, 32), (arrived.Width, arrived.Height), "the replacement picture arrived");
    }

    [TestMethod]
    public async Task PlaybackHandlesOutOfMemoryInShowAndResumeWithoutCrashingOrHangingIdle()
    {
        var clock = new FastForwardClock();
        var failures = new List<(ThumbnailKey Key, Failure Failure)>();
        var released = new List<MediaFrame>();
        var throwOnCall = 1;
        var calls = 0;

        var playback = new Playback<MediaFrame>(
            clock,
            TestStash.ShortRetry,
            toImage: frame =>
            {
                if (Interlocked.Increment(ref calls) == throwOnCall)
                {
                    throw new OutOfMemoryException();
                }

                return frame;
            },
            onUiThread: action => action(),
            release: released.Add,
            couldNotRead: (request, failure) => failures.Add((request.Key, failure)));

        var request = new ThumbnailRequest(new ThumbnailKey(1, 0, ThumbnailSize.Medium), MediaFixtures.Path("animated.gif"), "animated.gif", 64);

        // 1. OOM on Show (frame 0).
        playback.Play(request);
        await playback.Idle();
        Assert.HasCount(1, failures);
        Assert.AreEqual(FrameBitmap.NoMemoryReason, failures[0].Failure.Reason);
        Assert.IsNull(playback.Frame(request.Key));

        // 2. OOM on Resume (frame 1 held while paused).
        failures.Clear();
        calls = 0;
        throwOnCall = 2;
        var uiQueue = new Queue<Action>();
        var playback2 = new Playback<MediaFrame>(
            clock,
            TestStash.ShortRetry,
            toImage: frame =>
            {
                if (Interlocked.Increment(ref calls) == throwOnCall)
                {
                    throw new OutOfMemoryException();
                }

                return frame;
            },
            onUiThread: action =>
            {
                lock (uiQueue)
                {
                    uiQueue.Enqueue(action);
                }
            },
            release: released.Add,
            couldNotRead: (request, failure) => failures.Add((request.Key, failure)));

        playback2.Play(request);
        // Deliver exactly frame 0 on UI thread.
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "frame 0 posted");
        DequeueOne(uiQueue);
        var frame0 = playback2.Frame(request.Key);
        Assert.IsNotNull(frame0);

        // Wait for frame 1 to be posted in flight, pause before it runs on the UI thread so Show holds it, then Resume (OOM on call 2).
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "frame 1 posted");
        playback2.Pause();
        DequeueOne(uiQueue);

        playback2.Resume();
        await playback2.Idle();

        Assert.HasCount(1, failures);
        Assert.AreEqual(FrameBitmap.NoMemoryReason, failures[0].Failure.Reason);
        Assert.IsNull(playback2.Frame(request.Key));
        CollectionAssert.Contains(released, frame0, "previous frame must be released when Resume OOMs");
    }

    [TestMethod]
    public void FrameBitmapTryOfConvertsInvalidAndOverflowingSizesIntoNamedFailures()
    {
        var invalid = FrameBitmap.TryOf(new MediaFrame(0, 10, 0, []), "empty");
        Assert.IsFalse(invalid.Succeeded);
        Assert.AreEqual(FrameBitmap.NoMemoryReason, invalid.Failure!.Reason);

        var oversized = FrameBitmap.TryOf(new MediaFrame(536_870_898, 1, 0, []), "huge");
        Assert.IsFalse(oversized.Succeeded);
        Assert.AreEqual(("Read the picture", "huge", FrameBitmap.NoMemoryReason), (oversized.Failure!.Action, oversized.Failure.Subject, oversized.Failure.Reason));
    }

    private static void DequeueOne(Queue<Action> queue)
    {
        Action next;
        lock (queue)
        {
            next = queue.Dequeue();
        }

        next();
    }

    private static byte[] SolidPng(int width, int height, SKColor color, bool noisy)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        if (!noisy)
        {
            bitmap.Erase(color);
        }
        else
        {
            var rng = new Random(17);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    bitmap.SetPixel(x, y, new SKColor((uint)rng.Next() | 0xFF000000));
                }
            }
        }

        return bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }
}
