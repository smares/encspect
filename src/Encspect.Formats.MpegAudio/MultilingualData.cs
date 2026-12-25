using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// The multilingual data of a frame (ml_audio_data, ISO/IEC 13818-3 2.5.1.18 and 2.5.2.18), which follow the multichannel data in the joined string: an allocation,
// scfsi and scalefactors for each subband and channel, then the sample codes in 12 groups of three at the full sample rate and 6 at half of it, coded as Layer II codes a
// mono channel. No CRC covers any of it.
internal sealed class MultilingualData
{
    public const int MaxChannels = 7;
    private const int Subbands = 30;
    private static readonly int[] ScalefactorCounts = [3, 2, 1, 2];

    private readonly byte[,] _allocation = new byte[MaxChannels, Subbands];
    private readonly byte[,] _scfsi = new byte[MaxChannels, Subbands];
    private readonly int[,] _allocationBit = new int[MaxChannels, Subbands];
    private readonly int[,] _scfsiBit = new int[MaxChannels, Subbands];
    private readonly int[,] _scalefactorBit = new int[MaxChannels, Subbands];

    private MultilingualData(int channels, bool isHalfRate, int table) => (Channels, IsHalfRate, Table) = (channels, isHalfRate, table);

    public int Channels { get; }

    public bool IsHalfRate { get; }

    // The bit allocation table: 11172-3 Table B.2a (0) or B.2b (1) by the stream's rate, 13818-3 Table B.1 (4) at half rate, whatever the bitrate.
    public int Table { get; }

    // The groups of three samples of one subband, and the samples of one channel.
    public int Groups => IsHalfRate ? 6 : 12;

    public int Samples => Groups * 3 * 32;

    public int Start { get; private set; }

    public int SideInfoEnd { get; private set; }

    public int End { get; private set; }

    // Whether the data lie within the joined string.
    public bool Fits { get; private set; }

    // A scalefactor index of 63, or a sample code of all ones.
    public bool HasForbiddenValue { get; private set; }

    // The bits of each channel: allocation, scfsi, scalefactors and samples.
    public int[] Bits { get; } = new int[MaxChannels];

    // The highest subband with an allocation in any channel, -1 for none.
    public int HighestSubband { get; private set; } = -1;

    public static int TableOf(int sampleRate, bool isHalfRate) => isHalfRate ? 4 : sampleRate == 48000 ? 0 : 1;

    // The scalefactor index plus one of a subband of a channel in one of the three parts, 0 where it is not coded.
    public byte[,,] Scalefactor { get; } = new byte[MaxChannels, Subbands, 3];

    public int Allocation(int channel, int subband) => _allocation[channel, subband];

    // Reads the data from the bit start of data, which may end at limit bits at most. withSamples reads the sample codes too, into the planes where they are not empty (one per
    // channel of stride entries, (group * 32 + subband) * 3 + sample); without, data need only reach the end of the scalefactors.
    public static MultilingualData Read(byte[] data, int start, int limit, int channels, bool isHalfRate, int table, bool withSamples, Span<int> planes = default, int stride = 0)
    {
        var ml = new MultilingualData(channels, isHalfRate, table) { Start = start };
        var bits = new BitReader(data);
        for (int skipped = 0; skipped < start; skipped += 31)
        {
            bits.Read(Math.Min(31, start - skipped));
        }

        int limitSubbands = Layer2AudioData.SubbandCount(table);
        for (int sb = 0; sb < limitSubbands; sb++)
        {
            int width = Layer2AudioData.AllocationWidth(Layer2AudioData.Levels(table, sb));
            for (int ch = 0; ch < channels; ch++)
            {
                ml._allocationBit[ch, sb] = bits.Position;
                int index = bits.Read(width);
                ml._allocation[ch, sb] = (byte)index;
                ml.Bits[ch] += width;
                if (index != 0)
                {
                    ml.HighestSubband = sb;
                }
            }
        }

        for (int sb = 0; sb < limitSubbands; sb++)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                if (ml._allocation[ch, sb] != 0)
                {
                    ml._scfsiBit[ch, sb] = bits.Position;
                    ml._scfsi[ch, sb] = (byte)bits.Read(2);
                    ml.Bits[ch] += 2;
                }
            }
        }

        for (int sb = 0; sb < limitSubbands; sb++)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                if (ml._allocation[ch, sb] == 0)
                {
                    continue;
                }

                ml._scalefactorBit[ch, sb] = bits.Position;
                int mask = 4 + ((19 >> ml._scfsi[ch, sb]) & 3);
                int current = 0;
                for (int part = 0, m = 4; m != 0; m >>= 1, part++)
                {
                    if ((mask & m) != 0)
                    {
                        current = bits.Read(6) + 1;
                        ml.HasForbiddenValue |= current == 64;
                        ml.Bits[ch] += 6;
                    }

                    ml.Scalefactor[ch, sb, part] = (byte)current;
                }
            }
        }

        ml.SideInfoEnd = bits.Position;
        long total = 0;
        for (int sb = 0; sb < limitSubbands; sb++)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                if (ml._allocation[ch, sb] != 0)
                {
                    int sampleBits = ml.Groups * Layer2AudioData.SampleBits(Layer2AudioData.Levels(table, sb)[ml._allocation[ch, sb]]);
                    total += sampleBits;
                    ml.Bits[ch] += sampleBits;
                }
            }
        }

        ml.End = (int)Math.Min(int.MaxValue, ml.SideInfoEnd + total);
        ml.Fits = ml.End <= limit && !bits.IsOverrun;
        if (withSamples && ml.Fits)
        {
            ml.ReadSamples(bits, planes, stride);
        }

        return ml;
    }

    private void ReadSamples(BitReader bits, Span<int> planes, int stride)
    {
        int limitSubbands = Layer2AudioData.SubbandCount(Table);
        for (int gr = 0; gr < Groups; gr++)
        {
            for (int sb = 0; sb < limitSubbands; sb++)
            {
                for (int ch = 0; ch < Channels; ch++)
                {
                    int index = _allocation[ch, sb];
                    if (index == 0)
                    {
                        continue;
                    }

                    int levels = Layer2AudioData.Levels(Table, sb)[index];
                    int at = (ch * stride) + (((gr * 32) + sb) * 3);
                    if (levels is 3 or 5 or 9)
                    {
                        int width = Layer2AudioData.SampleBits(levels);
                        int code = bits.Read(width);
                        HasForbiddenValue |= code == (1 << width) - 1;
                        for (int k = 0; k < 3; k++, code /= levels)
                        {
                            if (!planes.IsEmpty)
                            {
                                planes[at + k] = (code % levels) - (levels / 2);
                            }
                        }
                    }
                    else
                    {
                        int width = Layer2AudioData.SampleBits(levels) / 3;
                        for (int k = 0; k < 3; k++)
                        {
                            int code = bits.Read(width);
                            HasForbiddenValue |= code == (1 << width) - 1;
                            if (!planes.IsEmpty)
                            {
                                planes[at + k] = code - ((1 << (width - 1)) - 1);
                            }
                        }
                    }
                }
            }
        }
    }

    // The nodes of the data, for data whose bit 0 is the file's byte fileOffset.
    public Node ToNode(long fileOffset)
    {
        Node node = Layer2AudioData.Span("Multilingual Data", fileOffset, Start, End,
            Counts.Of(Channels, "channel", "channels"), description: Explain.Multilingual, topic: Topics.Multilingual);
        int limitSubbands = Layer2AudioData.SubbandCount(Table);
        Node allocation = node.Add(Layer2AudioData.Span("Bit Allocation", fileOffset, Start, FirstScfsi(), null, description: Explain.MlAllocation));
        Node scfsi = node.Add(Layer2AudioData.Span("SCFSI", fileOffset, FirstScfsi(), FirstScalefactor(), null, description: Explain.McScfsi));
        Node scalefactors = node.Add(Layer2AudioData.Span("Scalefactors", fileOffset, FirstScalefactor(), SideInfoEnd, null, description: Explain.MlScalefactors));
        for (int sb = 0; sb < limitSubbands; sb++)
        {
            int[] levels = Layer2AudioData.Levels(Table, sb);
            int width = Layer2AudioData.AllocationWidth(levels);
            Node group = allocation.Add(Layer2AudioData.Span($"Subband {sb}", fileOffset, _allocationBit[0, sb], _allocationBit[Channels - 1, sb] + width, null,
                description: Explain.Subband));
            for (int ch = 0; ch < Channels; ch++)
            {
                int count = levels[_allocation[ch, sb]];
                group.Add(Layer2AudioData.Span($"Channel {ch + 1}", fileOffset, _allocationBit[ch, sb], _allocationBit[ch, sb] + width,
                    count == 0 ? "None" : NodeValue.Integer(count, "levels"), description: Explain.MlChannelLevels));
            }

            List<int> used = [.. Enumerable.Range(0, Channels).Where(ch => _allocation[ch, sb] != 0)];
            if (used.Count == 0)
            {
                continue;
            }

            Node selections = scfsi.Add(Layer2AudioData.Span($"Subband {sb}", fileOffset, _scfsiBit[used[0], sb], _scfsiBit[used[^1], sb] + 2, null, description: Explain.Subband));
            Node factors = scalefactors.Add(Layer2AudioData.Span($"Subband {sb}", fileOffset, _scalefactorBit[used[0], sb],
                _scalefactorBit[used[^1], sb] + (6 * ScalefactorCounts[_scfsi[used[^1], sb]]), null, description: Explain.Subband));
            foreach (int ch in used)
            {
                selections.Add(Layer2AudioData.Span($"Channel {ch + 1}", fileOffset, _scfsiBit[ch, sb], _scfsiBit[ch, sb] + 2, NodeValue.Integer(_scfsi[ch, sb]),
                    description: Explain.McScfsiChannel));
                factors.Add(Layer2AudioData.Span($"Channel {ch + 1}", fileOffset, _scalefactorBit[ch, sb], _scalefactorBit[ch, sb] + (6 * ScalefactorCounts[_scfsi[ch, sb]]),
                    string.Join(", ", Enumerable.Range(0, 3).Select(part => (Scalefactor[ch, sb, part] - 1).ToString(CultureInfo.InvariantCulture))),
                    description: Explain.MlScalefactor));
            }
        }

        node.Add(Layer2AudioData.Span("Samples", fileOffset, SideInfoEnd, End, NodeValue.Integer((End - SideInfoEnd + 7) / 8, "bytes"), description: Explain.MlSamples));
        return node;
    }

    private int FirstScfsi()
    {
        for (int sb = 0; sb < Subbands; sb++)
        {
            for (int ch = 0; ch < Channels; ch++)
            {
                if (_allocation[ch, sb] != 0)
                {
                    return _scfsiBit[ch, sb];
                }
            }
        }

        return SideInfoEnd;
    }

    private int FirstScalefactor()
    {
        for (int sb = 0; sb < Subbands; sb++)
        {
            for (int ch = 0; ch < Channels; ch++)
            {
                if (_allocation[ch, sb] != 0)
                {
                    return _scalefactorBit[ch, sb];
                }
            }
        }

        return SideInfoEnd;
    }
}
