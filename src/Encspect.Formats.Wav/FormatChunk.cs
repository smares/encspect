using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Wav;

// The fmt chunk: a WAVEFORMATEX (Multimedia Programming Interface and Data Specifications 1.0, "WAVE Format Chunk"; Microsoft's WAVEFORMATEX
// documentation), and for the extensible form a WAVEFORMATEXTENSIBLE. The figures after cbSize depend on the format tag; the structures of
// the tags the specifications give are read, the rest are bytes.
internal static class FormatChunk
{
    public static void Read(State s, Fields f, Node chunk, long length)
    {
        s.FormatChunks++;
        WaveFormat? format = ReadFormat(s, f, chunk, length);
        if (s.FormatChunks > 1)
        {
            s.Findings.Add(Severity.Warning, "wav.format-repeated", chunk, n => $"The file holds {Counts.Number(n + 1)} fmt chunks; the first one describes the audio and the others are read for their fields only.");
            return;
        }

        s.Format = format;
        s.FormatChunkNode = chunk;
        if (format is not null)
        {
            chunk.Value = Summary(format);
            Validate(s, format, chunk);
        }
    }

    private static string Summary(WaveFormat format)
    {
        string name = format.CodingName ?? "unlisted coding";
        string bits = format.Bits > 0 ? $", {Counts.Of(format.AudioBits, "bit", "bits")}" : string.Empty;
        return $"{name}, {Counts.Of(format.Channels, "channel", "channels")}, {Counts.Number(format.SampleRate)} Hz{bits}";
    }

    private static WaveFormat ReadFormat(State s, Fields f, Node chunk, long length)
    {
        int tag = f.Word("Format Tag", Explain.FormatTag, v => NodeValue.Text(FormatTags.Show(v)), Topics.WaveFormat);
        int channels = f.Word("Channels", Explain.Channels, "channels");
        uint rate = f.Dword("Samples per Second", Explain.SamplesPerSecond, "Hz");
        uint average = f.Dword("Average Bytes per Second", Explain.AverageBytesPerSecond, "bytes/s");
        int align = f.Word("Block Alignment", Explain.BlockAlignment, "bytes");

        // The common fields of WAVEFORMAT are 14 bytes; wBitsPerSample, which PCM and the formats that follow WAVEFORMATEX add, is the 15th and 16th.
        int bits = 0;
        if (f.Remaining >= 2)
        {
            bits = f.Word("Bits per Sample", Explain.BitsPerSample, "bits");
        }
        else
        {
            s.Findings.Add(Severity.Warning, "wav.format-short", chunk, _ =>
                $"The fmt chunk holds {Counts.Of(length, "byte", "bytes")}, fewer than the 16 of a PCMWAVEFORMAT: wBitsPerSample, which PCM and the formats that follow WAVEFORMATEX add after the 14 bytes of common fields, is missing, so the bits per sample are not known.");
        }

        int extra = 0;
        int? valid = null;
        uint? mask = null;
        Guid? sub = null;
        Node? data = null;
        BlockExtra? block = null;
        if (f.Remaining >= 2)
        {
            long cbAt = f.Position;
            extra = f.Word("Codec Specific Data Size", Explain.CodecSpecificDataSize, "bytes");
            if (extra > f.Remaining)
            {
                int stated = extra;
                long held = f.Remaining;
                Node size = chunk.Children[^1];
                s.Findings.Add(Severity.Warning, "wav.format-extra-size", size, _ =>
                    $"The fmt chunk's cbSize states {Counts.Of(stated, "byte", "bytes")} of format-specific data, but only {Counts.Of(held, "byte", "bytes")} follow; they are read as far as they go.");
                extra = (int)held;
            }

            long extraEnd = f.Position + extra;
            if (tag == FormatTags.Extensible)
            {
                if (extra >= 22)
                {
                    // The union of wValidBitsPerSample, wSamplesPerBlock and wReserved: valid bits cannot exceed the container, so without a
                    // container size the word is the samples per block of a compressed format.
                    valid = bits == 0
                        ? f.Word("Samples per Block", Explain.ExtensibleSamplesPerBlock, "samples", Topics.Extensible)
                        : f.Word("Valid Bits per Sample", Explain.ValidBitsPerSample, "bits", Topics.Extensible);
                    mask = f.Dword("Channel Mask", Explain.ChannelMask, v => NodeValue.Hex(v, 8), Topics.Extensible);
                    if (mask != 0)
                    {
                        long maskAt = f.Position - 4;
                        string speakers = ChannelLayouts.Speakers(ChannelLayouts.WaveMaskSpeakers(mask.Value));
                        chunk.Children[^1].Add("Speakers", maskAt, 4, speakers, Explain.MaskSpeakers, Topics.ChannelLayouts);
                    }

                    sub = f.Guid("Sub-Format", Explain.SubFormat, g => FormatTags.TagOfSubFormat(g) is { } t ? FormatTags.NameOf(t) ?? "unlisted coding"
                        : WaveFormatRoutes.BFormatTagOfSubFormat(g) is { } b ? $"Ambisonic B-format {FormatTags.NameOf(b)}" : FormatTags.NamedSubFormat(g)?.Name);
                    if (extra > 22)
                    {
                        data = f.Bytes("Codec Specific Data", extra - 22, Explain.CodecSpecificData, Topics.WaveCompressed);
                    }
                }
                else if (extra > 0)
                {
                    Node size = chunk.Children[^1];
                    int held = extra;
                    s.Findings.Add(Severity.Warning, "wav.extensible-incomplete", size, _ =>
                        $"The format tag is 0xFFFE (WAVEFORMATEXTENSIBLE), whose cbSize is at least 22 for the valid bits, the channel mask and the sub-format, but it states {Counts.Of(held, "byte", "bytes")}; the samples are read as integer PCM of the channels and the sample size the chunk states.");
                    data = f.Bytes("Codec Specific Data", extra, Explain.CodecSpecificData);
                }
                else
                {
                    s.Findings.Add(Severity.Warning, "wav.extensible-incomplete", chunk.Children[^1], _ =>
                        "The format tag is 0xFFFE (WAVEFORMATEXTENSIBLE), whose cbSize is at least 22 for the valid bits, the channel mask and the sub-format, but it states 0; the samples are read as integer PCM of the channels and the sample size the chunk states.");
                }
            }
            else if (extra > 0)
            {
                data = ReadExtra(f, tag, extra, out block);
            }

            if (f.Position < extraEnd)
            {
                f.Bytes("Codec Specific Data", extraEnd - f.Position, Explain.CodecSpecificData, Topics.WaveCompressed);
            }
        }
        else if (tag == FormatTags.Extensible && length >= 16)
        {
            s.Findings.Add(Severity.Warning, "wav.extensible-incomplete", chunk.Children[^1], _ =>
                "The format tag is 0xFFFE (WAVEFORMATEXTENSIBLE), whose cbSize is at least 22 for the valid bits, the channel mask and the sub-format, but the fmt chunk holds no cbSize; the samples are read as integer PCM of the channels and the sample size the chunk states.");
        }

        if (f.Remaining > 0)
        {
            f.Bytes("Extra Data", f.Remaining, Explain.ExtraData);
        }

        if (tag == FormatTags.ImaAdpcm && block is null)
        {
            int alignment = align;
            s.Findings.Add(Severity.Warning, "wav.ima-samples-per-block-missing", chunk, _ =>
                $"The format is IMA ADPCM, whose fmt chunk holds wSamplesPerBlock after cbSize, but this one {(length < 20 ? "ends before it" : "states a cbSize under 2")}; the samples per block follow from the block alignment of {Counts.Of(alignment, "byte", "bytes")}.");
        }

        return new WaveFormat(tag, channels, rate, average, align, bits, extra, (int)length) { ValidBits = valid, ChannelMask = mask, SubFormat = sub, CodecData = data, Block = block };
    }

    // The figures after cbSize that the specifications give for a format tag (RIFFNEW.pdf, the WAVE type of each; mmreg.h for MPEGLAYER3WAVEFORMAT).
    private static Node? ReadExtra(Fields f, int tag, int extra, out BlockExtra? block)
    {
        block = null;
        long start = f.Position;
        long end = start + extra;
        switch (tag)
        {
            case FormatTags.MicrosoftAdpcm when extra >= 4:
                int perBlock = f.Word("Samples per Block", Explain.SamplesPerBlock, "samples", Topics.WaveCompressed);
                int count = f.Word("Coefficient Sets", Explain.CoefficientSets, "sets", Topics.WaveCompressed);
                var pairs = new List<(int, int)>();
                long setsLength = Math.Min((long)count * 4, end - f.Position);
                Node sets = f.Node.Add(new Node("Coefficients", f.Position, setsLength, NodeValue.Integer(count, "sets", "set")) { Description = Explain.Coefficients, Topic = Topics.WaveCompressed });
                for (int i = 0; i < setsLength / 4; i++)
                {
                    if (i >= 64)
                    {
                        if (i < BlockCoding.MaxCoefficientPairs)
                        {
                            pairs.Add((unchecked((short)f.ReadWord()), unchecked((short)f.ReadWord())));
                        }
                        else
                        {
                            f.Reader.Skip(4);
                        }

                        continue;
                    }

                    long at = f.Position;
                    short first = unchecked((short)f.ReadWord());
                    short second = unchecked((short)f.ReadWord());
                    pairs.Add((first, second));
                    sets.Add($"Coefficient Set {i}", at, 4, $"{first}, {second}", Explain.CoefficientSet, Topics.WaveCompressed);
                }

                block = new BlockExtra(perBlock, pairs, count);
                return null;
            case FormatTags.ImaAdpcm or FormatTags.Gsm610 when extra >= 2:
                block = new BlockExtra(f.Word("Samples per Block", Explain.SamplesPerBlock, "samples", Topics.WaveCompressed), [], 0);
                return null;
            case FormatTags.Mpeg when extra >= 22:
                f.Word("Layer", Explain.MpegLayer, v => NodeValue.Text(MpegLayers(v)), Topics.WaveCompressed);
                f.Dword("Bitrate", Explain.MpegBitrate, v => v == 0 ? NodeValue.Text("0 (variable or not standard)") : NodeValue.Integer(v, "bit/s"), Topics.WaveCompressed);
                f.Word("Mode", Explain.MpegMode, v => NodeValue.Text(MpegModes(v)), Topics.WaveCompressed);
                f.Word("Mode Extension", Explain.MpegModeExtension, v => NodeValue.Hex(v, 4), Topics.WaveCompressed);
                f.Word("Emphasis", Explain.MpegEmphasis, v => NodeValue.Text(MpegEmphasis(v)), Topics.WaveCompressed);
                f.Word("Flags", Explain.MpegFlags, v => NodeValue.Hex(v, 4), Topics.WaveCompressed);
                f.Dword("Presentation Time Stamp Low", Explain.PtsLow, v => NodeValue.Integer(v), Topics.WaveCompressed);
                f.Dword("Presentation Time Stamp High", Explain.PtsHigh, v => NodeValue.Integer(v), Topics.WaveCompressed);
                return null;
            case FormatTags.MpegLayer3 when extra >= 12:
                f.Word("Identifier", Explain.Mp3Id, v => NodeValue.Text(v switch { 0 => "0 (unknown)", 1 => "1 (MPEG)", 2 => "2 (constant frame size)", _ => v.ToString(System.Globalization.CultureInfo.InvariantCulture) }), Topics.WaveCompressed);
                f.Dword("Flags", Explain.Mp3Flags, v => NodeValue.Text(v switch { 0 => "0 (padding as in ISO)", 1 => "1 (padding on)", 2 => "2 (padding off)", _ => $"0x{v:X8}" }), Topics.WaveCompressed);
                f.Word("Block Size", Explain.Mp3BlockSize, "bytes", Topics.WaveCompressed);
                f.Word("Frames per Block", Explain.Mp3FramesPerBlock, "frames", Topics.WaveCompressed);
                f.Word("Codec Delay", Explain.Mp3CodecDelay, "samples", Topics.WaveCompressed);
                return null;
            default:
                return f.Bytes("Codec Specific Data", extra, Explain.CodecSpecificData, Topics.WaveCompressed);
        }
    }

    private static string MpegLayers(int flags)
    {
        var names = new List<string>();
        if ((flags & 1) != 0)
        {
            names.Add("Layer I");
        }

        if ((flags & 2) != 0)
        {
            names.Add("Layer II");
        }

        if ((flags & 4) != 0)
        {
            names.Add("Layer III");
        }

        return $"0x{flags:X4} ({(names.Count == 0 ? "none" : string.Join(", ", names))})";
    }

    private static string MpegModes(int flags)
    {
        var names = new List<string>();
        if ((flags & 1) != 0)
        {
            names.Add("stereo");
        }

        if ((flags & 2) != 0)
        {
            names.Add("joint stereo");
        }

        if ((flags & 4) != 0)
        {
            names.Add("dual channel");
        }

        if ((flags & 8) != 0)
        {
            names.Add("single channel");
        }

        return $"0x{flags:X4} ({(names.Count == 0 ? "none" : string.Join(", ", names))})";
    }

    private static string MpegEmphasis(int value) => value switch
    {
        1 => "1 (no emphasis)",
        2 => "2 (50/15 µs emphasis)",
        3 => "3 (reserved)",
        4 => "4 (CCITT J.17)",
        _ => value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static void Validate(State s, WaveFormat format, Node chunk)
    {
        Node At(string name) => chunk.Children.FirstOrDefault(c => c.Name == name) ?? chunk;
        int coding = format.CodingTag;
        if (format.Channels == 0)
        {
            s.Findings.Add(Severity.Warning, "wav.channels-zero", At("Channels"), _ => "The fmt chunk states 0 channels.");
        }

        if (format.SampleRate == 0)
        {
            s.Findings.Add(Severity.Warning, "wav.sample-rate-zero", At("Samples per Second"), _ => "The fmt chunk states a sample rate of 0.");
        }

        if (FormatTags.IsLinear(coding) && format.Bits == 0 && format.FormatSize >= 16)
        {
            s.Findings.Add(Severity.Warning, "wav.bits-per-sample-zero", At("Bits per Sample"), _ => "The fmt chunk states 0 bits per sample for a coding that stores its samples as they are.");
        }

        if (coding == FormatTags.IeeeFloat && format.Bits is not (32 or 64) && format.Bits != 0)
        {
            int bits = format.Bits;
            s.Findings.Add(Severity.Warning, "wav.float-bits", At("Bits per Sample"), _ => $"The format is IEEE float with {Counts.Of(bits, "bit", "bits")} per sample; floating-point samples take 32 or 64 bits.");
        }

        if (coding is FormatTags.ALaw or FormatTags.MuLaw && format.Bits is not 8 && format.Bits != 0)
        {
            int bits = format.Bits;
            s.Findings.Add(Severity.Warning, "wav.companded-bits", At("Bits per Sample"), _ => $"The format is companded with {Counts.Of(bits, "bit", "bits")} per sample; the companded formats take 8.");
        }

        if (FormatTags.IsLinear(coding) && format.Bits > 0 && format.Bits % 8 == 0 && format.Channels > 0)
        {
            long expectedAlign = (long)format.Channels * format.Bits / 8;
            if (format.BlockAlign != expectedAlign)
            {
                int stated = format.BlockAlign;
                s.Findings.Add(Severity.Warning, "wav.block-align-mismatch", At("Block Alignment"), _ =>
                    $"The block alignment is {Counts.Of(stated, "byte", "bytes")}, but {Counts.Of(format.Channels, "channel", "channels")} of {Counts.Of(format.Bits, "bit", "bits")} take {Counts.Of(expectedAlign, "byte", "bytes")} per sample frame; {(DataChunks.IsWideSlot(format) ? "the alignment states a wider slot for each channel than the sample size, and no specification read says where a sample sits in it, so the samples are not decoded" : "the samples are read by the channels and the sample size, not by the alignment")}.");
            }

            Int128 expectedRate = (Int128)format.SampleRate * format.Channels * format.Bits / 8;
            if (format.BytesPerSecond != expectedRate)
            {
                long stated = format.BytesPerSecond;
                s.Findings.Add(Severity.Warning, "wav.average-bytes-mismatch", At("Average Bytes per Second"), _ =>
                    $"The average data rate is {Counts.Of(stated, "byte", "bytes")} per second, but the sample rate, channels and bits give {expectedRate.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}.");
            }
        }

        if (s.IsBw64 && !format.IsExtensible && format.ExtraSize != 0)
        {
            int extra = format.ExtraSize;
            s.Findings.Add(Severity.Warning, "wav.bw64-format-extra-data", At("Codec Specific Data Size"), _ =>
                $"The fmt chunk of a BW64 file states {Counts.Of(extra, "byte", "bytes")} of format-specific data, but ITU-R BS.2088 section 2.6.2 sets cbSize to zero (or leaves it out) outside the extensible form.");
        }

        if (format.IsBFormat && WaveFormatRoutes.BFormatChannelNames(format.Channels) is null)
        {
            int channels = format.Channels;
            s.Findings.Add(Severity.Info, "wav.b-format-channels", At("Channels"), _ =>
                $"The sub-format is Ambisonic B-format, whose specification gives 3 to 6 channels (W, X, Y, Z, U, V), but the file has {Counts.Of(channels, "channel", "channels")}; the samples are decoded and the channels are not named.");
        }

        if (format.IsExtensible && format.Bits > 0 && format.Bits % 8 != 0)
        {
            int bits = format.Bits;
            s.Findings.Add(Severity.Warning, "wav.extensible-container-bits", At("Bits per Sample"), _ =>
                $"The container size of an extensible format is {Counts.Of(bits, "bit", "bits")}, but WAVEFORMATEXTENSIBLE wants a whole number of bytes: its containers are byte-aligned.");
        }

        if (format.IsExtensible && format.Bits > 0 && format.ValidBits is { } valid && FormatTags.IsLinear(coding) && valid > format.Bits)
        {
            int bits = format.Bits;
            s.Findings.Add(Severity.Warning, "wav.valid-bits-exceed-container", At("Valid Bits per Sample"), _ =>
                $"The valid bits per sample ({valid}) are more than the {Counts.Of(bits, "bit", "bits")} of the container.");
        }

        if (format.IsExtensible && format.ChannelMask is { } mask && (mask & 0x7FFFFFFF) != 0 && BitOperations.PopCount(mask & 0x7FFFFFFF) != format.Channels)
        {
            int positions = BitOperations.PopCount(mask & 0x7FFFFFFF);
            int channels = format.Channels;
            bool isMore = positions > channels;
            s.Findings.Add(Severity.Info, "wav.channel-mask-mismatch", At("Channel Mask"), _ => isMore
                ? $"The channel mask names {Counts.Of(positions, "speaker", "speakers")}, but the file has {Counts.Of(channels, "channel", "channels")}; the extra bits, the most significant, are ignored."
                : $"The channel mask names {Counts.Of(positions, "speaker", "speakers")}, but the file has {Counts.Of(channels, "channel", "channels")}; the remaining channels are assigned to no speaker.", isMore ? "more" : "fewer");
        }
    }
}
