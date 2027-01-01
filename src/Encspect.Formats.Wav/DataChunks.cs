using Encspect.Core;

namespace Encspect.Formats.Wav;

// The data chunk and what follows from it: the checks over the whole file, the hand-over of the audio to a codec parser, and the stream.
internal static class DataChunks
{
    // A linear format whose block alignment is a slot of a container width (2, 3, 4 or 8 bytes) for each channel, more than the sample size takes (24-bit samples in
    // slots of 4 bytes). No specification read says where the sample sits in the wider slot, so such samples are not decoded. Any other alignment is a wrong one.
    public static bool IsWideSlot(WaveFormat format) =>
        FormatTags.IsLinear(format.CodingTag) && format.Channels > 0 && format.BytesPerSample > 0 && format.BlockAlign > 0
        && format.BlockAlign % format.Channels == 0 && format.BlockAlign / format.Channels is 2 or 3 or 4 or 8 && format.BlockAlign / format.Channels > format.BytesPerSample;

    public static void Read(State s, Fields f, Node chunk, long length)
    {
        if (s.Data is not null && s.ListType == "wavl" && ReferenceEquals(s.WavlList, s.CurrentList))
        {
            s.WavlExtraBytes += length;
            s.WavlPieces.Add(new WavlPiece(s.CurrentList!, f.Reader.Start, length, 0, chunk));
            return;
        }

        if (s.Data is not null)
        {
            s.Findings.Add(Severity.Warning, "wav.data-repeated", chunk, n => $"The file holds {Counts.Number(n + 1)} data chunks; the first one is the audio and the others are not counted.");
            return;
        }

        if (s.FormatChunks == 0)
        {
            s.IsDataBeforeFormat = true;
        }

        s.Data = new DataChunk(chunk, f.Reader.Start, length, s.ChunkStated, s.ChunkSizeIsUnknown);
        s.WavlList = s.ListType == "wavl" ? s.CurrentList : null;
        if (s.WavlList is not null)
        {
            s.WavlPieces.Add(new WavlPiece(s.WavlList, f.Reader.Start, length, 0, chunk));
        }

        s.DataSize32 = s.ChunkSize32;
        s.FirstDataNode = chunk;
    }

    // The checks over the chunks, then the stream.
    public static void Finish(State s)
    {
        ParseContext context = s.Context;
        if (s.FormatChunks == 0)
        {
            if (!s.IsNodeLimitReached)
            {
                s.Findings.Add(Severity.Warning, "wav.no-format-chunk", s.Container, _ => "The file has no fmt chunk, so the format of the audio is not known.");
            }
        }

        if (s.Data is null)
        {
            if (!s.IsNodeLimitReached)
            {
                s.Findings.Add(Severity.Warning, "wav.no-data-chunk", s.Container, _ => "The file has no data chunk, so it holds no audio.");
            }
        }
        else if (s.IsDataBeforeFormat && s.FormatChunks > 0)
        {
            s.Findings.Add(Severity.Warning, "wav.data-before-format", s.Data.Node, _ => "The data chunk comes before the fmt chunk, but the specification wants fmt first.");
        }

        if (s.Format is not { } format || s.Data is not { } data || format.Channels == 0 || format.SampleRate == 0)
        {
            return;
        }

        int coding = format.CodingTag;
        if (s.FactNode is null && !s.IsFactText && ((!FormatTags.IsPcm(coding) && !FormatTags.IsFloat(coding)) || s.WavlList is not null))
        {
            // RIFF 1.0, "FACT Chunk": required if the waveform data is in a wavl list and for all compressed audio formats.
            s.Findings.Add(Severity.Info, "wav.fact-missing", s.FormatChunkNode ?? s.Container, _ => "The data is in a wavl list or the format is neither PCM nor floating point, and the specification requires a fact chunk with the number of samples for such files; the file has none.");
        }

        long stored = data.Available + s.WavlExtraBytes;
        bool isLinear = FormatTags.IsLinear(coding);
        // A linear coding's sample frame is the channels times the container's sample width; a block alignment that states another (wav.block-align-mismatch) is not
        // taken, except one that states a wider slot for each channel, which is the frame as the file states it (the samples are not decoded then, see IsWideSlot).
        long blockAlign = isLinear && IsWideSlot(format) ? format.BlockAlign : isLinear && format.BytesPerSample > 0 ? (long)format.Channels * format.BytesPerSample : format.BlockAlign > 0 ? format.BlockAlign : (long)format.Channels * format.BytesPerSample;
        if (isLinear && blockAlign > 0 && stored % blockAlign != 0)
        {
            long partial = stored % blockAlign;
            s.Findings.Add(Severity.Warning, "wav.partial-sample-frame", data.Node, _ =>
                $"The data chunk's {Counts.Of(stored, "byte", "bytes")} are not a whole number of sample frames of {Counts.Of(blockAlign, "byte", "bytes")}; {Counts.Of(partial, "byte", "bytes")} {(partial == 1 ? "is" : "are")} left over.");
        }

        if (isLinear && s.WavlList is not null && format.BytesPerSample > 0)
        {
            long frame = (long)format.Channels * format.BytesPerSample;
            foreach (WavlPiece piece in s.WavlPieces)
            {
                if (piece.Chunk is { } pieceNode && piece.SilentFrames == 0 && piece.Length % frame != 0)
                {
                    long pieceBytes = piece.Length;
                    s.Findings.Add(Severity.Warning, "wav.partial-sample-frame", pieceNode, _ =>
                        $"This data chunk of the wavl list holds {Counts.Of(pieceBytes, "byte", "bytes")}, not a whole number of sample frames of {Counts.Of(frame, "byte", "bytes")}; the pieces of the list would be out of step, so the list is not decoded.");
                }
            }
        }

        long samples = isLinear && blockAlign > 0 ? (stored / blockAlign) + s.SilentSamples : s.FactNode is not null ? (long)Math.Min(s.FactSamples64, long.MaxValue) : 0;
        // A count of 0 in the fact chunk of ADPCM or GSM 6.10 is a placeholder some writers leave: it is no count, so the samples are what the blocks hold and nothing is trimmed.
        if (!isLinear && s.FactNode is not null && s.FactSamples64 == 0 && BlockRoute.CodingOf(s, format) is { Refusal: null } zeroCount && zeroCount.SamplesIn(data.Available) > 0)
        {
            samples = zeroCount.SamplesIn(data.Available);
            long counted = samples;
            s.Findings.Add(Severity.Warning, "wav.fact-samples-zero", s.FactNode, _ =>
                $"The fact chunk states 0 samples, but the blocks of the data chunk hold {Counts.Of(counted, "sample", "samples")}; they are counted, and nothing is trimmed.");
        }

        // Where the blocks' layout is known, the samples the blocks hold are the stream's where the fact chunk is missing or states more than they hold; a smaller count trims them.
        BlockCoding? layout = isLinear ? null : BlockRoute.CodingOf(s, format);
        bool isBlockCoded = layout is { Refusal: null };
        if (layout is { Refusal: null })
        {
            long blocksHold = layout.SamplesIn(data.Available);
            if (s.FactNode is null || (!data.IsSizeUnknown && s.FactSamples64 > (ulong)blocksHold))
            {
                samples = blocksHold;
            }
        }

        if (isLinear && s.FactNode is not null && s.FactSamples64 != (ulong)samples && !data.IsSizeUnknown)
        {
            ulong fact = s.FactSamples64;
            long counted = samples;
            s.Findings.Add(Severity.Warning, "wav.fact-samples-mismatch", s.FactNode, _ =>
                $"The fact chunk states {Counts.Number(fact)} samples, but the audio holds {Counts.Of(counted, "sample frame", "sample frames")}.");
        }

        // The blocks of ADPCM and GSM 6.10 hold at least the fact chunk's count (the last block's padding is the rest); a count past what they hold means the file lost blocks or the chunk lies.
        if (!isLinear && s.FactNode is not null && !data.IsSizeUnknown && BlockRoute.CodingOf(s, format) is { Refusal: null } held && s.FactSamples64 > (ulong)held.SamplesIn(data.Available))
        {
            ulong fact = s.FactSamples64;
            long coded = held.SamplesIn(data.Available);
            s.Findings.Add(Severity.Warning, "wav.fact-samples-mismatch", s.FactNode, _ =>
                $"The fact chunk states {Counts.Number(fact)} samples, but the blocks of the data chunk hold {Counts.Of(coded, "sample", "samples")}; the samples and the decoded stage are what the blocks hold.", "blocks");
        }

        if (s.Burst is { Type.Codec: null } unread)
        {
            Iec61937Route.AddUnanalyzed(s, format, data, unread);
            return;
        }

        // The stream parsers (MPEG audio, AC-3, DTS) take nothing from the fmt chunk: AC-3 would read the extra bytes of the WAVEFORMATEX as a dac3 or dec3 box. The Windows Media Audio
        // parsers, which read packets, are given the WAVEFORMATEX and its codec-specific data (WindowsMediaRoute).
        string? codec = s.Burst is not null ? s.CarriedCodec : format.CodecId ?? s.CarriedCodec;
        bool isCarried = s.Burst is null && format.CodecId is null && s.CarriedCodec is not null;
        int streamsBefore = context.Streams.Count;
        bool isRouted = false;
        if (codec is not null && data.Available > 0)
        {
            isRouted = s.Burst is { } chain
                ? Iec61937Route.ParseBursts(s, format, data, chain, codec)
                : FormatTags.IsWindowsMedia(format.CodingTag) ? WindowsMediaRoute.Run(s, format, data, codec)
                : context.ParseStream(codec, data.Node, context.Reader.Slice(data.Start, data.Available));
        }
        else if (codec is not null)
        {
            s.Findings.Add(Severity.Warning, "wav.no-audio", data.Node, _ => "The data chunk is empty, so there is no audio for the codec parser.");
        }

        if (isRouted && context.Streams.Count > streamsBefore)
        {
            if (s.Burst is not null)
            {
                Iec61937Route.Compare(s, format, data, context.Streams[streamsBefore]);
            }
            else if (isCarried)
            {
                int bits = format.Bits;
                long rate = format.SampleRate;
                s.Findings.Add(Severity.Info, "wav.dts-in-pcm", data.Node, _ =>
                    $"The samples of the {bits}-bit stereo PCM data at {Counts.Number(rate)} Hz hold a DTS stream, as on a DTS music CD; the fmt chunk describes the carrier, and the stream is read as DTS.");
            }
            else
            {
                CompareWithStream(s, format, context.Streams[streamsBefore]);
            }

            return;
        }

        if (!isLinear && codec is null)
        {
            if (format.CodingName is { } name && name is not ("unknown" or "extensible"))
            {
                // Microsoft ADPCM, IMA ADPCM and GSM 6.10 have no parser, but their blocks are walked and decoded (BlockRoute), so the stream is analyzed and the finding does not apply.
                if (BlockRoute.CodingOf(s, format) is not { Refusal: null })
                {
                    s.Findings.Add(Severity.Info, "wav.coding-not-analyzed", data.Node, _ => $"The coding is {name}, which the analyzer has no parser for; the audio is reported by the figures the file states.");
                }
            }
            else if (format.IsExtensible && format.SubFormat is null)
            {
                s.Findings.Add(Severity.Info, "wav.coding-unknown", s.FormatChunkNode ?? data.Node, _ => "The extensible format tag 0xFFFE has no sub-format, because its header is incomplete, so the coding is not known; the audio is reported by the figures the file states.");
            }
            else if (format.IsExtensible && format.SubFormat is { } guid)
            {
                s.Findings.Add(Severity.Info, "wav.coding-unknown", s.FormatChunkNode ?? data.Node, _ =>
                    $"The sub-format {guid} is not a format tag in Microsoft's base GUID, so the coding is not known; the audio is reported by the figures the file states.");
            }
            else
            {
                int tag = format.Tag;
                s.Findings.Add(Severity.Info, "wav.coding-unknown", s.FormatChunkNode ?? data.Node, _ => $"The format tag 0x{tag:X4} is not one the analyzer lists, so the audio is reported by the figures the file states.");
            }
        }

        AddStream(s, format, data, samples, stored, blockAlign, isBlockCoded);
    }

    // The codec parser whose stream the samples of a PCM file carry, or null: IEC 61937 bursts of AC-3, E-AC-3 or DTS in the 16-bit stereo samples
    // (S/PDIF passthrough, also under the format tags that stand for it), or a DTS stream written straight into them, as on a DTS music CD, where the format tag says PCM. A chain of bursts, or
    // for the codec parser a chain of consistent frames, at the start of the data, after any silence and the rest of a cut frame, decides.
    public static string? CarriedCodec(State s, WaveFormat format, Node parent, ByteReader data)
    {
        if (data.Length == 0 || s.IsBigEndian)
        {
            return null;
        }

        // IEC 61937 bursts in the samples of 16-bit stereo PCM or of the DTS tag (Microsoft's sub-format of DTS over IEC 61937 is that tag's), or in a
        // file whose format tag is one of those for S/PDIF data: a chain of bursts decides.
        if ((format.CodingTag is FormatTags.Pcm or FormatTags.DtsMicrosoft && format.Bits == 16 && format.Channels == 2) || FormatTags.IsIec61937Carrier(format.CodingTag))
        {
            if (Iec61937.Recognize(data) is { } chain)
            {
                s.Burst = chain;
                return chain.Type.Codec ?? Iec61937Route.Unanalyzed;
            }
        }

        if (format.CodingTag != FormatTags.Pcm || format.Bits != 16 || format.Channels != 2)
        {
            return null;
        }

        return s.Context.Recognizes("dts", parent, data) ? "dts" : null;
    }

    // What the container states against what the codec parser found in the audio: the channels and, where the stream has one rate, the rate.
    private static void CompareWithStream(State s, WaveFormat format, StreamInfo stream)
    {
        if (stream.Channels > 0 && format.Channels > 0 && stream.Channels != format.Channels && stream.CoreChannels != format.Channels && !format.IsExtensible)
        {
            int stated = format.Channels;
            int found = stream.Channels;
            s.Findings.Add(Severity.Warning, "wav.format-differs-from-stream", s.FormatChunkNode ?? s.Container, _ =>
                $"The fmt chunk states {Counts.Of(stated, "channel", "channels")}, but the {stream.Codec} stream has {Counts.Number(found)}.");
        }
        else if (stream.SampleRate > 0 && format.SampleRate > 0 && stream.SampleRate != format.SampleRate && stream.CoreSampleRate != format.SampleRate)
        {
            long stated = format.SampleRate;
            int found = stream.SampleRate;
            s.Findings.Add(Severity.Warning, "wav.format-differs-from-stream", s.FormatChunkNode ?? s.Container, _ =>
                $"The fmt chunk states a sample rate of {Counts.Number(stated)} Hz, but the {stream.Codec} stream has {Counts.Number(found)} Hz.");
        }
    }

    // The blocks whose headers state a field the format does not allow (BlockFigures.InvalidBlocks): the decoders take the last pair of coefficients and the last step.
    private static void ReportInvalidFields(State s, WaveFormat format, DataChunk data, BlockFigures figures)
    {
        if (figures.InvalidBlocks == 0)
        {
            return;
        }

        long first = figures.FirstInvalidOffset;
        int sets = format.Block?.Pairs.Count ?? 0;
        int blocks = (int)Math.Min(figures.InvalidBlocks, int.MaxValue);
        if (format.Tag == FormatTags.MicrosoftAdpcm)
        {
            s.Findings.Add(Severity.Warning, "wav.adpcm-predictor-invalid", data.Node, blocks, count =>
                $"{Counts.Of(count, "block", "blocks")} of Microsoft ADPCM name a predictor past the list of {Counts.Of(sets, "pair", "pairs")} of coefficients in the fmt chunk, the first at 0x{first:X}; the decoder takes the last pair.");
        }
        else
        {
            s.Findings.Add(Severity.Warning, "wav.ima-step-index-invalid", data.Node, blocks, count =>
                $"{Counts.Of(count, "block", "blocks")} of IMA ADPCM state a step index past 88, the last of the step table, the first at 0x{first:X}; the decoder takes 88.");
        }
    }

    private static void AddStream(State s, WaveFormat format, DataChunk data, long samples, long stored, long blockAlign, bool isBlockCoded)
    {
        ParseContext context = s.Context;
        int coding = format.CodingTag;
        int channels = format.Channels;
        long rate = format.SampleRate;
        IReadOnlyList<Speaker>? layout = StreamLayout(format);
        double duration = rate > 0 ? samples / (double)rate : 0;
        double? bitrate = duration > 0 ? stored * 8 / duration / 1000 : format.BytesPerSecond > 0 ? format.BytesPerSecond * 8 / 1000.0 : null;
        bool isLinear = FormatTags.IsLinear(coding);
        int? bits = isLinear && format.AudioBits > 0 ? format.AudioBits : null;
        Node node = data.Node;
        Node Cover(string name, NodeValue? value, string description, string? topic = null) =>
            new(name, node.Offset, node.Length, value) { Description = description, Topic = topic };

        var statistics = new Node("Statistics", node.Offset, node.Length) { Kind = NodeKind.Statistics, Description = Explain.Statistics };
        statistics.Add(Cover("Codec", CodecName(format), Explain.StatCodec, Topics.WaveFormat));
        if (isLinear)
        {
            statistics.Add(Cover("Sample Frames", NodeValue.Integer(samples, "sample frames", "sample frame"), Explain.StatSampleFrames, Topics.PcmSamples));
        }
        else if (s.FactNode is not null || isBlockCoded)
        {
            statistics.Add(Cover("Samples", NodeValue.Integer(samples, "samples"), Explain.StatSamples, Topics.WaveCompressed));
        }

        statistics.Add(Cover("Duration", NodeValue.Decimal(duration, 3, "s"), Explain.StatDuration));
        if (s.FactNode is not null && s.FactSamples64 <= long.MaxValue)
        {
            ContainerLength.AddSamples(statistics, (name, value, description) => Cover(name, value, description), (long)s.FactSamples64, rate, Explain.StatContainerSamples, Explain.StatContainerDuration);
        }

        statistics.Add(Cover("Sample Rate", NodeValue.Integer(rate, "Hz"), Explain.StatRate));
        statistics.Add(Cover("Channels", NodeValue.Integer(channels, "channels", "channel"), Explain.StatChannels, Topics.ChannelLayouts));
        if (layout is not null)
        {
            statistics.Add(Cover("Channel Layout", ChannelLayouts.Describe(layout), Explain.StatLayout, Topics.ChannelLayouts));
        }

        if (format.IsBFormat && WaveFormatRoutes.BFormatChannelNames(channels) is { } names)
        {
            statistics.Add(Cover("Channel Names", string.Join(", ", names), Explain.StatChannelNames, Topics.Extensible));
        }

        if (isLinear)
        {
            if (bits is not null)
            {
                statistics.Add(Cover("Bits per Sample", NodeValue.Integer(bits.Value, "bits", "bit"), Explain.StatBits, Topics.PcmSamples));
            }

            if (format.Bits != bits && format.Bits > 0)
            {
                statistics.Add(Cover("Container Bits per Sample", NodeValue.Integer(format.Bits, "bits", "bit"), Explain.StatContainerBits, Topics.Extensible));
            }

            statistics.Add(Cover("Sample Format", SampleFormat(coding, format.Bits), Explain.StatSampleFormat, Topics.PcmSamples));
            statistics.Add(Cover("Byte Order", s.IsBigEndian ? "big-endian" : "little-endian", Explain.StatByteOrder, Topics.PcmSamples));
        }

        if (bitrate is not null)
        {
            statistics.Add(Cover("Average Bitrate", NodeValue.Decimal(bitrate.Value, 1, "kbps"), Explain.StatBitrate));
        }

        // The syntax of Microsoft ADPCM's and GSM 6.10's blocks that the decoders read (Core.Abstractions' BlockFigures).
        BlockFigures? figures = BlockRoute.CodingOf(s, format) is { } blocks ? BlockFigures.For(blocks, Topics.Adpcm, Topics.Gsm610) : null;
        if (BlockRoute.CodingOf(s, format) is { Refusal: null } trimmedCoding && BlockRoute.FactTrim(s, trimmedCoding) is not null)
        {
            statistics.Add(Cover("Coded Samples", NodeValue.Integer(trimmedCoding.SamplesIn(data.Available), "samples", "sample"), Explain.StatCodedSamples, Topics.WaveCompressed));
        }

        if (figures is not null)
        {
            figures.Walk(s.Reader.Slice(data.Start, data.Available), data.Start, data.Available);
            figures.AddTo(statistics, Cover);
            ReportInvalidFields(s, format, data, figures);
        }

        node.Add(statistics);

        Node? writer = WriterDetection.Detect(context.EncoderClaims, (name, value, description) => Cover(name, value, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => s.Findings.Add(Severity.Info, "wav.writer-claim-differs", claim.Source, _ => WriterDetection.Disagreement(claim, text, name)));
        if (writer is not null)
        {
            node.Add(writer);
        }

        Node? processor = ProcessorDetection.Detect(context.EncoderClaims, (name, value, description) => Cover(name, value, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => s.Findings.Add(Severity.Info, "wav.processor-claim-differs", claim.Source, _ => ProcessorDetection.Disagreement(claim, text, name)));
        if (processor is not null)
        {
            node.Add(processor);
        }

        StreamVerification? verification = PcmRoute.Run(s, format, data) ?? BlockRoute.Run(s, format, data);
        node.Kind = NodeKind.Stream;
        context.AddStream(new StreamInfo
        {
            Nodes = [node],
            Verification = verification,
            CategorySeries = figures?.Build() ?? [],
            Series = figures?.BuildPitch() is { } pitch ? [pitch] : [],
            Codec = CodecName(format),
            SampleRate = (int)Math.Min(rate, int.MaxValue),
            Channels = channels,
            ChannelMode = channels switch { 1 => "Mono", 2 => "Stereo", > 2 => "Multichannel", _ => null },
            ChannelLayout = layout,
            BitsPerSample = bits,
            Samples = samples,
            Duration = duration,
            AverageBitrate = bitrate,
            Writer = ClaimRoles.Resolved(writer).Name,
            WriterConfidence = ClaimRoles.Resolved(writer).Confidence,
            Processor = ClaimRoles.Resolved(processor).Name,
            ProcessorConfidence = ClaimRoles.Resolved(processor).Confidence,
        });
    }

    // The name the stream reports for a coding no codec parser read: the coding's, or "Other" for one that has none.
    private static string CodecName(WaveFormat format) => format.CodingName is { } name && name is not ("unknown" or "extensible") ? name : CodecNames.Other;

    private static string SampleFormat(int coding, int bits) => coding switch
    {
        FormatTags.IeeeFloat => "IEEE 754 floating point",
        FormatTags.ALaw or FormatTags.MuLaw => "companded",
        _ => bits <= 8 ? "unsigned integer" : "signed integer",
    };

    // The speakers of a stream's channels: the assignment of the channel mask (a mask that names fewer speakers than there are channels leaves the
    // rest without a position, one that names more has its extra bits ignored), else, for the plain WAVEFORMATEX, front left and right for two
    // channels and the front center for one (ksmedia.h, KSAUDIO_SPEAKER_MONO).
    // B-format channels are signals, not speaker feeds (the AMB specification sets the mask to zero), so they are discrete.
    public static IReadOnlyList<Speaker>? StreamLayout(WaveFormat format) => format.IsBFormat && format.Channels is >= 1 and <= 64 ? ChannelLayouts.Discrete(format.Channels) : WaveFormatRoutes.StreamLayout(format.Channels, format.IsExtensible, format.ChannelMask);
}
