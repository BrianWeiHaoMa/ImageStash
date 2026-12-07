using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Avalonia.Input;
using MicroCom.Runtime;

namespace ImageStash.Windows.Tests.Support;

/// <summary>
/// Mock Win32 COM <c>IDataObject</c> + <c>IDataObjectAsyncCapability</c> wrapped directly in Avalonia 12.1.4's
/// <c>OleDataObjectToDataTransferWrapper</c> so seam checks exercise the real native OLE path without a live shell.
/// </summary>
[ComVisible(true)]
internal sealed class MockOleDataObject : IDataObject, MockOleDataObject.IDataObjectAsyncCapability
{
    private const uint FdAttributes = 0x00000004;
    private const uint FdFileSize = 0x00000040;
    private const uint FileAttributeDirectory = 0x00000010;
    private const int UnicodeDescriptorStride = 592;
    private const int DescriptorFileNameOffset = 72;

    private static readonly short CfFileGroupDescriptorW = unchecked((short)RegisterClipboardFormatW("FileGroupDescriptorW"));
    private static readonly short CfFileContents = unchecked((short)RegisterClipboardFormatW("FileContents"));
    private static readonly short CfUnicodeText = 13;

    private readonly IReadOnlyList<MockDescriptor> descriptors;
    private readonly string? linkText;
    private readonly bool singleShot;
    private readonly bool asyncMode;
    private readonly HashSet<int> servedIndices = [];
    private readonly List<nint> trackedStreamPtrs = [];
    private bool ended;

    public MockOleDataObject(IReadOnlyList<MockDescriptor> descriptors, bool singleShot = false, bool asyncMode = true)
    {
        this.descriptors = descriptors;
        this.singleShot = singleShot;
        this.asyncMode = asyncMode;
    }

    private MockOleDataObject(string linkText)
    {
        descriptors = [];
        this.linkText = linkText;
        asyncMode = false;
    }

    public static MockOleDataObject LinkOnly(string url) => new(url);

    public int FileContentsCalls { get; private set; }
    public int StartOperationCalls { get; private set; }
    public int EndOperationCalls { get; private set; }
    public int? LastEndOperationHr { get; private set; }
    public uint? LastEndOperationEffects { get; private set; }

    /// <summary>
    /// Wraps this mock in Avalonia's real <c>OleDataObjectToDataTransferWrapper</c> and returns the unwrapped
    /// <see cref="IDataTransfer"/> directly so <c>WindowsClipboardAndDrops</c> takes its native OLE branch, plus a
    /// disposable scope that releases both the wrapper and temporary MicroCom proxy.
    /// </summary>
    public (IDataTransfer Transfer, IDisposable Scope) WrapAsAvaloniaOleTransfer()
    {
        var avaloniaWin32 = typeof(Avalonia.Win32PlatformOptions).Assembly;
        var wrapperType = avaloniaWin32.GetType("Avalonia.Win32.OleDataObjectToDataTransferWrapper", throwOnError: true)!;
        var iDataObjectType = avaloniaWin32.GetType("Avalonia.Win32.Win32Com.IDataObject", throwOnError: true)!;
        var nativePtr = Marshal.GetComInterfaceForObject<MockOleDataObject, IDataObject>(this);
        var proxy = (IDisposable)MicroComRuntime.CreateProxyFor(iDataObjectType, nativePtr, ownsHandle: true);
        var wrapper = Activator.CreateInstance(wrapperType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [proxy], null)!;
        return ((IDataTransfer)wrapper, new CompositeScope((IDisposable)wrapper, proxy));
    }

    public void AssertAllStreamsReleased()
    {
        foreach (var ptr in trackedStreamPtrs)
        {
            // Each tracked pointer carries 1 test-owned reference; any count > 1 means a COM leak.
            Marshal.AddRef(ptr);
            var count = Marshal.Release(ptr);
            Marshal.Release(ptr);
            Assert.AreEqual(1, count, "every marshaled IStream reference must be released");
        }

        trackedStreamPtrs.Clear();
    }

    public int QueryGetData(ref FORMATETC format)
    {
        if (linkText is not null)
        {
            return format.cfFormat == CfUnicodeText && (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : unchecked((int)0x80040064);
        }

        if (format.cfFormat == CfFileGroupDescriptorW && (format.tymed & TYMED.TYMED_HGLOBAL) != 0)
        {
            return 0;
        }

        if (format.cfFormat == CfFileContents && (format.tymed & (TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL)) != 0)
        {
            return 0;
        }

        return unchecked((int)0x80040064);
    }

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        medium = default;
        if (linkText is not null && format.cfFormat == CfUnicodeText)
        {
            var bytes = Encoding.Unicode.GetBytes(linkText + '\0');
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = AllocHGlobal(bytes) };
            return;
        }

        if (format.cfFormat == CfFileGroupDescriptorW)
        {
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = BuildDescriptorBlock(descriptors) };
            return;
        }

        if (format.cfFormat == CfFileContents)
        {
            FileContentsCalls++;
            if (ended || (singleShot && !servedIndices.Add(format.lindex)))
            {
                Marshal.ThrowExceptionForHR(unchecked((int)0x80004005));
            }

            if (format.lindex < 0 || format.lindex >= descriptors.Count)
            {
                Marshal.ThrowExceptionForHR(unchecked((int)0x80070057));
            }

            var d = descriptors[format.lindex];
            if (d.FailureHr < 0)
            {
                Marshal.ThrowExceptionForHR(d.FailureHr);
            }

            if (d.UseStream)
            {
                var stream = new MemoryComStream(d.Bytes!, d.StartAtEnd);
                var ptr = Marshal.GetComInterfaceForObject<MemoryComStream, IStream>(stream);
                Marshal.AddRef(ptr);
                trackedStreamPtrs.Add(ptr);
                medium = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = ptr };
                return;
            }

            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = AllocHGlobal(d.Bytes!) };
            return;
        }

        Marshal.ThrowExceptionForHR(unchecked((int)0x80040064));
    }

    public int SetAsyncMode(int fDoOpAsync) => 0;

    public int GetAsyncMode(out int pfIsOpAsync)
    {
        pfIsOpAsync = asyncMode ? 1 : 0;
        return 0;
    }

    public int StartOperation(nint pbcReserved)
    {
        StartOperationCalls++;
        return 0;
    }

    public int InOperation(out int pfInAsyncOp)
    {
        pfInAsyncOp = StartOperationCalls > EndOperationCalls ? 1 : 0;
        return 0;
    }

    public int EndOperation(int hResult, nint pbcReserved, uint dwEffects)
    {
        EndOperationCalls++;
        LastEndOperationHr = hResult;
        LastEndOperationEffects = dwEffects;
        ended = true;
        return 0;
    }

    public int DAdvise(ref FORMATETC pFormatetc, ADVF advf, IAdviseSink adviseSink, out int connection) { connection = 0; return unchecked((int)0x80004001); }
    public void DUnadvise(int connection) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
    public int EnumDAdvise(out IEnumSTATDATA? enumAdvise) { enumAdvise = null; return unchecked((int)0x80040003); }
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotImplementedException();
    public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut) { formatOut = default; return unchecked((int)0x80040064); }
    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
    public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));

    internal readonly record struct MockDescriptor(string Name, byte[]? Bytes, bool UseStream, bool IsFolder, int FailureHr, bool StartAtEnd = false)
    {
        public static MockDescriptor Stream(string name, byte[] bytes, bool startAtEnd = false) => new(name, bytes, UseStream: true, IsFolder: false, FailureHr: 0, StartAtEnd: startAtEnd);
        public static MockDescriptor HGlobal(string name, byte[] bytes) => new(name, bytes, UseStream: false, IsFolder: false, FailureHr: 0);
        public static MockDescriptor Folder(string name) => new(name, null, UseStream: false, IsFolder: true, FailureHr: 0);
        public static MockDescriptor Failing(string name, int hr) => new(name, null, UseStream: true, IsFolder: false, FailureHr: hr);
    }

    [ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDataObjectAsyncCapability
    {
        [PreserveSig] int SetAsyncMode(int fDoOpAsync);
        [PreserveSig] int GetAsyncMode(out int pfIsOpAsync);
        [PreserveSig] int StartOperation(nint pbcReserved);
        [PreserveSig] int InOperation(out int pfInAsyncOp);
        [PreserveSig] int EndOperation(int hResult, nint pbcReserved, uint dwEffects);
    }

    private sealed class CompositeScope(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
        }
    }

    [ComVisible(true)]
    private sealed class MemoryComStream(byte[] data, bool startAtEnd) : IStream
    {
        private int position = startAtEnd ? data.Length : 0;

        public void Read(byte[] pv, int cb, nint pcbRead)
        {
            var count = Math.Min(cb, data.Length - position);
            if (count > 0)
            {
                Array.Copy(data, position, pv, 0, count);
                position += count;
            }

            if (pcbRead != 0)
            {
                Marshal.WriteInt32(pcbRead, count);
            }
        }

        public void Seek(long dlibMove, int dwOrigin, nint plibNewPosition)
        {
            long target = dwOrigin switch
            {
                0 => dlibMove,
                1 => position + dlibMove,
                2 => data.Length + dlibMove,
                _ => throw new ArgumentOutOfRangeException(nameof(dwOrigin)),
            };
            position = (int)Math.Clamp(target, 0, data.Length);
            if (plibNewPosition != 0)
            {
                Marshal.WriteInt64(plibNewPosition, position);
            }
        }

        public void Write(byte[] pv, int cb, nint pcbWritten) => Marshal.ThrowExceptionForHR(unchecked((int)0x80030005));
        public void SetSize(long libNewSize) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
        public void CopyTo(IStream pstm, long cb, nint pcbRead, nint pcbWritten) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
        public void Commit(int grfCommitFlags) { }
        public void Revert() { }
        public void LockRegion(long libOffset, long cb, int dwLockType) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
        public void UnlockRegion(long libOffset, long cb, int dwLockType) => Marshal.ThrowExceptionForHR(unchecked((int)0x80004001));
        public void Stat(out STATSTG pstatstg, int grfStatFlag) { pstatstg = new STATSTG { cbSize = data.Length }; }
        public void Clone(out IStream ppstm) { ppstm = null!; Marshal.ThrowExceptionForHR(unchecked((int)0x80004001)); }
    }

    private static nint BuildDescriptorBlock(IReadOnlyList<MockDescriptor> descriptors)
    {
        var total = 4 + descriptors.Count * UnicodeDescriptorStride;
        var buffer = new byte[total];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), (uint)descriptors.Count);
        for (var i = 0; i < descriptors.Count; i++)
        {
            var d = descriptors[i];
            var offset = 4 + i * UnicodeDescriptorStride;
            uint flags = FdAttributes;
            if (d.Bytes is not null)
            {
                flags |= FdFileSize;
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + 64, 4), (uint)((ulong)d.Bytes.Length >> 32));
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + 68, 4), (uint)d.Bytes.Length);
            }

            BitConverter.TryWriteBytes(buffer.AsSpan(offset, 4), flags);
            if (d.IsFolder)
            {
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + 36, 4), FileAttributeDirectory);
            }

            var nameBytes = Encoding.Unicode.GetBytes(d.Name);
            Array.Copy(nameBytes, 0, buffer, offset + DescriptorFileNameOffset, Math.Min(nameBytes.Length, 518));
        }

        return AllocHGlobal(buffer);
    }

    private static nint AllocHGlobal(byte[] bytes)
    {
        var mem = GlobalAlloc(0x0002, (nuint)Math.Max(1, bytes.Length));
        var ptr = GlobalLock(mem);
        try
        {
            if (bytes.Length > 0)
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            }
        }
        finally
        {
            GlobalUnlock(mem);
        }

        return mem;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint memory);
}
