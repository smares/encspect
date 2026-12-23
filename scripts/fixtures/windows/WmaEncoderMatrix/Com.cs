// What the matrix needs on top of the decode probe's Interop.cs: the Sink Writer, attributes, IPropertyStore and PROPVARIANT. Interfaces list their methods in vtable order.
using System.Runtime.InteropServices;
using WmaDecodeProbe;

namespace WmaEncoderMatrix;

[ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFAttributes
{
    void GetItem();
    void GetItemType();
    void CompareItem();
    void Compare();
    void GetUINT32();
    void GetUINT64();
    void GetDouble();
    void GetGUID();
    void GetStringLength();
    void GetString();
    void GetAllocatedString();
    void GetBlobSize();
    void GetBlob();
    void GetAllocatedBlob();
    void GetUnknown();
    void SetItem();
    void DeleteItem();
    void DeleteAllItems();
    [PreserveSig] int SetUINT32(ref Guid key, uint value);
    [PreserveSig] int SetUINT64(ref Guid key, ulong value);
    void SetDouble();
    [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
    void SetString();
    void SetBlob();
    [PreserveSig] int SetUnknown(ref Guid key, [MarshalAs(UnmanagedType.IUnknown)] object value);
    void LockStore();
    void UnlockStore();
    void GetCount();
    void GetItemByIndex();
    void CopyAllItems();
}

[ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFSinkWriter
{
    [PreserveSig] int AddStream(IMFMediaType type, out uint streamIndex);
    [PreserveSig] int SetInputMediaType(uint streamIndex, IMFMediaType type, IMFAttributes? encodingParameters);
    [PreserveSig] int BeginWriting();
    [PreserveSig] int WriteSample(uint streamIndex, IMFSample sample);
    [PreserveSig] int SendStreamTick(uint streamIndex, long timestamp);
    [PreserveSig] int PlaceMarker(uint streamIndex, IntPtr context);
    [PreserveSig] int NotifyEndOfSegment(uint streamIndex);
    [PreserveSig] int Flush(uint streamIndex);
    [PreserveSig] int FinalizeWriter();
    [PreserveSig] int GetServiceForStream(uint streamIndex, ref Guid service, ref Guid iid, out IntPtr obj);
    [PreserveSig] int GetStatistics(uint streamIndex, IntPtr stats);
}

[StructLayout(LayoutKind.Sequential)]
public struct PropertyKey
{
    public Guid Fmtid;
    public uint Pid;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct PropVariant
{
    [FieldOffset(0)] public ushort Vt;
    [FieldOffset(8)] public long Data;
    [FieldOffset(16)] public long Data2;
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
    [PreserveSig] int Commit();
}

public static class Native2
{
    public static readonly Guid ClsidWmaEncoder = new("70f598e9-f4ab-495a-99e2-a7c4d3d89abf");
    public static readonly Guid IidPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
    public static readonly Guid EncoderConfig = new("ad91cd04-a7cc-4ac7-99b6-a57b9a4a7c70");

    [DllImport("mfplat.dll")]
    public static extern int MFCreateAttributes(out IMFAttributes attributes, uint initialSize);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    public static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IMFAttributes? attributes, out IMFSinkWriter writer);

    [DllImport("propsys.dll")]
    public static extern int PSCreateMemoryPropertyStore(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object store);

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PropVariant value);

    [DllImport("oleaut32.dll")]
    public static extern IntPtr SafeArrayCreateVector(ushort vt, int lower, uint count);

    [DllImport("oleaut32.dll")]
    public static extern int SafeArrayAccessData(IntPtr array, out IntPtr data);

    [DllImport("oleaut32.dll")]
    public static extern int SafeArrayUnaccessData(IntPtr array);

    [DllImport("oleaut32.dll")]
    public static extern int SafeArrayGetUBound(IntPtr array, uint dim, out int bound);
}
