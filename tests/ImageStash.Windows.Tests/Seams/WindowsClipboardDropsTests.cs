using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.MockOleDataObject;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Win32 OLE virtual-file drop hover inspection vs drop acquisition (G11, G12, G35, N2): hovering a multi-file virtual
/// COM <c>IDataObject</c> + <c>IDataObjectAsyncCapability</c> wrapped directly in Avalonia's
/// <c>OleDataObjectToDataTransferWrapper</c> produces accurate <see cref="DropCard"/> counts with zero
/// <c>GetData(FileContents)</c> and zero <c>StartOperation</c> calls; dropping reads each needed descriptor at most once
/// (rewinding streams handed over at EOF, and reading synchronous providers before <c>Drop</c> returns), surfaces
/// per-descriptor failures by file name in both mixed and all-failed drops, releases unopened COM stream marshal packets
/// on refused and skipped drops, calls <c>EndOperation</c> only after <see cref="DropContents.Dispose"/>, and preserves
/// managed <see cref="DataTransfer"/> hover and drop.
/// </summary>
[TestClass]
public sealed class WindowsClipboardDropsTests
{
    [TestMethod]
    public void HoveringAVirtualOleDataObjectInspectsNamesWithZeroFileContentsOrStartOperationCalls()
    {
        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            var mock = new MockOleDataObject(
            [
                MockDescriptor.Stream("cat.png", SamplePng()),
                MockDescriptor.Stream("nameless", SamplePng()),
                MockDescriptor.Stream("clip.mp4", [1, 2, 3, 4]),
                MockDescriptor.Folder("album"),
            ]);
            var (transfer, scope) = mock.WrapAsAvaloniaOleTransfer();
            using var _ = scope;

            using var hovered = seam.InspectDropNames(transfer);
            var card = DropCard.Of(hovered);

            Assert.AreEqual(0, mock.FileContentsCalls, "hover must never request FileContents");
            Assert.AreEqual(0, mock.StartOperationCalls, "hover must never start an async OLE transfer");
            Assert.AreEqual(0, mock.EndOperationCalls);
            Assert.HasCount(4, hovered.Items);
            Assert.IsTrue(hovered.Items[3].IsFolder);
            Assert.AreEqual((1, 1, 1), (card.Supported, card.ToCheck, card.Skipped));
        });
    }

    [TestMethod]
    public async Task HoverThenDropSingleShotVirtualOleObjectRewindsStreamsReadsOnceAndEndsOperationOnDispose()
    {
        DropContents? contents = null;
        var mock = new MockOleDataObject(
        [
            MockDescriptor.Stream("cat.png", SamplePng(), startAtEnd: true),
            MockDescriptor.HGlobal("dog.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]),
        ], singleShot: true);

        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            var (transfer, scope) = mock.WrapAsAvaloniaOleTransfer();
            using var _ = scope;

            // Simulate DragEnter + DragLeave before Drop.
            using (var hovered = seam.InspectDropNames(transfer))
            {
                Assert.HasCount(2, hovered.Items);
            }

            Assert.AreEqual(0, mock.FileContentsCalls);
            Assert.AreEqual(0, mock.StartOperationCalls);
            Assert.AreEqual(0, mock.EndOperationCalls);

            // Simulate Drop.
            contents = seam.ReadDrop(transfer);
            Assert.AreEqual(1, mock.StartOperationCalls);
            Assert.AreEqual(0, mock.EndOperationCalls, "EndOperation must not fire before DropContents.Dispose");
            Assert.AreEqual(2, mock.FileContentsCalls, "each non-folder descriptor read once");
        });

        Assert.IsNotNull(contents);
        try
        {
            var firstBytes = await Task.Run(async () =>
            {
                await using var stream = await contents.Items[0].OpenRead!();
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy);
                return copy.ToArray();
            });
            CollectionAssert.AreEqual(SamplePng(), firstBytes, "an IStream handed over at EOF is rewound to offset 0");

            var secondBytes = await Task.Run(async () =>
            {
                await using var stream = await contents.Items[1].OpenRead!();
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy);
                return copy.ToArray();
            });
            CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 }, secondBytes);
            Assert.AreEqual(0, mock.EndOperationCalls, "EndOperation still waits for DropContents.Dispose");
        }
        finally
        {
            TrayDesktop.Run(() => contents.Dispose());
        }

        Assert.AreEqual(1, mock.EndOperationCalls, "DropContents.Dispose completes the async OLE transfer");
        Assert.AreEqual(0, mock.LastEndOperationHr);
        Assert.AreEqual(1u, mock.LastEndOperationEffects);
        mock.AssertAllStreamsReleased();
    }

    [TestMethod]
    public async Task SynchronousProviderDisablingAsyncModeCopiesStreamBeforeDropReturns()
    {
        DropContents? contents = null;
        var mock = new MockOleDataObject([MockDescriptor.Stream("sync.png", SamplePng(), startAtEnd: true)], asyncMode: false);

        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            var (transfer, scope) = mock.WrapAsAvaloniaOleTransfer();
            using var _ = scope;

            contents = seam.ReadDrop(transfer);
            Assert.AreEqual(0, mock.StartOperationCalls);
            Assert.AreEqual(0, mock.EndOperationCalls);
            mock.AssertAllStreamsReleased();
        });

        Assert.IsNotNull(contents);
        using (contents)
        {
            await using var stream = await contents.Items[0].OpenRead!();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            CollectionAssert.AreEqual(SamplePng(), copy.ToArray());
        }
    }

    [TestMethod]
    public void MixedAndAllFailedVirtualDescriptorsPreserveEveryFileNameAndReason()
    {
        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            const int accessDenied = unchecked((int)0x80070005);
            const int fail = unchecked((int)0x80004005);

            var mixedMock = new MockOleDataObject(
            [
                MockDescriptor.Stream("good.png", SamplePng()),
                MockDescriptor.Failing("bad.png", accessDenied),
            ]);
            var (mixedTransfer, mixedScope) = mixedMock.WrapAsAvaloniaOleTransfer();
            using (mixedScope)
            using (var contents = seam.ReadDrop(mixedTransfer))
            {
                Assert.HasCount(2, contents.Items);
                Assert.IsNull(contents.Items[0].ReadFailure);
                Assert.AreEqual("bad.png", contents.Items[1].Name);
                Assert.IsNotNull(contents.Items[1].ReadFailure);
            }

            mixedMock.AssertAllStreamsReleased();

            var allFailedMock = new MockOleDataObject(
            [
                MockDescriptor.Failing("first.png", accessDenied),
                MockDescriptor.Failing("second.jpg", fail),
            ]);
            var (failedTransfer, failedScope) = allFailedMock.WrapAsAvaloniaOleTransfer();
            using (failedScope)
            using (var contents = seam.ReadDrop(failedTransfer))
            {
                Assert.HasCount(2, contents.Items);
                Assert.IsFalse(contents.FilesUnavailable, "per-descriptor failures stay named rather than collapsing");
                Assert.AreEqual("first.png", contents.Items[0].Name);
                Assert.IsNotNull(contents.Items[0].ReadFailure);
                Assert.AreEqual("second.jpg", contents.Items[1].Name);
                Assert.IsNotNull(contents.Items[1].ReadFailure);
            }

            Assert.AreEqual(1, allFailedMock.EndOperationCalls);
            Assert.AreEqual(accessDenied, allFailedMock.LastEndOperationHr);
            Assert.AreEqual(0u, allFailedMock.LastEndOperationEffects);
        });
    }

    [TestMethod]
    public void DisposingUnopenedVirtualDropReleasesEveryMarshaledStreamPacketAndEndsOperation()
    {
        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            var mock = new MockOleDataObject(
            [
                MockDescriptor.Stream("clip.mp4", [1, 2, 3, 4]),
                MockDescriptor.Stream("refused.png", SamplePng()),
            ]);
            var (transfer, scope) = mock.WrapAsAvaloniaOleTransfer();
            using var _ = scope;

            using (var contents = seam.ReadDrop(transfer))
            {
                Assert.HasCount(2, contents.Items);
                Assert.AreEqual(1, mock.StartOperationCalls);
                Assert.AreEqual(0, mock.EndOperationCalls);
            }

            Assert.AreEqual(1, mock.EndOperationCalls);
            Assert.AreEqual(0, mock.LastEndOperationHr);
            Assert.AreEqual(0u, mock.LastEndOperationEffects, "no stream opened -> DROPEFFECT_NONE");
            mock.AssertAllStreamsReleased();
        });
    }

    [TestMethod]
    public void OleLinkOnlyAndManagedDataTransferContinueToWorkThroughInspectAndReadDrop()
    {
        TrayDesktop.Run(() =>
        {
            var seam = new WindowsClipboardAndDrops();
            var linkMock = MockOleDataObject.LinkOnly("https://example.com/cat.png");
            var (linkTransfer, linkScope) = linkMock.WrapAsAvaloniaOleTransfer();
            using (linkScope)
            {
                using var hovered = seam.InspectDropNames(linkTransfer);
                Assert.IsTrue(hovered.OnlyLink);
                Assert.IsEmpty(hovered.Items);

                using var dropped = seam.ReadDrop(linkTransfer);
                Assert.IsTrue(dropped.OnlyLink);
                Assert.IsEmpty(dropped.Items);
            }

            var managed = new DataTransfer();
            var item = new DataTransferItem();
            item.Set(DataFormat.Text, "https://example.com/reaction.gif");
            managed.Add(item);

            using var managedHover = seam.InspectDropNames(managed);
            using var managedDrop = seam.ReadDrop(managed);
            Assert.IsTrue(managedHover.OnlyLink);
            Assert.IsTrue(managedDrop.OnlyLink);
        });
    }

    [TestMethod]
    public async Task ManagedDataTransferFileHoverAndDropThroughDropTargetKeepWorking()
    {
        using var shown = ShownWindow.Open();
        await shown.OpenStash();
        var file = shown.Picture("managed.png");
        var data = await shown.Files(file);

        TrayDesktop.Run(() => ShownWindow.RaiseDrag(shown.Window, DragDrop.DragEnterEvent, data));
        TrayDesktop.Run(() => ShownWindow.RaiseDrag(shown.Window, DragDrop.DropEvent, data));

        await ShownWindow.Eventually(() => TrayDesktop.Get(() => shown.Listing.Items.Any(item => item.Name == "managed")));
    }

    private static byte[] SamplePng() =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    ];
}
