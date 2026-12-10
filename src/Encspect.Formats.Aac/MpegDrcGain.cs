namespace Encspect.Formats.Aac;

// One drcGainSequence() as read (ISO/IEC 23003-4:2025 Table 56): where it lies in the access unit's own bits, whether it codes nodes (drcGainCodingMode 1) or one gain, its nodes and its
// lowest gain in eighths of a dB.
internal readonly record struct DrcGainSequenceRead(int Start, int End, bool HasNodes, int Nodes, int LowestEighths);

// The gains of one access unit: its sequences and the lowest gain over all their nodes (in eighths of a dB, null where it has no sequence that codes a gain).
internal sealed class DrcGainRead
{
    public List<DrcGainSequenceRead> Sequences { get; } = [];

    public int? LowestEighths { get; set; }

    public int ExtensionBits { get; set; }
}

// Reads uniDrcGain() (Table 55), the dynamic payload of MPEG-D DRC, for the gain sequences of the coefficients that state them in the stream (drcLocation 1). The gain values are exact
// multiples of 1/8 dB, so they are kept as integers. The structure follows libxaac's decoder/drc_src/impd_drc_dynamic_payload.c (Apache License 2.0, THIRD-PARTY-NOTICES.md).
internal static class MpegDrcGain
{
    // The default deltaTmin of 6.4.3 (Formulas 1 and 2): the power of two above 0.5 ms at the sample rate and up to 1 ms.
    public static int DefaultDeltaMin(int sampleRate)
    {
        int lowerBound = (sampleRate + 1000) / 2000;
        int result = 1;
        while (result <= lowerBound)
        {
            result <<= 1;
        }

        return result;
    }

    public static DrcGainRead Read(ref AacBits bits, DrcCoefficients coefficients, int sampleRate, int defaultFrameSize)
    {
        var read = new DrcGainRead();
        int frameSize = coefficients.FrameSize ?? defaultFrameSize;
        foreach (GainSequence sequence in coefficients.Sequences)
        {
            if (!sequence.IsCoded)
            {
                continue;
            }

            int start = bits.Original;
            var one = ReadSequence(ref bits, sequence, frameSize, sampleRate, start);
            read.Sequences.Add(one);
            if (read.LowestEighths is null || one.LowestEighths < read.LowestEighths)
            {
                read.LowestEighths = one.LowestEighths;
            }
        }

        if (bits.ReadBit())
        {
            while (true)
            {
                int type = (int)bits.Read(4);
                if (type == 0)
                {
                    break;
                }

                int length = (int)bits.Read(3) + 4;
                int size = (int)bits.Read(length) + 1;
                read.ExtensionBits += size;
                bits.MoveTo(bits.Original + size);
            }
        }

        return read;
    }

    private static DrcGainSequenceRead ReadSequence(ref AacBits bits, GainSequence sequence, int frameSize, int sampleRate, int start)
    {
        int deltaMin = sequence.TimeDeltaMin > 0 ? sequence.TimeDeltaMin : DefaultDeltaMin(sampleRate);
        if (deltaMin > frameSize || frameSize < 1)
        {
            throw new InvalidDataException("A DRC gain sequence has a time resolution coarser than the DRC frame.");
        }

        int maxNodes = frameSize / deltaMin;
        int z = 1;
        while (1 << z < 2 * maxNodes)
        {
            z++;
        }

        if (!bits.ReadBit())
        {
            int single = ReadInitialGain(ref bits, sequence.CodingProfile);
            return new DrcGainSequenceRead(start, bits.Original, false, 1, single);
        }

        int nodes = 0;
        bool last;
        do
        {
            nodes++;
            last = bits.ReadBit();
        }
        while (!last);

        if (sequence.Interpolation == 0)
        {
            for (int node = 0; node < nodes; node++)
            {
                if (!MpegDrcTables.ReadSlope(ref bits))
                {
                    throw new InvalidDataException("A DRC gain sequence holds a slope code that Table A.7 does not list.");
                }
            }
        }

        bool frameEnd = sequence.FullFrame || bits.ReadBit();
        int deltas = frameEnd ? nodes - 1 : nodes;
        for (int node = 0; node < deltas; node++)
        {
            int prefix = (int)bits.Read(2);
            int extra = MpegDrcTables.TimeDeltaBits(prefix, z);
            if (extra > 0)
            {
                bits.Read(extra);
            }
        }

        int gain = ReadInitialGain(ref bits, sequence.CodingProfile);
        int lowest = gain;
        for (int node = 1; node < nodes; node++)
        {
            int delta = MpegDrcTables.ReadGainDelta(ref bits, sequence.CodingProfile) ?? throw new InvalidDataException("A DRC gain sequence holds a gain delta code that Tables A.4 and A.5 do not list.");
            gain += delta;
            lowest = Math.Min(lowest, gain);
        }

        return new DrcGainSequenceRead(start, bits.Original, true, nodes, lowest);
    }

    // The gain of the first node (6.4.4, Table A.4 and A.5 headers), in eighths of a dB.
    private static int ReadInitialGain(ref AacBits bits, int profile)
    {
        if (profile == 0)
        {
            bool negative = bits.ReadBit();
            int magnitude = (int)bits.Read(8);
            return negative ? -magnitude : magnitude;
        }

        if (!bits.ReadBit())
        {
            return 0;
        }

        return -((int)bits.Read(profile == 1 ? 10 : 8) + 1);
    }
}
