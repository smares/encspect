using Encspect.Core;

namespace Encspect.Formats.Wma;

// Windows Media Audio Lossless (the format tag 0x0163): the packets of the stream, the frames in them and the layout of each frame down to the
// residuals of its subframes (docs/design/wma-lossless-format.md). Nothing is reconstructed: the filters that turn residuals into samples are
// not run, and the samples are counted from the frames.
public sealed class WmaLosslessParser : ICodecParser
{
    public const string CodecId = "wma-lossless";

    private const string Name = "Windows Media Audio Lossless";

    public string Id => CodecId;

    // The frames kept as records, past which they are only counted; tests lower it.
    internal int FrameLimit { get; init; } = WmaPacketReader.MaxFrames;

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

        if (data.Length >= LosslessParameters.DataSize)
        {
            CodecData.Add(configuration.Parent, configuration.Data, Topics.WmaLossless, isLossless: true);
        }
        else
        {
            findings.AddNow(Severity.Warning, "wma.codec-data-size",
                $"The codec-specific data of {Name} is {Counts.Bytes(data.Length)}; FFmpeg's decoder needs 18 and refuses fewer.", configuration.Parent);
        }

        if (configuration.AreSamplesEncrypted)
        {
            WmaStreams.AddEncrypted(context, Name, format, configuration, Topics.WmaLossless, LosslessExplain.EncryptedStream);
            findings.Flush(context);
            return;
        }

        LosslessParameters p = LosslessParameters.Create(format, data);
        if (p.Unsupported is { } reason)
        {
            WmaStreams.AddNotAnalyzed(context, Name, format, Topics.WmaLossless, LosslessExplain.NotAnalyzedStream);
            if (data.Length >= LosslessParameters.DataSize)
            {
                // Data that is too short has its finding already.
                findings.AddNow(Severity.Warning, "wma.format-unsupported", $"The stream is not analyzed: {reason}.", configuration.Parent);
            }

            findings.Flush(context);
            return;
        }

        if (p.ChannelMask != 0 && p.Channels != p.FormatChannels)
        {
            findings.AddNow(Severity.Info, "wma.lossless-channel-count",
                $"The channel mask names {Counts.Of(p.Channels, "channel", "channels")} and the WAVEFORMATEX {Counts.Number(p.FormatChannels)}; the stream is read with the mask's count.", configuration.Parent);
        }

        Node parent = context.Parent;
        var stream = parent.Add(new Node(Name, parent.Offset, parent.Length)
        {
            Kind = NodeKind.Stream,
            Description = LosslessExplain.Stream,
            Topic = Topics.WmaLossless,
        });

        WmaEncoder.Detected detected = WmaEncoder.Apply(context, stream, findings);
        var sizes = new CategorySeriesBuilder("Subframe Sizes", ProReport.SizeCategories(p.FrameLength, p.MinSubframe), "subframe", isOrdered: true, concept: GraphConcept.BlockSwitching);
        var tally = new LosslessTally { FrameSizes = [] };
        long seekableSeen = 0;
        long midSideSeen = 0;
        int? FrameStereo()
        {
            long seekable = tally.Seekable - seekableSeen;
            long midSide = tally.MidSide - midSideSeen;
            seekableSeen = tally.Seekable;
            midSideSeen = tally.MidSide;
            return seekable == 0 ? null : midSide > 0 ? 1 : 0;
        }

        var figures = new LosslessFigures();
        var feed = new LosslessDecodeFeed(context, stream, p);
        var reader = new WmaPacketReader(p, new LosslessFrameReader(p, tally) { Writer = feed.Writer }, true, p.Channels, fault => LosslessExplain.Reason((LosslessFault)fault), context, findings, probe: new LosslessFrameReader(p, new LosslessTally()))
        {
            FrameLimit = FrameLimit,
            Feed = feed,
            Stereo = p.Channels == 2 ? new UnitCategoryTally("Stereo Coding", LosslessReport.StereoCodings, "frame", GraphConcept.StereoCoding) : null,
            FrameStereo = p.Channels == 2 ? FrameStereo : null,
            LostRead = () =>
            {
                tally.FrameSizes!.Clear();
                tally.FrameResiduals = 0;
                tally.FrameEscapes = 0;
            },
            FrameFigures = (index, isValid) =>
            {
                if (isValid)
                {
                    figures.Add(index, tally.FrameResiduals, tally.FrameEscapes);
                }
            },
            FrameRead = isRecorded =>
            {
                if (isRecorded)
                {
                    ProReport.AddSizes(p.FrameLength, p.MinSubframe, sizes, tally.FrameSizes!);
                }

                tally.FrameSizes!.Clear();
                tally.FrameResiduals = 0;
                tally.FrameEscapes = 0;
            },
        };
        var fit = new CodingFit();
        reader.Run(fit.Count(packets));
        StreamVerification verification = feed.Finish();

        var nodes = new LosslessNodes(reader.Data, p);
        var packetNodes = new PacketNodes(reader.Data, p, true);
        long frameCount = reader.FramesRead;
        double duration = reader.Samples / (double)p.SampleRate;
        if (frameCount > 0 || reader.LostSamples > 0)
        {
            stream.Add(LosslessReport.Statistics(p, reader, tally, parent, duration, configuration));
        }

        Node packetsNode = stream.Add(packetNodes.PacketList(parent.Offset, parent.Length));
        Node framesNode = stream.Add(packetNodes.FrameList(parent.Offset, parent.Length, nodes.Frame, Topics.WmaLossless));
        stream.Value = NodeValue.Text(Counts.Of(reader.ValidFrames, "frame", "frames"));
        reader.PacketNode = i => packetsNode.Children[i];
        reader.FrameNode = i => framesNode.Children[i];
        reader.FramesListNode = () => framesNode;

        if (reader.SkippedFrames > 0)
        {
            findings.AddNow(Severity.Info, "wma.records-limit",
                $"The stream has more than {Counts.Number(FrameLimit)} frames; the {Counts.Number(reader.SkippedFrames)} after them are counted in the figures but not listed, and the series cover the first {Counts.Number(FrameLimit)}.", parent);
        }

        if (reader.Skipped > 0)
        {
            findings.AddNow(Severity.Info, "wma.records-limit",
                $"The stream has more than {Counts.Number(WmaPacketReader.MaxPackets)} media objects; the {Counts.Number(reader.Skipped)} after them are not read, so the statistics and the series cover the first {Counts.Number(WmaPacketReader.MaxPackets)}.", parent);
        }

        List<Series> series = frameCount > 0 ? LosslessReport.Series(p, reader, stream) : [];
        if (frameCount > 0 && stream.Children.FirstOrDefault(c => c.Kind == NodeKind.Statistics) is { } statistics)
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
            ChannelMode = WmaStreams.ModeOf(p.Channels, reader.Stereo?.CountOf(1) > 0),
            BitsPerSample = p.SampleSize,
            ChannelLayout = WmaStreams.Layout(p.ChannelMask, p.Channels),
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
            CategorySeries = LosslessReport.Categories(reader, series, stream, sizes),
            Verification = verification,
        });

        findings.Flush(context);
    }
}
