// Raw COM access through vtable slots. The slot numbers come from the method order of the interfaces in the mingw-w64
// headers (IUnknown 0..2; IMFAttributes 3..32; IMFMediaType 33..37; IMFSample 33..46; IMFMediaBuffer 3..7;
// IMFTransform 3..25; IMFSinkWriter 3..11; IMFActivate 33..35; ICodecAPI 3..17). Every pointer-returning call is wrapped
// so that the object is released by Dispose.
using System.Runtime.InteropServices;

namespace AacFixtures;

public sealed class ComException : Exception
{
    public int Hr { get; }
    public string Step { get; }
    public ComException(string step, int hr) : base(step + " failed: " + Known.Hr(hr)) { Step = step; Hr = hr; }
}

public static unsafe class Native
{
    [DllImport("ole32.dll")] public static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] public static extern int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, IntPtr* result);
    [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(IntPtr* attributes, uint initialSize);
    [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(IntPtr* type);
    [DllImport("mfplat.dll")] public static extern int MFCreateSample(IntPtr* sample);
    [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(uint length, IntPtr* buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, IntPtr* writer);

    public static void Check(int hr, string step)
    {
        if (hr < 0) throw new ComException(step, hr);
    }
}

public unsafe class Unk : IDisposable
{
    public IntPtr P;
    public Unk(IntPtr p) { P = p; }
    protected void* Slot(int i) => (*(void***)P)[i];

    public int QueryInterface(Guid iid, out IntPtr result)
    {
        IntPtr r = IntPtr.Zero;
        int hr = ((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(0))(P, &iid, &r);
        result = r;
        return hr;
    }

    public void Dispose()
    {
        if (P != IntPtr.Zero)
        {
            ((delegate* unmanaged<IntPtr, uint>)Slot(2))(P);
            P = IntPtr.Zero;
        }
    }
}

public unsafe class Attrs : Unk
{
    public Attrs(IntPtr p) : base(p) { }

    public static Attrs Create()
    {
        IntPtr p;
        Native.Check(Native.MFCreateAttributes(&p, 4), "MFCreateAttributes");
        return new Attrs(p);
    }

    public int GetUInt32(Guid key, out uint value)
    {
        uint v = 0;
        int hr = ((delegate* unmanaged<IntPtr, Guid*, uint*, int>)Slot(7))(P, &key, &v);
        value = v;
        return hr;
    }

    public int GetGuid(Guid key, out Guid value)
    {
        Guid v = default;
        int hr = ((delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Slot(10))(P, &key, &v);
        value = v;
        return hr;
    }

    public byte[]? GetBlob(Guid key)
    {
        uint size = 0;
        if (((delegate* unmanaged<IntPtr, Guid*, uint*, int>)Slot(14))(P, &key, &size) < 0) return null;
        var buf = new byte[size];
        uint written = 0;
        fixed (byte* b = buf)
        {
            if (((delegate* unmanaged<IntPtr, Guid*, byte*, uint, uint*, int>)Slot(15))(P, &key, b, size, &written) < 0) return null;
        }

        return buf;
    }

    public int SetUInt32(Guid key, uint value) => ((delegate* unmanaged<IntPtr, Guid*, uint, int>)Slot(21))(P, &key, value);
    public int SetGuid(Guid key, Guid value) => ((delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Slot(24))(P, &key, &value);
    public int DeleteItem(Guid key) => ((delegate* unmanaged<IntPtr, Guid*, int>)Slot(19))(P, &key);

    public int SetBlob(Guid key, byte[] data)
    {
        fixed (byte* b = data)
        {
            return ((delegate* unmanaged<IntPtr, Guid*, byte*, uint, int>)Slot(26))(P, &key, b, (uint)data.Length);
        }
    }

    public int Count(out uint count)
    {
        uint c = 0;
        int hr = ((delegate* unmanaged<IntPtr, uint*, int>)Slot(30))(P, &c);
        count = c;
        return hr;
    }

    // value: a zeroed buffer of at least 32 bytes that receives a PROPVARIANT.
    public int GetItemByIndex(uint index, out Guid key, byte* value)
    {
        Guid k = default;
        int hr = ((delegate* unmanaged<IntPtr, uint, Guid*, byte*, int>)Slot(31))(P, index, &k, value);
        key = k;
        return hr;
    }

    public int CopyAllItems(Attrs destination) => ((delegate* unmanaged<IntPtr, IntPtr, int>)Slot(32))(P, destination.P);
}

public unsafe class MediaType : Attrs
{
    public MediaType(IntPtr p) : base(p) { }

    public static new MediaType Create()
    {
        IntPtr p;
        Native.Check(Native.MFCreateMediaType(&p), "MFCreateMediaType");
        return new MediaType(p);
    }

    public MediaType Clone()
    {
        var copy = Create();
        Native.Check(CopyAllItems(copy), "CopyAllItems");
        return copy;
    }
}

public unsafe class MBuffer : Unk
{
    public MBuffer(IntPtr p) : base(p) { }

    public static MBuffer Create(uint length)
    {
        IntPtr p;
        Native.Check(Native.MFCreateMemoryBuffer(length, &p), "MFCreateMemoryBuffer");
        return new MBuffer(p);
    }

    public int Lock(out byte* data, out uint max, out uint current)
    {
        byte* d = null; uint m = 0, c = 0;
        int hr = ((delegate* unmanaged<IntPtr, byte**, uint*, uint*, int>)Slot(3))(P, &d, &m, &c);
        data = d; max = m; current = c;
        return hr;
    }

    public int Unlock() => ((delegate* unmanaged<IntPtr, int>)Slot(4))(P);
    public int SetCurrentLength(uint length) => ((delegate* unmanaged<IntPtr, uint, int>)Slot(6))(P, length);
}

public unsafe class Sample : Attrs
{
    public Sample(IntPtr p) : base(p) { }

    public static new Sample Create()
    {
        IntPtr p;
        Native.Check(Native.MFCreateSample(&p), "MFCreateSample");
        return new Sample(p);
    }

    public long Duration()
    {
        long d = 0;
        ((delegate* unmanaged<IntPtr, long*, int>)Slot(37))(P, &d);
        return d;
    }

    public int SetSampleTime(long t) => ((delegate* unmanaged<IntPtr, long, int>)Slot(36))(P, t);
    public int SetSampleDuration(long d) => ((delegate* unmanaged<IntPtr, long, int>)Slot(38))(P, d);
    public int AddBuffer(MBuffer b) => ((delegate* unmanaged<IntPtr, IntPtr, int>)Slot(42))(P, b.P);

    public int ConvertToContiguousBuffer(out MBuffer? buffer)
    {
        IntPtr p = IntPtr.Zero;
        int hr = ((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(41))(P, &p);
        buffer = hr >= 0 && p != IntPtr.Zero ? new MBuffer(p) : null;
        return hr;
    }

    // Builds a sample of one buffer holding a copy of data[0..count).
    public static Sample FromBytes(byte[] data, int count, long time, long duration)
    {
        using var buffer = MBuffer.Create((uint)count);
        Native.Check(buffer.Lock(out byte* p, out _, out _), "IMFMediaBuffer::Lock");
        Marshal.Copy(data, 0, (IntPtr)p, count);
        buffer.Unlock();
        Native.Check(buffer.SetCurrentLength((uint)count), "IMFMediaBuffer::SetCurrentLength");
        var s = Create();
        Native.Check(s.AddBuffer(buffer), "IMFSample::AddBuffer");
        Native.Check(s.SetSampleTime(time), "IMFSample::SetSampleTime");
        Native.Check(s.SetSampleDuration(duration), "IMFSample::SetSampleDuration");
        return s;
    }

    public byte[] ReadBytes()
    {
        Native.Check(ConvertToContiguousBuffer(out var buf), "IMFSample::ConvertToContiguousBuffer");
        using (buf!)
        {
            Native.Check(buf!.Lock(out byte* p, out _, out uint len), "IMFMediaBuffer::Lock(out)");
            var bytes = new byte[len];
            Marshal.Copy((IntPtr)p, bytes, 0, (int)len);
            buf.Unlock();
            return bytes;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct OutputDataBuffer
{
    public uint StreamId;
    public IntPtr Sample;
    public uint Status;
    public IntPtr Events;
}

[StructLayout(LayoutKind.Sequential)]
public struct OutputStreamInfo
{
    public uint Flags;
    public uint Size;
    public uint Alignment;
}

public unsafe class Transform : Unk
{
    public Transform(IntPtr p) : base(p) { }

    // A fresh AAC encoder; the variable bitrate switch is set before any type is read.
    public static Transform Create(bool variableBitrate)
    {
        IntPtr p = IntPtr.Zero;
        Guid clsid = Known.AacEncoder, iid = Known.IidTransform;
        Native.Check(Native.CoCreateInstance(&clsid, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, &iid, &p), "CoCreateInstance");
        var transform = new Transform(p);
        if (variableBitrate)
        {
            Native.Check(transform.QueryInterface(Known.IidCodecApi, out IntPtr codec), "ICodecAPI");
            using var api = new CodecApi(codec);
            Native.Check(api.SetTrue(Known.AacVbrSwitch), "ICodecAPI::SetValue");
        }

        return transform;
    }

    public int GetOutputStreamInfo(uint stream, out OutputStreamInfo info)
    {
        OutputStreamInfo i = default;
        int hr = ((delegate* unmanaged<IntPtr, uint, OutputStreamInfo*, int>)Slot(7))(P, stream, &i);
        info = i;
        return hr;
    }

    public int GetOutputAvailableType(uint stream, uint index, out MediaType? type)
    {
        IntPtr p = IntPtr.Zero;
        int hr = ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, int>)Slot(14))(P, stream, index, &p);
        type = hr >= 0 && p != IntPtr.Zero ? new MediaType(p) : null;
        return hr;
    }

    public int SetInputType(uint stream, MediaType type) => ((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(15))(P, stream, type.P, 0);
    public int SetOutputType(uint stream, MediaType type) => ((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(16))(P, stream, type.P, 0);

    public int GetOutputCurrentType(uint stream, out MediaType? type)
    {
        IntPtr p = IntPtr.Zero;
        int hr = ((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(18))(P, stream, &p);
        type = hr >= 0 && p != IntPtr.Zero ? new MediaType(p) : null;
        return hr;
    }

    public int ProcessMessage(uint message, IntPtr parameter) => ((delegate* unmanaged<IntPtr, uint, IntPtr, int>)Slot(23))(P, message, parameter);
    public int ProcessInput(uint stream, Sample sample) => ((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(24))(P, stream, sample.P, 0);

    public int ProcessOutput(ref OutputDataBuffer buffer, out uint status)
    {
        uint s = 0;
        int hr;
        fixed (OutputDataBuffer* b = &buffer)
        {
            hr = ((delegate* unmanaged<IntPtr, uint, uint, OutputDataBuffer*, uint*, int>)Slot(25))(P, 0, 1, b, &s);
        }

        status = s;
        return hr;
    }
}

public unsafe class CodecApi : Unk
{
    public CodecApi(IntPtr p) : base(p) { }

    // ICodecAPI::SetValue with VT_BOOL true (wtypes.h: VT_BOOL = 11, VARIANT_TRUE = -1).
    public int SetTrue(Guid api)
    {
        byte* v = stackalloc byte[32];
        new Span<byte>(v, 32).Clear();
        *(ushort*)v = 11;
        *(short*)(v + 8) = -1;
        return ((delegate* unmanaged<IntPtr, Guid*, byte*, int>)Slot(9))(P, &api, v);
    }
}

public unsafe class SinkWriter : Unk
{
    public SinkWriter(IntPtr p) : base(p) { }

    public static SinkWriter Create(string url, Attrs attributes)
    {
        IntPtr p;
        Native.Check(Native.MFCreateSinkWriterFromURL(url, IntPtr.Zero, attributes.P, &p), "MFCreateSinkWriterFromURL");
        return new SinkWriter(p);
    }

    public int AddStream(MediaType target, out uint index)
    {
        uint i = 0;
        int hr = ((delegate* unmanaged<IntPtr, IntPtr, uint*, int>)Slot(3))(P, target.P, &i);
        index = i;
        return hr;
    }

    public int SetInputMediaType(uint index, MediaType type, Attrs? parameters = null) => ((delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, int>)Slot(4))(P, index, type.P, parameters?.P ?? IntPtr.Zero);
    public int BeginWriting() => ((delegate* unmanaged<IntPtr, int>)Slot(5))(P);
    public int WriteSample(uint index, Sample s) => ((delegate* unmanaged<IntPtr, uint, IntPtr, int>)Slot(6))(P, index, s.P);
    public int Finalize_() => ((delegate* unmanaged<IntPtr, int>)Slot(11))(P);
}
