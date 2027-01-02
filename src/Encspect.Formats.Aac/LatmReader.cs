using Encspect.Core;

namespace Encspect.Formats.Aac;

// LATM, the multiplex of ISO/IEC 14496-3 1.7.3: an AudioMuxElement holds access units and, where useSameStreamMux is 0, the StreamMuxConfig they are read with.
// This reads the element's syntax and knows nothing of sync words or files.

// One layer of one program as StreamMuxConfig lays it out, in the order of PayloadLengthInfo() and PayloadMux().
internal readonly record struct LatmLayer(int FrameLengthType, int FixedBytes);

internal sealed class StreamMuxConfig
{
    public required bool HasSameTiming { get; init; }

    public required int SubFrames { get; init; }

    public required IReadOnlyList<LatmLayer> Layers { get; init; }

    public required long OtherDataBits { get; init; }

    // The first layer of the first program, which is the stream that is read: its configuration, the node of it and the configuration's bits.
    public required AacConfig Config { get; init; }

    public required Node ConfigNode { get; init; }

    public required byte[] ConfigBits { get; init; }

    public int Programs { get; init; }
}

internal static class LatmReader
{
    // StreamMuxConfig() (Table 1.49) from the position of fields, its nodes under parent. Null where it cannot be used, with problem saying why as the end of "The StreamMuxConfig ...".
    public static StreamMuxConfig? ReadConfig(BitFields f, Node parent, Action<Severity, string, string, Node> report, out string? problem)
    {
        int version = (int)f.Read(parent, "audioMuxVersion", 1, Explain.MuxVersion);
        if (version == 1 && f.Flag(parent, "audioMuxVersionA", Explain.MuxVersionA))
        {
            problem = "states audioMuxVersionA 1, which is reserved";
            return null;
        }

        if (version == 1)
        {
            GetValue(f, parent, "taraBufferFullness", Explain.TaraBufferFullness);
        }

        bool sameTiming = f.Flag(parent, "allStreamsSameTimeFraming", Explain.SameTimeFraming);
        int subFrames = (int)f.Read(parent, "numSubFrames", 6, Explain.SubFrames) + 1;
        int programs = (int)f.Read(parent, "numProgram", 4, Explain.Programs) + 1;
        var layers = new List<LatmLayer>();
        AacConfig? config = null;
        Node? configNode = null;
        byte[] configBits = [];
        AacConfig? last = null;
        int lastObjectType = 0;
        for (int program = 0; program < programs; program++)
        {
            int count = (int)f.Read(parent, "numLayer", 3, Explain.Layers) + 1;
            for (int layer = 0; layer < count; layer++)
            {
                if ((program == 0 && layer == 0) || !f.Flag(parent, "useSameConfig", Explain.UseSameConfig))
                {
                    int start = f.Position;
                    last = ReadAudioSpecificConfig(f, parent, version, report, out Node? node, out problem);
                    if (problem is not null)
                    {
                        return null;
                    }

                    if (configNode is null)
                    {
                        (config, configNode, configBits) = (last, node, f.Copy(start, f.Position));
                    }
                }

                int type = (int)f.Read(parent, "frameLengthType", 3, Explain.FrameLengthType);
                int fixedBytes = 0;
                switch (type)
                {
                    case 0:
                        f.Read(parent, "latmBufferFullness", 8, Explain.LatmBufferFullness);
                        int objectType = last?.ObjectType ?? 0;
                        if (!sameTiming && layer > 0 && objectType is 6 or 20 && lastObjectType is 8 or 24)
                        {
                            f.Read(parent, "coreFrameOffset", 6, Explain.CoreFrameOffset);
                        }

                        break;
                    case 1:
                        // The payload length in bits is 8 * (frameLength + 20).
                        fixedBytes = (int)f.Read(parent, "frameLength", 9, Explain.LatmFrameLength) + 20;
                        break;
                    case 3 or 4 or 5:
                        f.Read(parent, "CELPframeLengthTableIndex", 6, Explain.SpeechFrameLength);
                        break;
                    case 6 or 7:
                        f.Read(parent, "HVXCframeLengthTableIndex", 1, Explain.SpeechFrameLength);
                        break;
                }

                layers.Add(new LatmLayer(type, fixedBytes));
                lastObjectType = last?.ObjectType ?? 0;
            }
        }

        long otherBits = 0;
        if (f.Flag(parent, "otherDataPresent", Explain.OtherData))
        {
            if (version == 1)
            {
                otherBits = GetValue(f, parent, "otherDataLenBits", Explain.OtherData);
            }
            else
            {
                int start = f.Position;
                long escape;
                do
                {
                    escape = f.Take(1);
                    // More than a frame holds is all the same, so the sum stops growing there.
                    otherBits = Math.Min((otherBits << 8) + f.Take(8), int.MaxValue);
                }
                while (escape != 0);

                parent.Add(Node.FromBits("otherDataLenBits", f.Bytes, start, f.Position, NodeValue.Integer(otherBits, "bits"), description: Explain.OtherData));
            }
        }

        if (f.Flag(parent, "crcCheckPresent", Explain.CrcCheckPresent))
        {
            f.Read(parent, "crcCheckSum", 8, Explain.CrcCheckSum, v => NodeValue.Hex((ulong)v, 2));
        }

        problem = config is null ? "holds an AudioSpecificConfig that is not readable" : null;
        return config is null
            ? null
            : new StreamMuxConfig
            {
                HasSameTiming = sameTiming,
                SubFrames = subFrames,
                Layers = layers,
                OtherDataBits = otherBits,
                Config = config,
                ConfigNode = configNode!,
                ConfigBits = configBits,
                Programs = programs,
            };
    }

    // Version 0 states no length, so the configuration's own syntax says where it ends (1.6.2.1); version 1 states ascLen, fill bits included.
    private static AacConfig? ReadAudioSpecificConfig(BitFields f, Node parent, int version, Action<Severity, string, string, Node> report, out Node? node, out string? problem)
    {
        node = null;
        problem = null;
        long length = f.Remaining;
        if (version == 1)
        {
            length = GetValue(f, parent, "ascLen", Explain.AscLength);
            if (length > f.Remaining)
            {
                throw new EndOfStreamException();
            }
        }

        MappedBytes bytes = f.Bytes.SliceBits(f.Position, length);
        var read = new Node("AudioSpecificConfig", 0, 1);
        // The node is made once the configuration's length is known, so its findings wait for it.
        var found = new List<(Severity Severity, string Code, string Message, Node At)>();
        // Version 1 states a length that includes fill bits (ascLen, 1.7.3), so bits after the last field are no finding there.
        void Hold(Severity severity, string code, string message, Node at)
        {
            if (version == 0 || code != "aac.config-trailing-bits")
            {
                found.Add((severity, code, message, at));
            }
        }
        AacConfig? config;
        if (version == 1)
        {
            config = AudioSpecificConfig.Parse(bytes, (int)length, read, Hold);
        }
        else
        {
            config = AudioSpecificConfig.ParseUnsized(bytes, read, Hold, out int? used);
            if (used is not { } bits)
            {
                problem = "holds an AudioSpecificConfig whose end is unknown (an object type that is not analyzed, or a structure that is cut), so nothing after it can be read";
                return null;
            }

            length = bits;
        }

        int start = f.Position;
        f.Skip(length);
        node = f.Span("AudioSpecificConfig", start, config?.Codec ?? "unreadable", Explain.AudioSpecificConfig, read, Topics.AudioSpecificConfig);
        parent.Add(node);
        foreach ((Severity severity, string code, string message, Node at) in found)
        {
            report(severity, code, message, ReferenceEquals(at, read) ? node : at);
        }

        return config;
    }

    // LatmGetValue() (Table 1.50).
    private static long GetValue(BitFields f, Node parent, string name, string description)
    {
        int start = f.Position;
        int bytes = (int)f.Take(2) + 1;
        long value = f.Take(8 * bytes);
        parent.Add(Node.FromBits(name, f.Bytes, start, f.Position, NodeValue.Integer(value), description: description));
        return value;
    }

    // PayloadLengthInfo() and PayloadMux() of one subframe, with all streams in the same time framing (Tables 1.51 and 1.52): where the first stream's payload lies,
    // or false where a layer's frame length type is not read. A payload past the element's end throws EndOfStreamException, after first is set.
    public static bool ReadSubFrame(BitFields f, StreamMuxConfig config, out (int Start, int Bytes) first)
    {
        first = (f.Position, 0);
        int count = config.Layers.Count;
        Span<int> lengths = count <= 128 ? stackalloc int[count] : new int[count];
        for (int i = 0; i < count; i++)
        {
            LatmLayer layer = config.Layers[i];
            if (layer.FrameLengthType == 1)
            {
                lengths[i] = layer.FixedBytes;
            }
            else if (layer.FrameLengthType == 0)
            {
                int part;
                do
                {
                    part = (int)f.Take(8);
                    lengths[i] += part;
                }
                while (part == 255);
            }
            else
            {
                return false;
            }
        }

        first = (f.Position, lengths[0]);
        for (int i = 0; i < count; i++)
        {
            f.Skip(8L * lengths[i]);
        }

        return true;
    }
}
