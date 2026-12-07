using System.Runtime.InteropServices;

namespace ImageStash.Windows.Seams;

/// <summary>
/// Native Win32 COM interop for OLE virtual-file drops: <c>FORMATETC</c>/<c>STGMEDIUM</c> layouts, vtable calls into
/// <c>IDataObject</c>, <c>IDataObjectAsyncCapability</c>, and <c>IStream</c>, cross-apartment stream marshaling with
/// balanced <c>CoReleaseMarshalData</c> cleanup, and a <see cref="Stream"/> adapter that rewinds and releases on the
/// reading apartment.
/// </summary>
internal static class OleDropCom
{
    public const uint DvAspectContent = 1;
    public const uint TymedHGlobal = 1;
    public const uint TymedIStream = 4;
    private const uint DropEffectCopy = 1;
    private const uint StreamSeekSet = 0;

    public static readonly Guid IidIStream = new("0000000c-0000-0000-C000-000000000046");
    public static readonly Guid IidDataObjectAsyncCapability = new("3D8B0590-F691-11d2-8EA9-006097DF5BD4");

    public static bool HasFormat(nint dataObject, ushort formatId, uint tymed)
    {
        var format = new OleFormatEtc { Format = formatId, Aspect = DvAspectContent, Index = -1, Tymed = tymed };
        return InvokeQueryGetData(dataObject, ref format) == 0;
    }

    public static int InvokeGetData(nint dataObject, ref OleFormatEtc format, out OleStgMedium medium)
    {
        medium = default;
        var fn = Marshal.GetDelegateForFunctionPointer<DataObjectGetData>(VTableEntry(dataObject, 3));
        return fn(dataObject, ref format, out medium);
    }

    public static int InvokeQueryGetData(nint dataObject, ref OleFormatEtc format)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<DataObjectQueryGetData>(VTableEntry(dataObject, 5));
        return fn(dataObject, ref format);
    }

    public static AsyncOperationHandle? TryStartAsyncOperation(nint dataObject)
    {
        if (Marshal.QueryInterface(dataObject, in IidDataObjectAsyncCapability, out var asyncPtr) != 0 || asyncPtr == 0)
        {
            return null;
        }

        if (InvokeGetAsyncMode(asyncPtr, out var isOpAsync) < 0 || isOpAsync == 0)
        {
            Marshal.Release(asyncPtr);
            return null;
        }

        if (InvokeStartOperation(asyncPtr, 0) < 0)
        {
            Marshal.Release(asyncPtr);
            return null;
        }

        if (CoMarshalInterThreadInterfaceInStream(in IidDataObjectAsyncCapability, asyncPtr, out var marshalStream) >= 0 && marshalStream != 0)
        {
            Marshal.Release(asyncPtr);
            return new AsyncOperationHandle(marshalStream, directPtr: 0);
        }

        return new AsyncOperationHandle(marshalStream: 0, directPtr: asyncPtr);
    }

    public static byte[] ReadAllFromStream(nint streamPtr, Func<int, string> reasonForResult)
    {
        TryRewind(streamPtr);
        var readFn = Marshal.GetDelegateForFunctionPointer<SequentialStreamRead>(VTableEntry(streamPtr, 3));
        using var copy = new MemoryStream();
        var buffer = new byte[65_536];
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var basePtr = pinned.AddrOfPinnedObject();
            while (true)
            {
                var hr = readFn(streamPtr, basePtr, (uint)buffer.Length, out var read);
                if (hr < 0)
                {
                    throw new IOException(reasonForResult(hr), hr);
                }

                if (read == 0)
                {
                    break;
                }

                copy.Write(buffer, 0, (int)read);
            }
        }
        finally
        {
            pinned.Free();
        }

        return copy.ToArray();
    }

    public static void TryRewind(nint streamPtr)
    {
        // Providers may hand over an IStream positioned at EOF after writing; ignore errors on non-seekable streams.
        var seekFn = Marshal.GetDelegateForFunctionPointer<StreamSeek>(VTableEntry(streamPtr, 5));
        _ = seekFn(streamPtr, 0, StreamSeekSet, 0);
    }

    private static int InvokeGetAsyncMode(nint asyncCap, out int isOpAsync)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<AsyncGetMode>(VTableEntry(asyncCap, 4));
        return fn(asyncCap, out isOpAsync);
    }

    private static int InvokeStartOperation(nint asyncCap, nint bindCtx)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<AsyncStartOperation>(VTableEntry(asyncCap, 5));
        return fn(asyncCap, bindCtx);
    }

    private static int InvokeEndOperation(nint asyncCap, int hResult, nint bindCtx, uint effects)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<AsyncEndOperation>(VTableEntry(asyncCap, 7));
        return fn(asyncCap, hResult, bindCtx, effects);
    }

    internal static nint VTableEntry(nint comPtr, int slot) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(comPtr) + slot * IntPtr.Size);

    internal sealed class AsyncOperationHandle(nint marshalStream, nint directPtr) : IDisposable
    {
        private nint marshal = marshalStream;
        private nint direct = directPtr;
        private int succeeded;
        private int failureHr;

        public void MarkSucceeded() => Interlocked.Exchange(ref succeeded, 1);

        public void RecordFailure(int hr)
        {
            if (hr < 0)
            {
                Interlocked.CompareExchange(ref failureHr, hr, 0);
            }
        }

        public void Dispose()
        {
            var anySucceeded = Volatile.Read(ref succeeded) != 0;
            var hr = anySucceeded ? 0 : Volatile.Read(ref failureHr);
            var effect = anySucceeded ? DropEffectCopy : 0u;

            var m = Interlocked.Exchange(ref marshal, 0);
            if (m != 0)
            {
                if (CoGetInterfaceAndReleaseStream(m, in IidDataObjectAsyncCapability, out var ptr) >= 0 && ptr != 0)
                {
                    try
                    {
                        InvokeEndOperation(ptr, hr, 0, effect);
                    }
                    finally
                    {
                        Marshal.Release(ptr);
                    }
                }
                return;
            }

            var d = Interlocked.Exchange(ref direct, 0);
            if (d != 0)
            {
                try
                {
                    InvokeEndOperation(d, hr, 0, effect);
                }
                finally
                {
                    Marshal.Release(d);
                }
            }
        }
    }

    internal sealed class VirtualStreamHolder(nint marshalStream, OleStgMedium? heldMedium, AsyncOperationHandle? asyncOp, Func<int, string> reasonForResult) : IDisposable
    {
        private nint marshal = marshalStream;
        private OleStgMedium medium = heldMedium ?? default;
        private int hasMedium = heldMedium.HasValue ? 1 : 0;

        public Task<Stream> OpenRead()
        {
            var claimed = Interlocked.Exchange(ref marshal, 0);
            if (claimed == 0)
            {
                throw new ObjectDisposedException(nameof(VirtualStreamHolder));
            }

            var hr = CoGetInterfaceAndReleaseStream(claimed, in IidIStream, out var streamPtr);
            if (hr < 0 || streamPtr == 0)
            {
                var error = hr < 0 ? hr : unchecked((int)0x80004005);
                asyncOp?.RecordFailure(error);
                throw new IOException(reasonForResult(error), error);
            }

            TryRewind(streamPtr);
            return Task.FromResult<Stream>(new ComIStream(streamPtr, asyncOp, reasonForResult));
        }

        public void Dispose()
        {
            var unopened = Interlocked.Exchange(ref marshal, 0);
            if (unopened != 0)
            {
                // Unopened marshal packet: release its marshaled COM reference before releasing the packet stream.
                CoReleaseMarshalData(unopened);
                Marshal.Release(unopened);
            }

            if (Interlocked.Exchange(ref hasMedium, 0) != 0)
            {
                var toRelease = medium;
                medium = default;
                ReleaseStgMedium(ref toRelease);
            }
        }
    }

    internal sealed class ComIStream(nint streamPtr, AsyncOperationHandle? asyncOp, Func<int, string> reasonForResult) : Stream
    {
        private nint ptr = streamPtr;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (offset + count > buffer.Length)
            {
                throw new ArgumentException("Offset and count exceed buffer length.");
            }

            var current = Volatile.Read(ref ptr);
            ObjectDisposedException.ThrowIf(current == 0, this);
            if (count == 0)
            {
                return 0;
            }

            var fn = Marshal.GetDelegateForFunctionPointer<SequentialStreamRead>(VTableEntry(current, 3));
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var hr = fn(current, pinned.AddrOfPinnedObject() + offset, (uint)count, out var read);
                if (hr < 0)
                {
                    asyncOp?.RecordFailure(hr);
                    throw new IOException(reasonForResult(hr), hr);
                }

                if (read > 0)
                {
                    asyncOp?.MarkSucceeded();
                }

                return (int)read;
            }
            finally
            {
                pinned.Free();
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            var current = Interlocked.Exchange(ref ptr, 0);
            if (current != 0)
            {
                Marshal.Release(current);
            }

            base.Dispose(disposing);
        }

        ~ComIStream() => Dispose(false);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OleFormatEtc
    {
        public ushort Format;
        public nint TargetDevice;
        public uint Aspect;
        public int Index;
        public uint Tymed;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OleStgMedium
    {
        public uint Tymed;
        public nint UnionMember;
        public nint PUnkForRelease;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DataObjectGetData(nint self, ref OleFormatEtc format, out OleStgMedium medium);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DataObjectQueryGetData(nint self, ref OleFormatEtc format);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AsyncGetMode(nint self, out int isOpAsync);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AsyncStartOperation(nint self, nint bindCtx);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AsyncEndOperation(nint self, int hResult, nint bindCtx, uint effects);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SequentialStreamRead(nint self, nint buffer, uint cb, out uint pcbRead);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StreamSeek(nint self, long dlibMove, uint dwOrigin, nint plibNewPosition);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern void ReleaseStgMedium(ref OleStgMedium medium);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoMarshalInterThreadInterfaceInStream(in Guid riid, nint pUnk, out nint ppStm);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoGetInterfaceAndReleaseStream(nint pStm, in Guid riid, out nint ppv);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoReleaseMarshalData(nint pStm);
}
