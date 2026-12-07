using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Virtual-file drop hover/drop separation, per-descriptor failure naming, unopened-drop disposal on refused and
/// unsupported drops, and single-pool-operation extensionless stream staging (G11, G12, F3, G35, N2).
/// </summary>
[TestClass]
public sealed class VirtualDropTests
{
    [TestMethod]
    public void DropTargetInspectsNamesOnceAcrossChildEntersAndReadsDropOnlyOnRelease()
    {
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            using var listed = await ListedStash.Open();
            var host = new Border();
            var child = new Border();
            host.Child = child;
            var inspectCalls = 0;
            var readCalls = 0;
            var disposed = 0;
            var data = new DataTransfer();

            listed.Clipboard.InspectDrop = _ =>
            {
                inspectCalls++;
                return new DropContents(
                [
                    new DroppedItem("cat.png", null, null, IsFolder: false),
                    new DroppedItem("nameless", null, null, IsFolder: false),
                    new DroppedItem("clip.mp4", null, null, IsFolder: false),
                ], onlyLink: false, filesUnavailable: false, []);
            };
            listed.Clipboard.ReadDropHandler = _ =>
            {
                readCalls++;
                return new DropContents(
                [
                    new DroppedItem("cat.png", null, () => Task.FromResult<Stream>(new MemoryStream(MediaFixtures.Bytes("still.png"), writable: false)), IsFolder: false),
                ], onlyLink: false, filesUnavailable: false, [new CountedDisposable(() => disposed++)]);
            };

            var target = new DropTarget(host, listed.Clipboard, listed.Import, () => false, () => listed.Listing.ImportTags);
            var dropped = new TaskCompletionSource();
            var importFinished = new TaskCompletionSource();
            target.Dropped += () => dropped.TrySetResult();
            listed.Import.Changed += () =>
            {
                if (dropped.Task.IsCompleted && listed.Import.Busy is null)
                {
                    importFinished.TrySetResult();
                }
            };

            host.RaiseEvent(new DragEventArgs(DragDrop.DragEnterEvent, data, host, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy });
            child.RaiseEvent(new DragEventArgs(DragDrop.DragEnterEvent, data, child, new Point(2, 2), KeyModifiers.None) { DragEffects = DragDropEffects.Copy });

            Assert.AreEqual(1, inspectCalls, "child DragEnter with the same DataTransfer reuses the single hover inspect");
            Assert.AreEqual(0, readCalls, "hover must never trigger full drop acquisition");
            Assert.IsTrue(target.Card.IsVisible);

            host.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, host, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Copy });
            await dropped.Task;
            if (listed.Import.Busy is not null)
            {
                await importFinished.Task;
            }

            Assert.AreEqual(1, inspectCalls);
            Assert.AreEqual(1, readCalls, "drop acquires virtual streams once");
            Assert.AreEqual(1, disposed, "Import.Drop disposes DropContents once finished");
            Assert.IsFalse(target.Card.IsVisible);
            var all = await listed.Stash.Store!.All();
            Assert.HasCount(1, all.Value!);
            Assert.AreEqual("cat", all.Value![0].Name);
        }));
    }

    [TestMethod]
    public void DropTargetHoverAndDropOfLinkOnlyRefusesWithoutDownloading()
    {
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            using var listed = await ListedStash.Open();
            var host = new Border();
            var inspectCalls = 0;
            var readCalls = 0;
            var data = new DataTransfer();

            listed.Clipboard.InspectDrop = _ =>
            {
                inspectCalls++;
                return new DropContents([], onlyLink: true, filesUnavailable: false, []);
            };
            listed.Clipboard.ReadDropHandler = _ =>
            {
                readCalls++;
                return new DropContents([], onlyLink: true, filesUnavailable: false, []);
            };

            var target = new DropTarget(host, listed.Clipboard, listed.Import, () => false, () => listed.Listing.ImportTags);
            var dropped = new TaskCompletionSource();
            target.Dropped += () => dropped.TrySetResult();

            host.RaiseEvent(new DragEventArgs(DragDrop.DragEnterEvent, data, host, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Link });
            Assert.AreEqual(1, inspectCalls);
            Assert.AreEqual(0, readCalls);
            Assert.IsTrue(target.Card.IsVisible);

            host.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, host, new Point(1, 1), KeyModifiers.None) { DragEffects = DragDropEffects.Link });
            await dropped.Task;

            Assert.AreEqual(1, readCalls);
            var notice = listed.Notices.Shown.Single();
            Assert.Contains("links are not taken", notice.Text);
        }));
    }

    [TestMethod]
    public async Task ImportDropNamesPerDescriptorFailuresInMixedAndAllFailedVirtualBatches()
    {
        using var listed = await ListedStash.Open();
        var mixedDisposed = 0;
        var mixed = new DropContents(
        [
            new DroppedItem("good.png", null, () => Task.FromResult<Stream>(new MemoryStream(MediaFixtures.Bytes("still.png"), writable: false)), IsFolder: false),
            new DroppedItem("broken.png", null, null, IsFolder: false, ReadFailure: "Windows refused it: access denied"),
        ], onlyLink: false, filesUnavailable: false, [new CountedDisposable(() => mixedDisposed++)]);

        var mixedResults = await listed.Import.Drop(mixed);

        Assert.AreEqual(1, mixedDisposed);
        Assert.HasCount(2, mixedResults);
        Assert.AreEqual(ImportResultKind.Added, mixedResults[0].Result);
        Assert.AreEqual(ImportResultKind.Failed, mixedResults[1].Result);
        Assert.AreEqual("broken.png", mixedResults[1].Name);
        var mixedNotice = listed.Notices.Shown.Single();
        Assert.AreEqual("Added 1 · 1 failed", mixedNotice.Heading);
        Assert.Contains("broken.png", mixedNotice.Text);
        Assert.Contains("access denied", mixedNotice.Text);

        var allFailedDisposed = 0;
        var allFailed = new DropContents(
        [
            new DroppedItem("first.png", null, null, IsFolder: false, ReadFailure: "stream unavailable"),
            new DroppedItem("second.jpg", null, null, IsFolder: false, ReadFailure: "transfer cancelled"),
        ], onlyLink: false, filesUnavailable: false, [new CountedDisposable(() => allFailedDisposed++)]);

        var failedResults = await listed.Import.Drop(allFailed);

        Assert.AreEqual(1, allFailedDisposed);
        Assert.HasCount(2, failedResults);
        Assert.IsTrue(failedResults.All(file => file.Result == ImportResultKind.Failed));
        var failedNotice = listed.Notices.Shown.Last();
        Assert.AreEqual("Nothing was added · 2 failed", failedNotice.Heading);
        Assert.Contains("first.png", failedNotice.Text);
        Assert.Contains("second.jpg", failedNotice.Text);
        Assert.DoesNotContain("what was dropped", failedNotice.Text);
    }

    [TestMethod]
    public async Task ImportDropDisposesContentsOnRefusedBatchAndSkippedUnsupportedDescriptors()
    {
        using var listed = await ListedStash.Open();

        // 1. Refused batch during a whole-stash act (Move…).
        var refusedDisposed = 0;
        var refusedOpened = 0;
        listed.Listing.WholeStashActAsked = MoveReasons.InProgress;
        try
        {
            var refusedContents = new DropContents(
            [
                new DroppedItem("cat.png", null, () => { refusedOpened++; return Task.FromResult<Stream>(Stream.Null); }, IsFolder: false),
            ], onlyLink: false, filesUnavailable: false, [new CountedDisposable(() => refusedDisposed++)]);

            var refusedResults = await listed.Import.Drop(refusedContents);

            Assert.IsEmpty(refusedResults);
            Assert.AreEqual(0, refusedOpened, "refused batch never opens virtual streams");
            Assert.AreEqual(1, refusedDisposed, "refused batch disposes DropContents immediately");
        }
        finally
        {
            listed.Listing.WholeStashActAsked = null;
        }

        // 2. Unsupported-extension descriptor skipped without calling OpenRead, yet its holder is disposed.
        var skippedDisposed = 0;
        var skippedOpened = 0;
        var skippedContents = new DropContents(
        [
            new DroppedItem("clip.mp4", null, () => { skippedOpened++; return Task.FromResult<Stream>(Stream.Null); }, IsFolder: false),
        ], onlyLink: false, filesUnavailable: false, [new CountedDisposable(() => skippedDisposed++)]);

        var skippedResults = await listed.Import.Drop(skippedContents);

        Assert.HasCount(1, skippedResults);
        Assert.AreEqual(ImportResultKind.Skipped, skippedResults[0].Result);
        Assert.AreEqual(0, skippedOpened, "unsupported descriptor is never opened");
        Assert.AreEqual(1, skippedDisposed, "unopened holder is still disposed when batch finishes");
    }

    [TestMethod]
    public void FileWithoutExtensionStagesReadsAndDisposesVirtualStreamsInOneNonUiPoolOperation()
    {
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            using var listed = await ListedStash.Open();
            var store = listed.Stash.Store!;
            var uiThreadId = Environment.CurrentManagedThreadId;
            var leftOvers = new List<Failure>();
            var pictures = new PictureImport(TimeSpan.FromMilliseconds(50), leftOvers.Add);

            // 1. Supported header (PNG)
            var supportedStream = new PoolBoundStream(MediaFixtures.Bytes("still.png"), uiThreadId);
            var supportedItem = new DroppedItem("nameless", null, () => supportedStream.OpenOnPool(), IsFolder: false);
            var supported = await FileWithoutExtension.Stage(store, supportedItem, pictures, TimeSpan.FromMilliseconds(50));
            Assert.IsNotNull(supported);
            Assert.IsTrue(supported.Succeeded, supported.Failure?.Sentence);
            Assert.IsTrue(supportedStream.Disposed, "stream disposed after copy");
            Assert.EndsWith(".png", supported.Value!);
            CollectionAssert.AreEqual(MediaFixtures.Bytes("still.png"), File.ReadAllBytes(supported.Value!));
            await store.Discard(supported.Value!);

            // 2. Unsupported header (plain text)
            var unsupportedStream = new PoolBoundStream("not a picture at all"u8.ToArray(), uiThreadId);
            var unsupportedItem = new DroppedItem("LICENSE", null, () => unsupportedStream.OpenOnPool(), IsFolder: false);
            var unsupported = await FileWithoutExtension.Stage(store, unsupportedItem, pictures, TimeSpan.FromMilliseconds(50));
            Assert.IsNull(unsupported, "unsupported header returns null");
            Assert.IsTrue(unsupportedStream.Disposed, "unsupported stream disposed on pool operation");
            Assert.IsEmpty(listed.Stash.WorkFiles());

            // 3. Mid-read failure (throws after returning PNG header)
            var failingStream = new PoolBoundStream(MediaFixtures.Bytes("still.png"), uiThreadId, failAfterHeader: true);
            var failingItem = new DroppedItem("broken", null, () => failingStream.OpenOnPool(), IsFolder: false);
            var failed = await FileWithoutExtension.Stage(store, failingItem, pictures, TimeSpan.FromMilliseconds(50));
            Assert.IsNotNull(failed);
            Assert.IsFalse(failed.Succeeded);
            Assert.IsTrue(failingStream.Disposed, "failing stream disposed on pool operation");
            Assert.IsEmpty(listed.Stash.WorkFiles(), "partial .work file discarded on failure");

            // 3b. Throw during DisposeAsync must not dispose twice.
            var disposeThrowStream = new PoolBoundStream(MediaFixtures.Bytes("still.png"), uiThreadId, throwOnDispose: true);
            var disposeThrowItem = new DroppedItem("bad-close", null, () => disposeThrowStream.OpenOnPool(), IsFolder: false);
            var disposeFailed = await FileWithoutExtension.Stage(store, disposeThrowItem, pictures, TimeSpan.FromMilliseconds(50));
            Assert.IsNotNull(disposeFailed);
            Assert.IsFalse(disposeFailed.Succeeded);
            Assert.AreEqual(1, disposeThrowStream.DisposeCalls, "a throwing DisposeAsync must not be invoked a second time");
            Assert.IsEmpty(listed.Stash.WorkFiles());

            // 4. Refused staging (store spent by a Move)
            using var destination = new ScratchFolder();
            var moved = await store.Move(listed.Settings, destination.Path);
            Assert.IsTrue(moved.Succeeded, moved.Failure?.Sentence);

            var refusedStream = new PoolBoundStream(MediaFixtures.Bytes("still.png"), uiThreadId);
            var refusedItem = new DroppedItem("during-move", null, () => refusedStream.OpenOnPool(), IsFolder: false);
            var refused = await FileWithoutExtension.Stage(store, refusedItem, pictures, TimeSpan.FromMilliseconds(50));
            Assert.IsNotNull(refused);
            Assert.IsFalse(refused.Succeeded);
            Assert.IsTrue(refused.Failure!.Refused);
            Assert.IsTrue(refusedStream.Disposed, "refused stream disposed on pool operation");
            Assert.IsEmpty(leftOvers);
        }));
    }

    private sealed class CountedDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    /// <summary>
    /// Simulates an apartment-bound virtual stream: records the pool operation that opened it and throws if any read or
    /// disposal runs on the UI thread or outside the opening pool operation.
    /// </summary>
    private sealed class PoolBoundStream(byte[] data, int uiThreadId, bool failAfterHeader = false, bool throwOnDispose = false) : Stream
    {
        private static readonly AsyncLocal<Guid> OperationId = new();
        private Guid openedOperation;
        private int position;
        private bool failed;

        public bool Disposed { get; private set; }
        public int DisposeCalls { get; private set; }

        public Task<Stream> OpenOnPool()
        {
            AssertOffUiThread("OpenRead");
            var id = Guid.NewGuid();
            OperationId.Value = id;
            openedOperation = id;
            return Task.FromResult<Stream>(this);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            AssertSamePoolOperation("Read");
            if (failAfterHeader && position >= FormatByContent.HeadLength && !failed)
            {
                failed = true;
                throw new IOException("virtual stream interrupted mid-transfer");
            }

            var remaining = data.Length - position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(count, remaining);
            Array.Copy(data, position, buffer, offset, toCopy);
            position += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AssertSamePoolOperation("ReadAsync");
            if (failAfterHeader && position >= FormatByContent.HeadLength && !failed)
            {
                failed = true;
                throw new IOException("virtual stream interrupted mid-transfer");
            }

            var remaining = data.Length - position;
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            var toCopy = Math.Min(buffer.Length, remaining);
            data.AsSpan(position, toCopy).CopyTo(buffer.Span);
            position += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!Disposed)
            {
                AssertSamePoolOperation("Dispose");
                Disposed = true;
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            DisposeCalls++;
            if (!Disposed)
            {
                AssertSamePoolOperation("DisposeAsync");
                Disposed = true;
            }

            GC.SuppressFinalize(this);
            if (throwOnDispose)
            {
                throw new IOException("virtual stream failed while closing");
            }

            return ValueTask.CompletedTask;
        }

        private void AssertOffUiThread(string act)
        {
            if (Environment.CurrentManagedThreadId == uiThreadId || SynchronizationContext.Current is not null)
            {
                throw new InvalidOperationException($"{act} ran on the UI thread or with a SynchronizationContext.");
            }
        }

        private void AssertSamePoolOperation(string act)
        {
            AssertOffUiThread(act);
            if (OperationId.Value != openedOperation)
            {
                throw new InvalidOperationException($"{act} ran outside the pool operation that opened the stream.");
            }
        }
    }
}
