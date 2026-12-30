using Encspect.Core;

namespace Encspect.Formats.Aiff;

// The checks over the whole file, and the stream.
internal static class Summary
{
    public static void Finish(State s)
    {
        if (s.CommonChunks == 0)
        {
            s.Findings.Add(Severity.Warning, "aiff.no-common-chunk", s.Container, _ => "The file has no Common Chunk, so the parameters of the sound are not known.");
        }

        if (s.IsAifc)
        {
            if (s.VersionChunks == 0)
            {
                s.Findings.Add(Severity.Warning, "aiff.no-format-version", s.Container, _ => "The FORM is of type AIFC, which requires a Format Version Chunk; the file has none.");
            }
            else if (s.Version is { } version && version != Chunks.AifcVersion1)
            {
                s.Findings.Add(Severity.Warning, "aiff.format-version-unknown", s.VersionNode ?? s.Container, _ =>
                    $"The format version {version} is not the one the analyzer knows ({Chunks.AifcVersion1}, version 1 of AIFF-C), and the specification wants an exact comparison.");
            }
        }

        foreach ((int marker, Node reference) in s.MarkerReferences)
        {
            if (marker > 0 && s.MarkerIds?.Contains(marker) != true)
            {
                s.Findings.Add(Severity.Warning, "aiff.marker-missing", reference, n => $"{Counts.Of(n, "reference", "references")} to a marker ID the Marker Chunk does not hold.");
            }
        }

        if (s.Common is not { } common)
        {
            return;
        }

        if (s.Sound is null && common.Frames > 0)
        {
            s.Findings.Add(Severity.Warning, "aiff.no-sound-data", s.Container, _ => $"The Common Chunk states {Counts.Of(common.Frames, "sample frame", "sample frames")}, but the file has no Sound Data Chunk.");
        }

        if (common.Channels is > 0 and <= short.MaxValue)
        {
            AddStream(s, common);
        }
    }

    private static void AddStream(State s, CommonChunk common)
    {
        ParseContext context = s.Context;
        AifcType? type = AifcType.Of(common.Type);
        string codec = type?.Codec ?? CodecNames.Other;
        if (type is null)
        {
            string unknown = common.Type;
            s.Findings.Add(Severity.Info, "aiff.compression-unknown", common.Node, _ =>
                $"The compression type {unknown} is not one the analyzer lists, so the sound data is not interpreted; the audio is reported by the figures the Common Chunk states.");
        }

        int? frameBytes = type?.FrameBytes(common.Channels, common.SampleSize);
        long frames = common.Frames;
        // numSampleFrames counts compressed sample frames: packets of PacketSamples samples for ima4, ACE and MACE, and none is known for other packed codings.
        long? statedSamples = frameBytes is > 0 ? frames : type is { PacketSamples: > 0 } counted ? frames * counted.PacketSamples : null;
        long dataBytes = 0;
        long? codedSamples = null;
        string? refusal = null;
        bool isLengthKnown = true;
        if (s.Sound is { } sound)
        {
            dataBytes = sound.Length - 8 - sound.Offset;
            bool isOffsetPastEnd = dataBytes < 0;
            if (isOffsetPastEnd)
            {
                dataBytes = 0;
                s.Findings.Add(Severity.Warning, "aiff.sound-offset-past-end", sound.Node, _ =>
                    $"The sound data's offset of {Counts.Number(sound.Offset)} bytes is more than the {Counts.Of(sound.Length - 8, "byte", "bytes")} that follow the offset and block size fields.");
            }

            if (frameBytes is > 0)
            {
                long held = dataBytes / frameBytes.Value;
                long needed = frames * frameBytes.Value;
                if (frames == 0 && held > 0)
                {
                    frames = held;
                    s.Findings.Add(Severity.Warning, "aiff.sample-frames-zero", common.Node, _ =>
                        $"The Common Chunk states 0 sample frames, but the sound data holds {Counts.Of(held, "frame", "frames")}; they are counted.");
                }
                else if (held < frames)
                {
                    long stated = frames;
                    // A Sound Data Chunk that is whole and holds less than half the frames the Common Chunk states contradicts it (two whole fields disagree, as 65 channels over
                    // the data of a 2-channel file do), so the stream keeps the stated count and is not decoded; a cut chunk, or one that lacks only some frames, is counted at what it holds.
                    // Fewer bytes than stated frames is the exception (the lead, 2026-12-22): no layout has a frame below one byte, so the count is the wrong field whatever the layout says,
                    // and the frames the chunk holds are counted and decoded.
                    bool isCountWrong = !sound.IsCut && !isOffsetPastEnd && dataBytes < stated;
                    bool isContradiction = !sound.IsCut && !isCountWrong && held * 2 < stated;
                    if (isContradiction)
                    {
                        refusal = isOffsetPastEnd
                            ? $"The Common Chunk states {Counts.Of(stated, "sample frame", "sample frames")}, but the Sound Data Chunk's offset points past the end of the chunk, so it holds none"
                            : $"The Common Chunk states {Counts.Of(stated, "sample frame", "sample frames")} of {Counts.Of(frameBytes.Value, "byte", "bytes")}, but the whole Sound Data Chunk holds room for {Counts.Number(held)}, less than half, so the two contradict each other";
                    }
                    else
                    {
                        frames = held;
                    }

                    // The offset that points past the end has its own finding, which names the cause; the frames it leaves out are not a second one.
                    if (!isOffsetPastEnd)
                    {
                        s.Findings.Add(Severity.Warning, "aiff.sound-data-short", sound.Node, _ => isContradiction
                            ? $"The Common Chunk states {Counts.Of(stated, "sample frame", "sample frames")} of {Counts.Of(frameBytes.Value, "byte", "bytes")}, but the Sound Data Chunk is whole and holds room for {Counts.Number(held)}, less than half; the two contradict each other, so the stream is reported at the stated count and is not decoded."
                            : isCountWrong
                                ? $"The Common Chunk states {Counts.Of(stated, "sample frame", "sample frames")}, but the whole Sound Data Chunk holds {Counts.Of(dataBytes, "byte", "bytes")} of sound data, fewer than one byte a sample frame, which no sample layout allows; the count cannot be right, so the {Counts.Of(held, "sample frame", "sample frames")} of {Counts.Of(frameBytes.Value, "byte", "bytes")} it holds are counted."
                                : $"The Common Chunk states {Counts.Of(stated, "sample frame", "sample frames")} of {Counts.Of(frameBytes.Value, "byte", "bytes")}, but the sound data holds room for {Counts.Number(held)}; the frames it holds are counted.");
                    }
                }
                else if (!sound.IsSizeUnknown && sound.BlockSize == 0 && dataBytes - needed >= frameBytes.Value)
                {
                    long extra = dataBytes - needed;
                    s.Findings.Add(Severity.Info, "aiff.sound-data-extra", sound.Node, _ =>
                        $"The sound data holds {Counts.Of(extra, "byte", "bytes")} after the last of the {Counts.Of(frames, "sample frame", "sample frames")} the Common Chunk states, and no block size explains them.");
                }
            }
        }

        // A coding that packs samples in blocks counts its compressed sample frames in the Common Chunk: "the number of sample frames in the Sound Data
        // Chunk" (AIFF-C, section 4.0), where a compressed sample frame is the unit of appendix C. The packed codings whose frame is known
        // (ima4, ACE and MACE, AifcType) give their length as frames times the samples of one; the others state none.
        if (frameBytes is null)
        {
            if (type is { PacketSamples: > 0 } packed)
            {
                long held = s.Sound is null ? frames : dataBytes / ((long)packed.PacketBytesPerChannel * common.Channels);
                if (frames == 0 && s.Sound is not null && held > 0)
                {
                    // A count of 0 is no count: the packets the data holds are counted, as for the linear types (aiff.sample-frames-zero), and nothing is trimmed.
                    long found = held;
                    frames = held;
                    s.Findings.Add(Severity.Warning, "aiff.sample-frames-zero", common.Node, _ =>
                        $"The Common Chunk states 0 packets, but the sound data holds {Counts.Of(found, "packet", "packets")}; they are counted.");
                }

                long packets = Math.Min(frames, held);
                if (s.Sound is not null && held < frames)
                {
                    long stated = frames;
                    s.Findings.Add(Severity.Warning, "aiff.sound-data-short", s.Sound.Node, _ =>
                        $"The Common Chunk states {Counts.Of(stated, "packet", "packets")} of {Counts.Of(packed.PacketSamples, "sample", "samples")}, but the sound data holds room for {Counts.Number(held)}; the packets it holds are counted.");
                }
                else if (s.Sound is not null && held > frames && frames > 0)
                {
                    codedSamples = held * packed.PacketSamples;
                }

                frames = packets * packed.PacketSamples;
            }
            else if (s.Sound is not null && BlockCodingOf(common, type) is { } gsm && BlockBytesOf(s, gsm) is var (_, wholeBytes))
            {
                // No source read says what the Common Chunk's count means for "GSM ", so the stream's length is the samples of the whole frames the sound data holds, as for the decoder.
                frames = gsm.SamplesIn(wholeBytes);
            }
            else
            {
                frames = 0;
                isLengthKnown = false;
                if (type is not null)
                {
                    string coding = type.Codec;
                    s.Findings.Add(Severity.Info, "aiff.length-unknown", common.Node, _ =>
                        $"The coding is {coding}, which packs samples in blocks of a size no source read gives; the Common Chunk's count of frames is not taken for a number of sample frames, so the stream has no length.");
                }
            }
        }

        double rate = common.SampleRate;
        double duration = rate > 0 ? frames / rate : 0;
        double? bitrate = duration > 0 && s.Sound is not null && isLengthKnown ? (frameBytes is > 0 ? frames * frameBytes.Value * 8 : dataBytes * 8) / duration / 1000 : null;
        IReadOnlyList<Speaker>? layout = common.Channels is >= 1 and <= 3 ? AiffLayouts.Of(common.Channels) : null;
        if (s.Channel is { } chan)
        {
            if (chan.Channels != common.Channels)
            {
                long stated = chan.Channels;
                int channels = common.Channels;
                string field = chan.Field;
                s.Findings.Add(Severity.Warning, "aiff.channel-layout-differs", chan.Node, _ =>
                    $"The CHAN chunk's {field} states {Counts.Of(stated, "channel", "channels")}, but the Common Chunk states {Counts.Number(channels)}; the layout of the CHAN chunk is not used.");
            }
            else if (chan.Layout is not null)
            {
                layout = chan.Layout;
            }
        }

        int? bits = type is { IsLinear: true } ? (type.FixedBits ?? (common.SampleSize is >= 1 and <= 32 ? common.SampleSize : null)) : null;
        Node node = s.Sound?.Node ?? s.Container;
        Node Cover(string name, NodeValue? value, string description, string? topic = null) =>
            new(name, node.Offset, node.Length, value) { Description = description, Topic = topic };

        var statistics = new Node("Statistics", node.Offset, node.Length) { Kind = NodeKind.Statistics, Description = Explain.Statistics };
        IReadOnlyList<CategorySeries> categorySeries = [];
        Series? pitch = null;
        BlockFigures? figures = null;
        if (BlockCodingOf(common, type) is { } blocks && BlockBytesOf(s, blocks) is var (blockStart, blockBytes) && BlockFigures.For(blocks, null, Topics.Gsm610) is { } walked)
        {
            figures = walked;
            figures.Walk(s.Reader.Slice(blockStart, blockBytes), blockStart, blockBytes);
        }

        long lostSamples = figures is null ? 0 : figures.FramesWithoutMagic * Gsm610Syntax.FrameSamples;
        statistics.Add(Cover("Codec", codec, Explain.StatCodec, Topics.Compression));
        if (s.IsAifc)
        {
            statistics.Add(Cover("Compression Type", common.Type, Explain.StatCompressionType, Topics.Compression));
        }

        statistics.Add(Cover("Sample Frames", NodeValue.Integer(frames, "sample frames", "sample frame"), Explain.StatSampleFrames, Topics.PcmSamples));
        if (codedSamples is { } coded)
        {
            statistics.Add(Cover("Coded Samples", NodeValue.Integer(coded, "samples", "sample"), Explain.StatCodedSamples, Topics.Compression));
        }

        if (lostSamples > 0)
        {
            statistics.Add(Cover("Lost Samples", StreamInfo.LostSamplesValue(lostSamples, codedSamples ?? frames, common.IsRateValid ? (long)Math.Min(common.SampleRate, int.MaxValue) : 0), StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic));
        }

        statistics.Add(Cover("Duration", NodeValue.Decimal(duration, 3, "s"), Explain.StatDuration));
        if (common.IsRateValid && common.SampleRate > 0 && statedSamples is { } containerSamples)
        {
            ContainerLength.AddSamples(statistics, (name, value, description) => Cover(name, value, description), containerSamples, common.SampleRate, Explain.StatContainerSamples, Explain.StatContainerDuration);
        }
        if (common.IsRateValid)
        {
            statistics.Add(Cover("Sample Rate", common.SampleRate == Math.Floor(common.SampleRate) ? NodeValue.Integer((long)common.SampleRate, "Hz") : NodeValue.Decimal(common.SampleRate, 4, "Hz"), Explain.StatRate, Topics.ExtendedRate));
        }

        statistics.Add(Cover("Channels", NodeValue.Integer(common.Channels, "channels", "channel"), Explain.StatChannels, Topics.ChannelLayouts));
        if (layout is not null)
        {
            statistics.Add(Cover("Channel Layout", ChannelLayouts.Describe(layout), Explain.StatLayout, Topics.ChannelLayouts));
        }

        if (bits is not null)
        {
            statistics.Add(Cover("Bits per Sample", NodeValue.Integer(bits.Value, "bits", "bit"), Explain.StatBits, Topics.PcmSamples));
        }

        if (type is { IsLinear: true })
        {
            statistics.Add(Cover("Sample Format", type.IsFloat ? "IEEE 754 floating point" : type.IsUnsigned ? "unsigned integer" : "signed integer", Explain.StatSampleFormat, Topics.PcmSamples));
            statistics.Add(Cover("Byte Order", IsLittleEndian(s, type) ? "little-endian" : "big-endian", Explain.StatByteOrder, Topics.PcmSamples));
        }

        if (bitrate is not null)
        {
            statistics.Add(Cover("Average Bitrate", NodeValue.Decimal(bitrate.Value, 1, "kbps"), Explain.StatBitrate));
        }

        // The syntax of GSM 6.10's frames and ima4's packet headers, which the decoders read (Core.Abstractions' BlockFigures); ima4 has no figure to show, only fields to check.
        if (figures is not null)
        {
            figures.AddTo(statistics, Cover);
            categorySeries = figures.Build();
            pitch = figures.BuildPitch();
            if (figures.InvalidBlocks > 0)
            {
                long first = figures.FirstInvalidOffset;
                s.Findings.Add(Severity.Warning, "aiff.ima4-step-index-invalid", s.Sound!.Node, (int)Math.Min(figures.InvalidBlocks, int.MaxValue), count =>
                    $"{Counts.Of(count, "block", "blocks")} of ima4 hold a packet whose header states a step index past 88, the last of the step table, the first at 0x{first:X}; the decoder takes 88.");
            }
        }

        node.Add(statistics);
        StreamVerification? verification = DecodePcm(s, common, type, frames, frameBytes, layout, refusal) ?? DecodeBlocks(s, common, type);
        node.Kind = NodeKind.Stream;
        context.AddStream(new StreamInfo
        {
            Nodes = [node],
            Verification = verification,
            CategorySeries = categorySeries,
            Series = pitch is null ? [] : [pitch],
            Codec = codec,
            SampleRate = common.IsRateValid ? (int)Math.Min(Math.Round(common.SampleRate), int.MaxValue) : 0,
            Channels = common.Channels,
            ChannelMode = common.Channels switch { 1 => "Mono", 2 => "Stereo", > 2 => "Multichannel", _ => null },
            ChannelLayout = layout,
            BitsPerSample = bits,
            Samples = frames,
            LostSamples = lostSamples,
            CodedSamples = codedSamples,
            Duration = duration,
            AverageBitrate = bitrate,
        });
    }

    // The little-endian types, and in24 and in32 where the wave chunk's enda atom says so.
    private static bool IsLittleEndian(State s, AifcType type) => type.IsLittleEndian || (s.IsWaveLittleEndian && type.Id is "in24" or "in32");

    // The samples as they are stored go to the decoder "pcm" (docs/design/spectral-analysis.md, "WAV, Wave64 and AIFF: a PCM decoder"): the linear types, whose
    // sample points are output as stored in their bytes, and A-law and mu-law. The packed codings, an unlisted type and a sample size of 0 are not; a sample size over 32 bits (the AIFF specification allows 1 to 32) starts a session the decoder refuses.
    private static StreamVerification? DecodePcm(State s, CommonChunk common, AifcType? type, long frames, int? frameBytes, IReadOnlyList<Speaker>? layout, string? refusal)
    {
        if (type is null || s.Sound is not { } sound || frameBytes is not > 0)
        {
            return null;
        }

        // A float type with another sample size (aiff.sample-size-mismatch) leaves the bytes without a reading: float against integer, and nothing says which the
        // writer meant, so no samples are output. An integer type fixes the bytes of a sample, so a size that disagrees only changes the valid bits, and the samples are
        // read at the type's width.
        if (type.FixedBits is { } fixedBits && common.SampleSize != fixedBits && type.IsFloat)
        {
            return null;
        }

        int bytes = frameBytes.Value / common.Channels;
        PcmEncoding? encoding = type.Id switch
        {
            "alaw" => PcmEncoding.ALaw,
            "ulaw" => PcmEncoding.MuLaw,
            _ when !type.IsLinear => null,
            _ when type.IsFloat => PcmEncoding.Float,
            _ when type.IsUnsigned => PcmEncoding.UnsignedInteger,
            _ when type.FixedBits is null && common.SampleSize < 1 => null,
            _ => PcmEncoding.SignedInteger,
        };
        if (encoding is null)
        {
            return null;
        }

        var coding = new PcmCoding
        {
            Encoding = encoding.Value,
            IsBigEndian = !IsLittleEndian(s, type),
            ContainerBits = bytes * 8,
            MaxIntegerBits = 32,
            SampleRate = common.IsRateValid ? (int)Math.Min(Math.Round(common.SampleRate), int.MaxValue) : 0,
            ChannelLayout = layout,
        };
        IDecodeSession session = s.Context.StartDecoding(PcmCoding.CodecId, new DecodeSetup
        {
            Stream = sound.Node,
            Channels = common.Channels,
            BitsPerSample = coding.OutputBits,
            Samples = frames,
            Pcm = coding,
            Refusal = refusal,
        });
        if (session.IsDecoding)
        {
            long start = sound.Start + 8 + sound.Offset;
            long available = Math.Min(frames * frameBytes.Value, s.Reader.End - start);
            if (available > 0)
            {
                PcmFeed.Run(session, s.Reader.Slice(start, available), start, frames, frameBytes.Value, sound.Node);
            }
        }

        return session.Finish([]);
    }

    // The packed codings that have a decoder: "ima4", packets of 34 bytes for each channel that hold 64 samples (QuickTime File Format, IMA 4:1), and "GSM ", frames of 33 bytes that
    // hold 160 samples, of one channel. Every whole packet or frame of the sound data is decoded, whatever the Common Chunk's count says: for "GSM " no source read says what that
    // counts, so the decoder reads the data as far as it goes.
    private static BlockCoding? BlockCodingOf(CommonChunk common, AifcType? type)
    {
        if (type is null || common.Channels < 1)
        {
            return null;
        }

        int channels = common.Channels;
        int rate = common.IsRateValid ? (int)Math.Min(Math.Round(common.SampleRate), int.MaxValue) : 0;
        return type.Id switch
        {
            "ima4" => new BlockCoding { Kind = BlockKind.ImaQuickTime, Channels = channels, SampleRate = rate, BlockBytes = 34 * channels, SamplesPerBlock = 64 },
            "GSM " when channels == 1 => new BlockCoding { Kind = BlockKind.Gsm610, Channels = 1, SampleRate = rate, BlockBytes = 33, SamplesPerBlock = 160 },
            _ => null,
        };
    }

    // The whole blocks of the sound data: where they start and how many bytes they take, or null where the data holds none.
    private static (long Start, long Bytes)? BlockBytesOf(State s, BlockCoding coding)
    {
        if (s.Sound is not { } sound)
        {
            return null;
        }

        long start = sound.Start + 8 + sound.Offset;
        long available = Math.Min(sound.Length - 8 - sound.Offset, s.Reader.End - start);
        if (available < coding.BlockBytes)
        {
            return null;
        }

        return (start, available - (available % coding.BlockBytes));
    }

    private static StreamVerification? DecodeBlocks(State s, CommonChunk common, AifcType? type)
    {
        if (BlockCodingOf(common, type) is not { } coding || s.Sound is not { } sound || BlockBytesOf(s, coding) is not var (start, available))
        {
            return null;
        }

        IDecodeSession session = s.Context.StartDecoding(coding.CodecId, new DecodeSetup
        {
            Stream = sound.Node,
            Channels = coding.Channels,
            BitsPerSample = 16,
            Samples = coding.SamplesIn(available),
            Block = coding,
            IsLossy = true,
        });
        // The Common Chunk's count of packets is the trimmed stage of ima4: packets the sound data holds past it are padding that the measurements leave out. For "GSM " no source read says
        // what the count counts, so nothing is trimmed.
        if (type?.Id == "ima4" && common.Frames > 0 && common.Frames * 64 < coding.SamplesIn(available))
        {
            session.Trim(0, common.Frames * 64);
        }

        if (session.IsDecoding)
        {
            BlockFeed.Run(session, s.Reader.Slice(start, available), start, available, coding, sound.Node);
        }

        return session.Finish([]);
    }
}
