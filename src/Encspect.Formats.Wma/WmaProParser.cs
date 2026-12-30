using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// Windows Media Audio Professional (the format tag 0x0162): the packets of the stream, the frames in them and the layout of each frame down to
// the coefficient codes (docs/design/wma-pro-format.md). Nothing is decoded.
public sealed class WmaProParser : ICodecParser
{
    public const string CodecId = "wma-pro";

    private const string Name = "Windows Media Audio Professional";

    // The most media objects read; tests lower it.
    internal int PacketLimit { get; init; } = WmaPacketReader.MaxPackets;

    public string Id => CodecId;

    public void Parse(CodecContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Packets is not { } packets)
        {
            context.AddFinding(Severity.Info, "wma.payload-not-analyzed", "Windows Media Audio handed over as one payload is not analyzed; only the media objects of a container are.", context.Parent);
            return;
        }

        if (context.Configuration?.Format is not { } format)
        {
            context.AddFinding(Severity.Info, "wma.no-format", "The container states no WAVEFORMATEX for the stream, so its Windows Media Audio is not analyzed.", context.Parent);
            return;
        }

        CodecConfiguration configuration = context.Configuration!;
        var findings = new FindingCollector();
        ReadOnlySpan<byte> data = configuration.Data.Span;
        if (data.Length == VoiceParameters.ExtraDataSize)
        {
            findings.AddNow(Severity.Warning, "wma.codec-data-size",
                $"The codec-specific data of {Name} is {Counts.Bytes(data.Length)}." + StdText.VoiceData, configuration.Parent);
        }

        if (data.Length >= ProParameters.DataSize)
        {
            CodecData.Add(configuration.Parent, configuration.Data, Topics.WmaPro, isLossless: false);
        }
        else
        {
            findings.AddNow(Severity.Warning, "wma.codec-data-size",
                $"The codec-specific data of {Name} is {Counts.Bytes(data.Length)}; FFmpeg's decoder needs 18 and refuses fewer.", configuration.Parent);
        }

        if (configuration.AreSamplesEncrypted)
        {
            WmaStreams.AddEncrypted(context, Name, format, configuration, Topics.WmaPro, ProExplain.EncryptedStream);
            findings.Flush(context);
            return;
        }

        ProParameters p = ProParameters.Create(format, data);
        if (p.Unsupported is { } reason)
        {
            WmaStreams.AddNotAnalyzed(context, Name, format, Topics.WmaPro, ProExplain.NotAnalyzedStream);
            findings.AddNow(Severity.Warning, "wma.format-unsupported", $"The stream is not analyzed: {reason}.", configuration.Parent);
            findings.Flush(context);
            return;
        }

        Node parent = context.Parent;
        var stream = parent.Add(new Node(Name, parent.Offset, parent.Length)
        {
            Kind = NodeKind.Stream,
            Description = ProExplain.Stream,
            Topic = Topics.WmaPro,
        });

        WmaEncoder.Detected detected = WmaEncoder.Apply(context, stream, findings);
        var sizes = new CategorySeriesBuilder("Subframe Sizes", ProReport.SizeCategories(p.FrameLength, p.MinSubframe), "subframe", isOrdered: true, concept: GraphConcept.BlockSwitching);
        var reuse = new CategorySeriesBuilder("Channel Subframes Reusing Scale Factors", ProReport.ReuseCategories, "channel subframe");
        var layers = p.HasUpperBandLayer || p.IsLowRate ? new CategorySeriesBuilder("Subframes with an Upper Band Layer", ProReport.LayerCategories, "subframe", concept: GraphConcept.CodedBandwidth) : null;
        var lossless = new CategorySeriesBuilder("Lossless Subframes", ProReport.LosslessCategories, "subframe");
        var stereoParameters = p.IsLowRate ? new CategorySeriesBuilder("Parametric Stereo", ProReport.ParametricStereoCategories, "frame") : null;
        var tally = new ProTally { FrameSizes = [], FrameLayer = layers is null ? null : [], FrameLossless = [], FrameStereo = p.IsLowRate ? [] : null };
        long pairsSeen = 0;
        long midSideSeen = 0;
        int? FrameStereo()
        {
            long pairs = tally.PairGroups - pairsSeen;
            long midSide = tally.MidSidePairs - midSideSeen;
            pairsSeen = tally.PairGroups;
            midSideSeen = tally.MidSidePairs;
            return pairs == 0 ? null : midSide > 0 ? 1 : 0;
        }

        var figures = new ProFigures(p);
        var feed = new ProDecodeFeed(context, stream, p);
        var reader = new WmaPacketReader(p, new ProFrameReader(p, tally) { Writer = feed.Writer }, false, p.Channels, fault => ProExplain.Reason((ProFault)fault), context, findings, PacketLimit, new ProFrameReader(p, new ProTally()))
        {
            Feed = feed,
            Stereo = p.Channels == 2 ? new UnitCategoryTally("Stereo Coding", ProReport.StereoCodings, "frame", GraphConcept.StereoCoding) : null,
            FrameStereo = p.Channels == 2 ? FrameStereo : null,
            FrameFigures = (index, isValid) =>
            {
                if (isValid)
                {
                    figures.Add(index, tally.FrameStep, tally.FrameNonZero, tally.FrameEscapes, tally.FrameHertz);
                }
            },
            FrameRead = isRecorded =>
            {
                if (isRecorded)
                {
                    tally.CompleteFrame();
                    ProReport.AddSizes(p.FrameLength, p.MinSubframe, sizes, tally.FrameSizes!);
                    reuse.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tally.FrameReuse));
                    layers?.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tally.FrameLayer!));
                    lossless.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tally.FrameLossless!));
                    stereoParameters?.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tally.FrameStereo!));
                }

                tally.FrameSizes!.Clear();
                tally.ResetFrame();
            },
        };
        var fit = new CodingFit();
        reader.Run(fit.Count(packets));
        if (reader.UnfinishedFrames > 0)
        {
            feed.Lost(reader.UnfinishedFrames, isUnfinished: true);
        }

        StreamVerification verification = feed.Finish(reader.IsDecoderRule, configuration.IsAudioMissingAtEnd);
        reader.SetDecodedOutput(feed.OutputPositions(), feed.RecoveredSamples);

        var nodes = new ProNodes(reader.Data, p);
        var packetNodes = new PacketNodes(reader.Data, p, false);
        long frameCount = reader.Data.Frames.Count;
        double duration = reader.Samples / (double)p.SampleRate;
        Node? statistics = frameCount > 0 || reader.LostSamples > 0 ? ProReport.Statistics(p, reader, tally, parent, duration, configuration, figures) : null;
        if (statistics is not null)
        {
            stream.Add(statistics);
        }

        Node packetsNode = stream.Add(packetNodes.PacketList(parent.Offset, parent.Length));
        Node framesNode = stream.Add(packetNodes.FrameList(parent.Offset, parent.Length, nodes.Frame, Topics.WmaPro));
        stream.Value = NodeValue.Text(Counts.Of(reader.ValidFrames, "frame", "frames"));
        reader.PacketNode = i => packetsNode.Children[i];
        reader.FrameNode = i => framesNode.Children[i];

        if (reader.Skipped > 0)
        {
            findings.AddNow(Severity.Info, "wma.records-limit",
                $"The stream has more than {Counts.Number(PacketLimit)} media objects; the {Counts.Number(reader.Skipped)} after them are not read, so the statistics and the series cover the first {Counts.Number(PacketLimit)}.", parent);
        }

        if (reader.UnfinishedBits > 0 && reader.ValidFrames > 0)
        {
            int left = reader.UnfinishedBits;
            findings.AddNow(Severity.Info, "wma.frame-unfinished",
                $"The last packet ends with {Counts.Bits(left)} after a frame whose trailer bit says another frame follows, and no packet follows to finish one; a decoder drops them.", framesNode);
        }

        if (tally.BitsAfterUpper > 0)
        {
            findings.AddNow(Severity.Info, "wma.extended-bits-after-upper",
                $"{Counts.Of(tally.BitsAfterUpper, "frame of the 32 kbit/s mode holds", "frames of the 32 kbit/s mode hold")} bits that are not 0 after the upper band, the last part of the extended header. Microsoft's decoder ignores them, and so does Encspect; no encode seen has them, so the header may be damaged.",
                framesNode);
        }

        IReadOnlyList<Speaker>? layout = WmaStreams.Layout(p.ChannelMask, p.Channels);
        List<Series> series = frameCount > 0 ? ProReport.Series(p, reader, stream) : [];
        if (statistics is not null && frameCount > 0)
        {
            figures.AddTo(series, reader.BitrateX, statistics, context.CancellationToken);
        }

        fit.Check(findings, parent, configuration, p.SampleRate, reader.Samples + reader.LostSamples, reader.Skipped > 0 || reader.SkippedFrames > 0);
        context.AddStream(new StreamInfo
        {
            Nodes = [stream],
            Codec = Name,
            SampleRate = p.SampleRate,
            Channels = p.Channels,
            // Parametric stereo, as for AAC, wherever a frame of the low bitrate modes codes the second channel as parameters; else "Stereo Coding".
            ChannelMode = WmaStreams.ModeOf(p.Channels, reader.Stereo?.CountOf(1) > 0, tally.ParametricStereoFrames > 0),
            ChannelLayout = layout,
            Samples = reader.Samples,
            LostSamples = reader.LostSamples,
            CodedSamples = reader.CodedSamples,
            Duration = duration,
            AverageBitrate = duration > 0 ? p.BlockAlignment * 8.0 * reader.FullPackets / duration / 1000 : null,
            IsVbr = reader.Distribution.IsVariable(configuration.IsVbr),
            Encoder = detected.Encoder,
            EncoderConfidence = detected.EncoderConfidence,
            Writer = detected.Writer,
            WriterConfidence = detected.WriterConfidence,
            Series = series,
            CategorySeries = ProReport.Categories(reader, series, stream, sizes, reuse, layers, lossless, stereoParameters),
            Verification = verification,
        });

        findings.Flush(context);
    }
}

// The streams that are described from the container and not read: an encrypted one, and one whose codec data fails a check.
internal static class WmaStreams
{
    public static void AddEncrypted(CodecContext context, string codec, AudioFormat format, CodecConfiguration configuration, string topic, string description)
    {
        Node parent = context.Parent;
        var node = parent.Add(new Node(codec, parent.Offset, parent.Length, NodeValue.Text("frames not read: encrypted"))
        {
            Kind = NodeKind.Stream,
            Description = description,
            Topic = topic,
        });
        double duration = configuration.Duration ?? 0;
        context.AddStream(new StreamInfo
        {
            Nodes = [node],
            Codec = codec,
            SampleRate = format.SampleRate,
            Channels = format.Channels,
            ChannelMode = ModeOf(format.Channels),
            ChannelLayout = format.Channels == 1 ? ChannelLayouts.Mono : format.Channels == 2 ? ChannelLayouts.Stereo : null,
            Samples = configuration.DurationSamples ?? 0,
            Duration = duration,
            AverageBitrate = format.BytesPerSecond > 0 ? format.BytesPerSecond * 8.0 / 1000 : null,
        });
    }

    public static void AddNotAnalyzed(CodecContext context, string codec, AudioFormat format, string topic, string description)
    {
        Node parent = context.Parent;
        var node = parent.Add(new Node(codec, parent.Offset, parent.Length, NodeValue.Text("not analyzed"))
        {
            Kind = NodeKind.Stream,
            Description = description,
            Topic = topic,
        });
        context.AddStream(new StreamInfo
        {
            Nodes = [node],
            Codec = codec,
            SampleRate = format.SampleRate,
            Channels = format.Channels,
            ChannelMode = ModeOf(format.Channels),
            ChannelLayout = format.Channels == 1 ? ChannelLayouts.Mono : format.Channels == 2 ? ChannelLayouts.Stereo : null,
        });
    }

    // isJoint says that a stream of two channels codes them together somewhere.
    internal static string? ModeOf(int channels, bool isJoint = false, bool isParametric = false) =>
        channels switch { 1 => "Mono", 2 => isParametric ? "Parametric stereo" : isJoint ? "Joint stereo" : "Stereo", > 2 => "Multichannel", _ => null };

    // The speakers of the channel mask in the order of its bits, where its set bits number the channels and no bit lies above 17; else mono
    // or stereo by the count, else none.
    public static IReadOnlyList<Speaker>? Layout(uint mask, int channels)
    {
        if (mask != 0 && BitOperations.PopCount(mask) == channels && (mask >> 18) == 0)
        {
            return [.. Enumerable.Range(0, 18).Where(bit => (mask & (1u << bit)) != 0).Select(bit => (Speaker)(bit + 1))];
        }

        return channels == 1 ? ChannelLayouts.Mono : channels == 2 ? ChannelLayouts.Stereo : null;
    }
}

// The 18 bytes of codec-specific data of Professional and Lossless: the sample size, the channel mask and the decode flags, shown as nodes.
internal static class CodecData
{
    public static void Add(Node holder, MappedBytes data, string topic, bool isLossless)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        long offset = data.FileStart;
        if (isLossless)
        {
            // Lossless uses the low byte of the field as its sample size; the high byte is not read.
            holder.Add("Bits per Sample Low Byte", offset, 1, NodeValue.Integer(bytes[0], "bits"), LosslessExplain.SampleSize, topic);
            holder.Add("Bits per Sample High Byte", offset + 1, 1, NodeValue.Hex(bytes[1], 2), LosslessExplain.SampleSizeHighByte);
        }
        else
        {
            holder.Add("Bits per Sample", offset, 2, NodeValue.Integer(BinaryPrimitives.ReadUInt16LittleEndian(bytes), "bits"), ProExplain.SampleSize, topic);
        }

        holder.Add("Channel Mask", offset + 2, 4, NodeValue.Hex(BinaryPrimitives.ReadUInt32LittleEndian(bytes[2..]), 8), ProExplain.ChannelMask, Topics.ChannelLayouts);
        holder.Add("Unknown 1", offset + 6, 8, NodeValue.Hex(BinaryPrimitives.ReadUInt64LittleEndian(bytes[6..]), 16), ProExplain.Unknown);
        int value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
        Node flags = holder.Add("Decode Flags", offset + 14, 2, NodeValue.Hex((uint)value, 4), ProExplain.DecodeFlags, topic);
        holder.Add("Unknown 2", offset + 16, 2, NodeValue.Hex(BinaryPrimitives.ReadUInt16LittleEndian(bytes[16..]), 4), ProExplain.Unknown);
        if (bytes.Length > ProParameters.DataSize)
        {
            holder.Add("Extra Data", offset + ProParameters.DataSize, bytes.Length - ProParameters.DataSize, NodeValue.Integer(bytes.Length - ProParameters.DataSize, "bytes", "byte"), ProExplain.ExtraData);
        }

        long at = flags.Offset;
        Bit(flags, at, 0, 1, NodeValue.Integer(value & 1), "Unread Flag", ProExplain.UnreadFlag, topic);
        Bit(flags, at, 1, 2, NodeValue.Integer((value >> 1) & 3), "Frame Length Adjustment", ProExplain.FrameLengthAdjustment, topic);
        Bit(flags, at, 3, 3, NodeValue.Integer((value >> 3) & 7), "Subframe Count Code", ProExplain.SubframeCountCode, topic);
        Bit(flags, at, 6, 1, NodeValue.Boolean((value & 0x40) != 0), "HasLengthPrefix", ProExplain.HasLengthPrefix, topic);
        Bit(flags, at, 7, 1, NodeValue.Boolean((value & 0x80) != 0), "UsesDynamicRangeCompression", ProExplain.UsesDynamicRange, topic);
        if (isLossless)
        {
            Bit(flags, at, 8, 1, NodeValue.Boolean((value & 0x100) != 0), "HasLpcFlags", LosslessExplain.HasLpcFlags, topic);
            Bit(flags, at, 9, 7, NodeValue.Hex((uint)(value >> 9), 2), "Other Flags", ProExplain.OtherFlags, topic);
        }
        else
        {
            Bit(flags, at, 8, 8, NodeValue.Hex((uint)(value >> 8), 2), "Other Flags", ProExplain.OtherFlags, topic);
        }
    }

    private static void Bit(Node flags, long offset, int first, int width, NodeValue value, string name, string description, string topic) =>
        flags.Add(Node.FromBits(name, offset, first, first + width, value, description: description, topic: topic, order: BitOrder.LeastSignificantFirst));
}
