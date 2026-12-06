using ImageStash.Media;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Path-aware failure marks in <see cref="Thumbnails{TImage}"/> and <see cref="Playback{TImage}"/>, and immediate
/// eviction of other thumbnail sizes even while the grid has zero visible items (G6, G35).
/// </summary>
[TestClass]
public sealed class ThumbnailsInvalidationTests
{
    [TestMethod]
    public async Task OldPathThumbnailFailureDoesNotBlockOrMarkRenamedPath()
    {
        using var scratch = new ScratchFolder();
        var oldPath = Path.Combine(scratch.Path, "old.png");
        var newPath = Path.Combine(scratch.Path, "new.png");
        File.Copy(MediaFixtures.Path("still.png"), newPath);

        var key = new ThumbnailKey(1, 0, ThumbnailSize.Medium);
        var failures = new List<Failure>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action => action(),
            release: _ => { },
            failed: failures.Add);

        thumbnails.Want([new ThumbnailRequest(key, oldPath, "old", 128)]);
        await thumbnails.Idle();
        Assert.IsTrue(thumbnails.CouldNotRead(key), "missing old path is marked");
        Assert.IsTrue(thumbnails.CouldNotRead(key, oldPath));
        Assert.IsFalse(thumbnails.CouldNotRead(key, newPath), "mark is bound to the path that failed");
        Assert.IsNull(thumbnails.Get(key));

        // Renamed to a readable path on the same RenderedRevision: loads immediately without RetryFailed().
        thumbnails.Want([new ThumbnailRequest(key, newPath, "new", 128)]);
        await thumbnails.Idle();
        Assert.IsFalse(thumbnails.CouldNotRead(key), "stale mark cleared on path change");
        Assert.IsNotNull(thumbnails.Get(key), "renamed path decoded immediately");
    }

    [TestMethod]
    public async Task LatePlaybackFailureOnOldPathDoesNotEvictOrMarkRenamedItem()
    {
        using var scratch = new ScratchFolder();
        var oldPath = Path.Combine(scratch.Path, "old.gif");
        var newPath = Path.Combine(scratch.Path, "new.gif");
        File.Copy(MediaFixtures.Path("animated.gif"), newPath);

        var key = new ThumbnailKey(7, 0, ThumbnailSize.Medium);
        var oldRequest = new ThumbnailRequest(key, oldPath, "old", 128);
        var newRequest = new ThumbnailRequest(key, newPath, "new", 128);

        var failures = new List<Failure>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action => action(),
            release: _ => { },
            failed: failures.Add);

        var uiQueue = new Queue<Action>();
        var playback = new Playback<MediaFrame>(
            new FastForwardClock(),
            TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action =>
            {
                lock (uiQueue)
                {
                    uiQueue.Enqueue(action);
                }
            },
            release: _ => { },
            couldNotRead: thumbnails.ReadFailed);

        // Start playback on the missing old path, holding its UI failure callback in the queue.
        playback.Play(oldRequest);
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "old-path playback failure posted");

        // Meanwhile the item is renamed and Want loads the healthy new path.
        thumbnails.Want([newRequest]);
        await thumbnails.Idle();
        var cached = thumbnails.Get(key);
        Assert.IsNotNull(cached);

        // Drain the late old-path failure callback from Playback: it must not evict, mark, or notify.
        while (true)
        {
            Action? next;
            lock (uiQueue)
            {
                next = uiQueue.Count > 0 ? uiQueue.Dequeue() : null;
            }

            if (next is null)
            {
                break;
            }

            next();
        }

        await playback.Idle();
        Assert.AreSame(cached, thumbnails.Get(key), "late old-path failure never evicts renamed thumbnail");
        Assert.IsFalse(thumbnails.CouldNotRead(key), "late old-path failure never marks renamed item");
        Assert.IsEmpty(failures, "late old-path failure raises no notice");
    }

    [TestMethod]
    public async Task OffScreenOldPathPlaybackFailureClearsWhenWantSuppliesNewPath()
    {
        using var scratch = new ScratchFolder();
        var oldPath = Path.Combine(scratch.Path, "old.gif");
        var newPath = Path.Combine(scratch.Path, "new.gif");
        File.Copy(MediaFixtures.Path("animated.gif"), newPath);

        var key = new ThumbnailKey(9, 0, ThumbnailSize.Medium);
        var oldRequest = new ThumbnailRequest(key, oldPath, "old", 128);
        var newRequest = new ThumbnailRequest(key, newPath, "new", 128);

        var failures = new List<Failure>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action => action(),
            release: _ => { },
            failed: failures.Add);

        // Item scrolled off screen; old-path failure arrives while wanted is empty.
        thumbnails.Want([]);
        thumbnails.ReadFailed(oldRequest, new Failure("read the picture", "old", "it could not be found"));
        Assert.IsTrue(thumbnails.CouldNotRead(key, oldPath));
        Assert.IsFalse(thumbnails.CouldNotRead(key, newPath));

        // Scrolling back in with the renamed path clears the stale mark and decodes without RetryFailed().
        thumbnails.Want([newRequest]);
        await thumbnails.Idle();
        Assert.IsFalse(thumbnails.CouldNotRead(key));
        Assert.IsNotNull(thumbnails.Get(key));
    }

    [TestMethod]
    public async Task ThumbnailSizeRoundTripWhileGridIsEmptyEvictsCachedEntryAndReReadsFromDisk()
    {
        using var scratch = new ScratchFolder();
        var path = Path.Combine(scratch.Path, "picture.png");
        File.Copy(MediaFixtures.Path("still.png"), path);

        var key = new ThumbnailKey(3, 0, ThumbnailSize.Medium);
        var request = new ThumbnailRequest(key, path, "picture", 256);

        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action => action(),
            release: _ => { },
            failed: _ => { });

        thumbnails.UseSize(ThumbnailSize.Medium);
        thumbnails.Want([request]);
        await thumbnails.Idle();
        var first = thumbnails.Get(key);
        Assert.IsNotNull(first);

        // Replace the file on disk (simulating a rename-under-read substitution).
        File.Copy(MediaFixtures.Path("transparent.png"), path, overwrite: true);

        // Search shows 0 items; step Medium -> Large -> Medium.
        thumbnails.Want([]);
        thumbnails.UseSize(ThumbnailSize.Large);
        thumbnails.Want([]);
        Assert.IsNull(thumbnails.Get(key), "Medium entry evicted immediately on size change even with 0 visible items");

        thumbnails.UseSize(ThumbnailSize.Medium);
        thumbnails.Want([request]);
        await thumbnails.Idle();
        var second = thumbnails.Get(key);
        Assert.IsNotNull(second);
        Assert.AreNotSame(first, second, "returning to Medium re-reads from disk (G6)");
        CollectionAssert.AreNotEqual(first.Pixels, second.Pixels, "fresh decode reflects current file on disk");
    }

    [TestMethod]
    public async Task ThumbnailSizeRoundTripWhileGridIsEmptyDropsInFlightReadAtOldSize()
    {
        using var scratch = new ScratchFolder();
        var path = Path.Combine(scratch.Path, "picture.png");
        File.Copy(MediaFixtures.Path("still.png"), path);

        var key = new ThumbnailKey(4, 0, ThumbnailSize.Medium);
        var request = new ThumbnailRequest(key, path, "picture", 256);

        var uiQueue = new Queue<Action>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action =>
            {
                lock (uiQueue)
                {
                    uiQueue.Enqueue(action);
                }
            },
            release: _ => { },
            failed: _ => { });

        thumbnails.UseSize(ThumbnailSize.Medium);
        thumbnails.Want([request]);
        // Wait for the first Medium decode to finish off-thread and post Arrive, before Arrive runs.
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "first Medium decode posted");

        // Replace file on disk while grid is empty and step Medium -> Large -> Medium before Arrive drains.
        File.Copy(MediaFixtures.Path("transparent.png"), path, overwrite: true);
        thumbnails.Want([]);
        thumbnails.UseSize(ThumbnailSize.Large);
        thumbnails.UseSize(ThumbnailSize.Medium);
        thumbnails.Want([request]);

        // Drain the superseded first Arrive: it must drop the old frame and start a fresh decode.
        Action firstArrive;
        lock (uiQueue)
        {
            firstArrive = uiQueue.Dequeue();
        }

        firstArrive();
        Assert.IsNull(thumbnails.Get(key), "superseded Medium read was dropped");

        // Wait for the fresh decode to post and drain it.
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "fresh Medium decode posted");
        Action secondArrive;
        lock (uiQueue)
        {
            secondArrive = uiQueue.Dequeue();
        }

        secondArrive();
        await thumbnails.Idle();
        var loaded = thumbnails.Get(key);
        Assert.IsNotNull(loaded);
        var expected = MediaDecoder.Open(MediaFixtures.Path("transparent.png"), "transparent", TimeSpan.Zero).Value!.NextFrame(256).Value!;
        CollectionAssert.AreEqual(expected.Pixels, loaded.Pixels, "fresh decode read the replacement file");
    }

    [TestMethod]
    public async Task UseSizeRetiresPendingWantedRequestsAtOldSizeSoHiddenResizeDoesNotRestartThem()
    {
        using var scratch = new ScratchFolder();
        var path = Path.Combine(scratch.Path, "picture.png");
        File.Copy(MediaFixtures.Path("still.png"), path);

        var key = new ThumbnailKey(5, 0, ThumbnailSize.Medium);
        var request = new ThumbnailRequest(key, path, "picture", 256);

        var uiQueue = new Queue<Action>();
        var thumbnails = new Thumbnails<MediaFrame>(
            byteBound: 8 * 1024 * 1024,
            decoders: 2,
            heldFileRetry: TimeSpan.Zero,
            toImage: frame => frame,
            onUiThread: action =>
            {
                lock (uiQueue)
                {
                    uiQueue.Enqueue(action);
                }
            },
            release: _ => { },
            failed: _ => { });

        thumbnails.UseSize(ThumbnailSize.Medium);
        thumbnails.Want([request]);
        await EditorSessions.Until(() => { lock (uiQueue) { return uiQueue.Count >= 1; } }, "Medium decode posted");

        // Size changes to Large while layout is deferred (no new Want call arrives).
        thumbnails.UseSize(ThumbnailSize.Large);

        Action staleArrive;
        lock (uiQueue)
        {
            staleArrive = uiQueue.Dequeue();
        }

        staleArrive();
        await thumbnails.Idle();
        Assert.IsNull(thumbnails.Get(key), "stale Medium decode was dropped");
        lock (uiQueue)
        {
            Assert.IsEmpty(uiQueue, "retiring Medium must also retire wanted Medium requests so Arrive does not restart them");
        }
    }
}
