// A Windows Media Video 9 stream beside the audio of a job, from a synthetic moving picture, as Microsoft's Sink Writer tutorial sets one up.
using System.Runtime.InteropServices;
using WmaDecodeProbe;

namespace WmaEncoderMatrix;

public sealed class VideoTrack(bool isQualityBased)
{
    private const int Width = 320, Height = 240, FrameRate = 10;
    private uint _stream;
    private int _picture;

    public bool Add(IMFSinkWriter writer, List<object> com, Func<string, int, bool> stage)
    {
        var output = Type("33564d57-0000-0010-8000-00aa00389b71", com);
        Set(output, "20332624-fb0d-4d9e-bd0d-cbf6786c102e", 300_000);
        if (!stage("addVideoStream", writer.AddStream((IMFMediaType)output, out _stream)))
        {
            return false;
        }

        IMFAttributes? attributes = null;
        if (isQualityBased)
        {
            var iid = Native2.IidPropertyStore;
            Native2.PSCreateMemoryPropertyStore(ref iid, out var memory);
            com.Add(memory);
            var store = (IPropertyStore)memory;
            stage("videoVbrEnabled", Runner.SetValue(store, Props.Get("VBRENABLED"), true, out _));
            stage("videoVbrQuality", Runner.SetValue(store, Props.Get("DESIRED_VBRQUALITY"), 75u, out _));
            Native2.MFCreateAttributes(out attributes, 1);
            com.Add(attributes);
            var key = Native2.EncoderConfig;
            attributes.SetUnknown(ref key, store);
        }

        return stage("setVideoInputType", writer.SetInputMediaType(_stream, (IMFMediaType)Type("00000016-0000-0010-8000-00aa00389b71", com), attributes));
    }

    public int WriteNext(IMFSinkWriter writer)
    {
        byte[] picture = new byte[Width * Height * 4];
        for (int y = 0, i = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++, i += 4)
            {
                picture[i] = (byte)(x + _picture * 7);
                picture[i + 1] = (byte)(y * 2 + _picture * 3);
                picture[i + 2] = (byte)((x ^ y) + _picture * 5);
            }
        }

        Native.MFCreateSample(out var sample);
        Native.MFCreateMemoryBuffer((uint)picture.Length, out var buffer);
        buffer.Lock(out IntPtr memory, out _, out _);
        Marshal.Copy(picture, 0, memory, picture.Length);
        buffer.Unlock();
        buffer.SetCurrentLength((uint)picture.Length);
        sample.AddBuffer(buffer);
        sample.SetSampleTime(_picture * 10_000_000L / FrameRate);
        sample.SetSampleDuration(10_000_000L / FrameRate);
        _picture++;
        int hr = writer.WriteSample(_stream, sample);
        Marshal.ReleaseComObject(sample);
        Marshal.ReleaseComObject(buffer);
        return hr;
    }

    private static IMFAttributes Type(string subtype, List<object> com)
    {
        Native.MFCreateMediaType(out var type);
        com.Add(type);
        var attributes = (IMFAttributes)type;
        foreach ((string key, string value) in new[] { ("48eba18e-f8c9-4687-bf11-0a74c9f96a8f", "73646976-0000-0010-8000-00aa00389b71"), ("f7e34c9a-42e8-4714-b74b-cb29d72c35e5", subtype) })
        {
            Guid k = new(key), v = new(value);
            attributes.SetGUID(ref k, ref v);
        }

        Set(attributes, "e2724bb8-e676-4806-b4b2-a8d6efb44ccd", 2);
        foreach ((string key, uint high, uint low) in new[] { ("1652c33d-d6b2-4012-b834-72030849a37d", (uint)Width, (uint)Height), ("c459a2e8-3d2c-4e44-b132-fee5156c7bb0", (uint)FrameRate, 1u), ("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6", 1u, 1u) })
        {
            Guid k = new(key);
            attributes.SetUINT64(ref k, (ulong)high << 32 | low);
        }

        return attributes;
    }

    private static void Set(IMFAttributes attributes, string key, uint value)
    {
        Guid k = new(key);
        attributes.SetUINT32(ref k, value);
    }
}
