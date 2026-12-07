using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using ImageStash.Seams;
using MicroCom.Runtime;

namespace ImageStash.Windows.Seams;

/// <summary>
/// Win32 OLE drop inspection and acquisition: hover (<see cref="InspectDropNames"/>) reads only <c>CF_HDROP</c>,
/// <c>FileGroupDescriptorW</c>/<c>FileGroupDescriptor</c> names and folder flags, or link text without requesting
/// <c>FileContents</c> or starting an async OLE transfer (G11, N2); drop (<see cref="ReadDrop"/>) reads each needed
/// virtual file's <c>FileContents</c> at most once, preserves per-descriptor failures by file name, balances every
/// marshaled COM stream/medium on <see cref="DropContents.Dispose"/> (including refused and skipped drops), and ends
/// <c>IDataObjectAsyncCapability</c> only after all stream holders are disposed (G12, G35). Non-OLE managed
/// <see cref="IDataTransfer"/> instances fall back to Avalonia's managed storage items.
/// </summary>
public sealed partial class WindowsClipboardAndDrops
{
    private const uint FdAttributes = 0x00000004;
    private const uint FdFileSize = 0x00000040;
    private const uint FileAttributeDirectory = 0x00000010;
    private const int UnicodeDescriptorStride = 592;
    private const int AnsiDescriptorStride = 332;
    private const int DescriptorFileNameOffset = 72;
    private const int MaxFileNameChars = 260;

    private static readonly ushort CfFileGroupDescriptorW = (ushort)RegisterClipboardFormatW("FileGroupDescriptorW");
    private static readonly ushort CfFileGroupDescriptorA = (ushort)RegisterClipboardFormatW("FileGroupDescriptor");
    private static readonly ushort CfFileContents = (ushort)RegisterClipboardFormatW("FileContents");
    private static readonly ushort CfUniformResourceLocatorW = (ushort)RegisterClipboardFormatW("UniformResourceLocatorW");

    private static FieldInfo? oleDataObjectField;

    public DropContents InspectDropNames(IDataTransfer data) =>
        TryGetOleDataObject(data, out var ole) ? ReadOleDrop(ole, namesOnly: true) : ReadManagedDrop(data, namesOnly: true);

    public DropContents ReadDrop(IDataTransfer data) =>
        TryGetOleDataObject(data, out var ole) ? ReadOleDrop(ole, namesOnly: false) : ReadManagedDrop(data, namesOnly: false);

    private static bool TryGetOleDataObject(IDataTransfer data, out nint nativeDataObject)
    {
        nativeDataObject = 0;
        var type = data.GetType();
        if (!string.Equals(type.FullName, "Avalonia.Win32.OleDataObjectToDataTransferWrapper", StringComparison.Ordinal))
        {
            return false;
        }

        oleDataObjectField ??= type.GetField("_oleDataObject", BindingFlags.Instance | BindingFlags.NonPublic);
        if (oleDataObjectField?.GetValue(data) is not IUnknown unknown)
        {
            return false;
        }

        // Owned AddRef keeps the native IDataObject pointer alive for the duration of our read.
        nativeDataObject = MicroComRuntime.GetNativeIntPtr(unknown, owned: true);
        return nativeDataObject != 0;
    }

    private static DropContents ReadManagedDrop(IDataTransfer data, bool namesOnly)
    {
        if (!data.Contains(DataFormat.File))
        {
            return new DropContents([], IsLink(data.TryGetText()), filesUnavailable: false, []);
        }

        var storageItems = data.TryGetFiles() ?? [];
        var items = new List<DroppedItem>(storageItems.Length);
        foreach (var storageItem in storageItems)
        {
            var path = storageItem.TryGetLocalPath();
            items.Add(storageItem switch
            {
                IStorageFolder => new DroppedItem(storageItem.Name, path, null, IsFolder: true),
                IStorageFile file when path is null => new DroppedItem(storageItem.Name, null, namesOnly ? null : file.OpenReadAsync, IsFolder: false),
                _ => new DroppedItem(storageItem.Name, path, null, IsFolder: false),
            });
        }

        return new DropContents(items, onlyLink: false, filesUnavailable: items.Count == 0, namesOnly ? [] : storageItems);
    }

    private static DropContents ReadOleDrop(nint dataObject, bool namesOnly)
    {
        try
        {
            if (OleDropCom.HasFormat(dataObject, (ushort)CfHdrop, OleDropCom.TymedHGlobal))
            {
                var localItems = ReadHdropItems(dataObject);
                if (localItems.Count > 0)
                {
                    return new DropContents(localItems, onlyLink: false, filesUnavailable: false, []);
                }

                if (!HasVirtualDescriptors(dataObject))
                {
                    return new DropContents([], onlyLink: false, filesUnavailable: true, []);
                }
            }

            if (HasVirtualDescriptors(dataObject))
            {
                return ReadVirtualFiles(dataObject, namesOnly);
            }

            var isLink = IsLink(ReadOleText(dataObject, (ushort)CfUnicodeText))
                || IsLink(ReadOleText(dataObject, CfUniformResourceLocatorW));
            return new DropContents([], isLink, filesUnavailable: false, []);
        }
        finally
        {
            Marshal.Release(dataObject);
        }
    }

    private static bool HasVirtualDescriptors(nint dataObject) =>
        (CfFileGroupDescriptorW != 0 && OleDropCom.HasFormat(dataObject, CfFileGroupDescriptorW, OleDropCom.TymedHGlobal))
        || (CfFileGroupDescriptorA != 0 && OleDropCom.HasFormat(dataObject, CfFileGroupDescriptorA, OleDropCom.TymedHGlobal));

    private static DropContents ReadVirtualFiles(nint dataObject, bool namesOnly)
    {
        var descriptors = ReadDescriptors(dataObject);
        if (descriptors is not { Count: > 0 })
        {
            return new DropContents([], onlyLink: false, filesUnavailable: true, []);
        }

        if (namesOnly)
        {
            var preview = descriptors.Select(d => new DroppedItem(d.Name, null, null, d.IsFolder)).ToList();
            return new DropContents(preview, onlyLink: false, filesUnavailable: false, []);
        }

        var hasFiles = descriptors.Any(d => !d.IsFolder);
        var asyncOp = hasFiles ? OleDropCom.TryStartAsyncOperation(dataObject) : null;
        var items = new List<DroppedItem>(descriptors.Count);
        var held = new List<IDisposable>();

        for (var i = 0; i < descriptors.Count; i++)
        {
            var descriptor = descriptors[i];
            if (descriptor.IsFolder)
            {
                items.Add(new DroppedItem(descriptor.Name, null, null, IsFolder: true));
                continue;
            }

            var format = new OleDropCom.OleFormatEtc
            {
                Format = CfFileContents,
                TargetDevice = 0,
                Aspect = OleDropCom.DvAspectContent,
                Index = i,
                Tymed = OleDropCom.TymedIStream | OleDropCom.TymedHGlobal,
            };
            var hr = OleDropCom.InvokeGetData(dataObject, ref format, out var medium);
            if (hr < 0)
            {
                asyncOp?.RecordFailure(hr);
                items.Add(new DroppedItem(descriptor.Name, null, null, IsFolder: false, ReadFailure: ReasonForResult(hr)));
                continue;
            }

            items.Add(MaterializeDescriptor(descriptor, ref medium, held, asyncOp));
        }

        // EndOperation must run only after every unopened stream/medium holder has released its COM references.
        if (asyncOp is not null)
        {
            held.Add(asyncOp);
        }

        return new DropContents(items, onlyLink: false, filesUnavailable: items.Count == 0, held);
    }

    private static DroppedItem MaterializeDescriptor(VirtualDescriptor descriptor, ref OleDropCom.OleStgMedium medium, List<IDisposable> held, OleDropCom.AsyncOperationHandle? asyncOp)
    {
        if (medium.Tymed == OleDropCom.TymedHGlobal && medium.UnionMember != 0)
        {
            try
            {
                var (bytes, failure) = CopyHGlobal(medium.UnionMember, descriptor.FileSize);
                if (bytes is null)
                {
                    asyncOp?.RecordFailure(unchecked((int)0x80004005));
                    return new DroppedItem(descriptor.Name, null, null, IsFolder: false, ReadFailure: failure);
                }

                return new DroppedItem(descriptor.Name, null, () =>
                {
                    asyncOp?.MarkSucceeded();
                    return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
                }, IsFolder: false);
            }
            finally
            {
                OleDropCom.ReleaseStgMedium(ref medium);
            }
        }

        if (medium.Tymed == OleDropCom.TymedIStream && medium.UnionMember != 0)
        {
            // When the source declined async mode, read synchronously before Drop returns so it cannot discard backing data.
            if (asyncOp is null)
            {
                try
                {
                    var bytes = OleDropCom.ReadAllFromStream(medium.UnionMember, ReasonForResult);
                    return new DroppedItem(descriptor.Name, null, () => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false)), IsFolder: false);
                }
                catch (IOException e)
                {
                    return new DroppedItem(descriptor.Name, null, null, IsFolder: false, ReadFailure: e.Message);
                }
                finally
                {
                    OleDropCom.ReleaseStgMedium(ref medium);
                }
            }

            var marshalHr = OleDropCom.CoMarshalInterThreadInterfaceInStream(in OleDropCom.IidIStream, medium.UnionMember, out var marshalStream);
            if (marshalHr < 0 || marshalStream == 0)
            {
                OleDropCom.ReleaseStgMedium(ref medium);
                var error = marshalHr < 0 ? marshalHr : unchecked((int)0x80004005);
                asyncOp.RecordFailure(error);
                return new DroppedItem(descriptor.Name, null, null, IsFolder: false, ReadFailure: ReasonForResult(error));
            }

            OleDropCom.OleStgMedium? heldMedium = null;
            if (medium.PUnkForRelease == 0)
            {
                // Releasing the medium drops its own IStream ref while the marshal packet keeps its own ref alive.
                OleDropCom.ReleaseStgMedium(ref medium);
            }
            else
            {
                // Keep pUnkForRelease alive until DropContents.Dispose so backing storage outlives stream reads.
                heldMedium = medium;
            }

            var holder = new OleDropCom.VirtualStreamHolder(marshalStream, heldMedium, asyncOp, ReasonForResult);
            held.Add(holder);
            return new DroppedItem(descriptor.Name, null, holder.OpenRead, IsFolder: false);
        }

        OleDropCom.ReleaseStgMedium(ref medium);
        asyncOp?.RecordFailure(unchecked((int)0x80004005));
        return new DroppedItem(descriptor.Name, null, null, IsFolder: false, ReadFailure: "the source did not hand over a readable file stream");
    }

    private static List<DroppedItem> ReadHdropItems(nint dataObject)
    {
        var format = new OleDropCom.OleFormatEtc { Format = (ushort)CfHdrop, Aspect = OleDropCom.DvAspectContent, Index = -1, Tymed = OleDropCom.TymedHGlobal };
        if (OleDropCom.InvokeGetData(dataObject, ref format, out var medium) < 0)
        {
            return [];
        }

        try
        {
            return medium.Tymed == OleDropCom.TymedHGlobal && medium.UnionMember != 0 ? ReadHdrop(medium.UnionMember) : [];
        }
        finally
        {
            OleDropCom.ReleaseStgMedium(ref medium);
        }
    }

    private static List<VirtualDescriptor>? ReadDescriptors(nint dataObject)
    {
        if (CfFileGroupDescriptorW != 0 && TryReadDescriptors(dataObject, CfFileGroupDescriptorW, unicode: true) is { } unicode)
        {
            return unicode;
        }

        if (CfFileGroupDescriptorA != 0 && TryReadDescriptors(dataObject, CfFileGroupDescriptorA, unicode: false) is { } ansi)
        {
            return ansi;
        }

        return null;
    }

    private static List<VirtualDescriptor>? TryReadDescriptors(nint dataObject, ushort formatId, bool unicode)
    {
        var format = new OleDropCom.OleFormatEtc { Format = formatId, Aspect = OleDropCom.DvAspectContent, Index = -1, Tymed = OleDropCom.TymedHGlobal };
        if (OleDropCom.InvokeGetData(dataObject, ref format, out var medium) < 0)
        {
            return null;
        }

        try
        {
            if (medium.Tymed != OleDropCom.TymedHGlobal || medium.UnionMember == 0)
            {
                return null;
            }

            var size = GlobalSize(medium.UnionMember);
            if (size < 4)
            {
                return null;
            }

            var ptr = GlobalLock(medium.UnionMember);
            if (ptr == 0)
            {
                return null;
            }

            try
            {
                var count = (uint)Marshal.ReadInt32(ptr, 0);
                var stride = unicode ? UnicodeDescriptorStride : AnsiDescriptorStride;
                var maxCount = (size - 4) / (nuint)stride;
                if (count > maxCount)
                {
                    return null;
                }

                var result = new List<VirtualDescriptor>((int)count);
                for (var i = 0; i < (int)count; i++)
                {
                    var entry = ptr + 4 + i * stride;
                    var flags = (uint)Marshal.ReadInt32(entry, 0);
                    var attributes = (uint)Marshal.ReadInt32(entry, 36);
                    var sizeHigh = (uint)Marshal.ReadInt32(entry, 64);
                    var sizeLow = (uint)Marshal.ReadInt32(entry, 68);
                    long? fileSize = (flags & FdFileSize) != 0 ? (long)(((ulong)sizeHigh << 32) | sizeLow) : null;
                    var isFolder = (flags & FdAttributes) != 0 && (attributes & FileAttributeDirectory) != 0;
                    var rawName = unicode
                        ? ReadNullTerminatedUnicode(entry + DescriptorFileNameOffset, MaxFileNameChars)
                        : ReadNullTerminatedAnsi(entry + DescriptorFileNameOffset, MaxFileNameChars);
                    var trimmed = rawName.TrimEnd('\\', '/');
                    var name = Path.GetFileName(trimmed);
                    if (string.IsNullOrEmpty(name))
                    {
                        name = trimmed;
                    }

                    result.Add(new VirtualDescriptor(name, isFolder, fileSize));
                }

                return result;
            }
            finally
            {
                GlobalUnlock(medium.UnionMember);
            }
        }
        finally
        {
            OleDropCom.ReleaseStgMedium(ref medium);
        }
    }

    private static string? ReadOleText(nint dataObject, ushort formatId)
    {
        if (formatId == 0 || !OleDropCom.HasFormat(dataObject, formatId, OleDropCom.TymedHGlobal))
        {
            return null;
        }

        var format = new OleDropCom.OleFormatEtc { Format = formatId, Aspect = OleDropCom.DvAspectContent, Index = -1, Tymed = OleDropCom.TymedHGlobal };
        if (OleDropCom.InvokeGetData(dataObject, ref format, out var medium) < 0)
        {
            return null;
        }

        try
        {
            if (medium.Tymed != OleDropCom.TymedHGlobal || medium.UnionMember == 0)
            {
                return null;
            }

            var size = GlobalSize(medium.UnionMember);
            if (size < 2)
            {
                return null;
            }

            var ptr = GlobalLock(medium.UnionMember);
            if (ptr == 0)
            {
                return null;
            }

            try
            {
                var maxChars = (int)Math.Min(size / 2, 16_384);
                return ReadNullTerminatedUnicode(ptr, maxChars);
            }
            finally
            {
                GlobalUnlock(medium.UnionMember);
            }
        }
        finally
        {
            OleDropCom.ReleaseStgMedium(ref medium);
        }
    }

    private static (byte[]? Bytes, string Failure) CopyHGlobal(nint hGlobal, long? expectedSize)
    {
        var globalSize = GlobalSize(hGlobal);
        var ptr = GlobalLock(hGlobal);
        if (ptr == 0)
        {
            return (null, "the source's memory could not be locked");
        }

        try
        {
            if (expectedSize is >= 0 and var declared && (ulong)declared > globalSize)
            {
                return (null, "the dropped file was shorter than its declared size");
            }

            var length = expectedSize is >= 0 and var exact ? (ulong)exact : globalSize;
            if (length > int.MaxValue)
            {
                return (null, TooLargeForMemory);
            }

            var bytes = new byte[(int)length];
            if (bytes.Length > 0)
            {
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
            }

            return (bytes, "");
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }
    }

    private static string ReadNullTerminatedUnicode(nint ptr, int maxChars)
    {
        var length = 0;
        while (length < maxChars && Marshal.ReadInt16(ptr, length * 2) != 0)
        {
            length++;
        }

        return length == 0 ? "" : Marshal.PtrToStringUni(ptr, length);
    }

    private static string ReadNullTerminatedAnsi(nint ptr, int maxChars)
    {
        var length = 0;
        while (length < maxChars && Marshal.ReadByte(ptr, length) != 0)
        {
            length++;
        }

        return length == 0 ? "" : Marshal.PtrToStringAnsi(ptr, length);
    }

    private readonly record struct VirtualDescriptor(string Name, bool IsFolder, long? FileSize);
}
