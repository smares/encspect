using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MonkeysAudio;

// The checks over the whole stream, the statistics, the encoder, the verification and the stream info.
internal static class Summary
{
    private static readonly Speaker[][] Layouts = [[Speaker.FrontCenter], [Speaker.FrontLeft, Speaker.FrontRight]];

    // The speakers of one or two channels; the format states no positions for more.
    public static IReadOnlyList<Speaker>? Layout(int channels) => channels is 1 or 2 ? Layouts[channels - 1] : null;

    // The speakers the channel mask of the stored WAV header assigns, for any number of channels; without a mask, the layout of one or two channels.
    public static IReadOnlyList<Speaker>? Layout(int channels, uint? mask) =>
        mask is { } value and not 0 && channels is >= 1 and <= ApeHeader.MaximumChannels ? ChannelLayouts.FromWaveMask(value, channels) : Layout(channels);

    public static void Finish(State s)
    {
        ApeHeader h = s.Header;
        Node stream = s.Stream;
        Node? encoder = Encoder(s, h);
        if (encoder is not null)
        {
            s.AddLeading(encoder);
        }

        Node? writer = Writer(s, stream.Offset, stream.End);
        if (writer is not null)
        {
            s.AddLeading(writer);
        }

        Node? processor = ProcessorDetection.Detect(s.Context.EncoderClaims, (name, value, description) => new Node(name, stream.Offset, stream.End - stream.Offset, value) { Description = description, Topic = ClaimRoles.TopicOf(name) });
        if (processor is not null)
        {
            s.AddLeading(processor);
        }

        ClaimRoles.CompleteVersion(encoder, s.Context.EncoderClaims);
        StreamVerification verification = Verify(s, h);
        StreamInfo? info = Statistics(s, h, encoder, writer, processor, verification);
        if (info is not null)
        {
            s.Context.AddStream(info);
        }

        s.Findings.Flush(s.Context);
    }

    private static StreamVerification Verify(State s, ApeHeader h)
    {
        bool framesComplete = h.TotalFrames > 0 && s.Frames == h.TotalFrames && s.MisplacedFrames == 0 && s.CutFrames == 0 && s.ShortFrames == 0 && s.UnreadableFrames == 0 && !s.HasGap;
        bool md5Computed = s.ComputedMd5 is not null;
        bool md5Matches = md5Computed && h.Md5.Span.SequenceEqual(s.ComputedMd5);
        IDecodeSession session = s.Session ?? s.Context.StartDecoding(MonkeysAudioCodec.Id, new DecodeSetup { Stream = s.Stream, Channels = 1, BitsPerSample = 16 });
        List<ChecksumTally> tallies = [];
        if (h.HasDescriptor)
        {
            tallies.Add(new ChecksumTally
            {
                Name = ChecksumNames.DescriptorMd5,
                Covers = ChecksumCoverage.CodedData,
                CoversAllAudio = md5Computed && framesComplete,
                Stored = 1,
                Checked = md5Computed ? 1 : 0,
                Failed = md5Computed && !md5Matches ? 1 : 0,
            });
        }

        tallies.Add(new ChecksumTally
        {
            Name = h.HasStoredCrc ? ChecksumNames.FrameCrc : ChecksumNames.FrameChecksum,
            Covers = ChecksumCoverage.DecodedAudio,
            CoversAllAudio = framesComplete && (!h.HasStoredCrc || s.StoredCrcs == s.Frames) && h.ReadsChecksum,
            Stored = h.HasStoredCrc ? s.StoredCrcs : h.ReadsChecksum ? s.Frames : 0,
        });
        return session.Finish(tallies);
    }

    private static Node? Encoder(State s, ApeHeader h)
    {
        Node Cover(string name, NodeValue? value, string description, string? topic = null) => new(name, s.Junk, s.Header.HasDescriptor ? ApeHeader.DescriptorLength : h.OldHeaderBytes, value) { Description = description, Topic = topic };
        if (!s.HasHeader)
        {
            return null;
        }

        bool hasProgram = h.ProgramVersion != 0;
        string name = hasProgram ? $"Monkey's Audio {ApeHeader.VersionText(h.ProgramVersion)}" : $"Monkey's Audio (file version {ApeHeader.VersionText(h.FileVersion)})";
        Node encoder = Cover("Encoder", name, Explain.Encoder, ClaimRoles.EncoderTopic);
        encoder.Add(Cover("Confidence", hasProgram ? "High" : "Medium", hasProgram ? Explain.ConfidenceHigh : Explain.ConfidenceMedium));
        encoder.Add(Cover("Evidence", hasProgram
            ? $"The descriptor's program version field states {ApeHeader.VersionText(h.ProgramVersion)}, the version of the program that wrote the file"
            : $"The file is in the format of Monkey's Audio {ApeHeader.VersionText(h.FileVersion)}; the file does not state which program wrote it", Explain.Evidence));
        return encoder;
    }

    private static Node? Writer(State s, long start, long end) =>
        WriterDetection.Detect(s.Context.EncoderClaims, (name, value, description) => new Node(name, start, end - start, value) { Description = description, Topic = ClaimRoles.TopicOf(name) },
            (claim, text, name) => s.Findings.Add(Severity.Info, "monkeys-audio.writer-claim-differs", claim.Source, _ => WriterDetection.Disagreement(claim, text, name)));

    private static StreamInfo? Statistics(State s, ApeHeader h, Node? encoder, Node? writer, Node? processor, StreamVerification verification)
    {
        Node stream = s.Stream;
        Node Cover(string name, NodeValue? value, string description, string? topic = null) => new(name, stream.Offset, stream.Length, value) { Description = description, Topic = topic };
        var statistics = new Node("Statistics", stream.Offset, stream.Length) { Kind = NodeKind.Statistics, Description = Explain.Statistics };
        long samples = h.TotalFrames == 0 ? 0 : s.Samples;
        int rate = (int)Math.Min(h.SampleRate, int.MaxValue);
        double duration = rate > 0 ? samples / (double)rate : 0;
        IReadOnlyList<Speaker>? layout = Layout(h.Channels, s.Wav?.Mask);
        statistics.Add(Cover("Frames", NodeValue.Integer(s.WholeFrames, "frames", "frame"), Explain.StatFrames, Topics.Frames));
        statistics.Add(Cover("Samples", NodeValue.Integer(samples, "samples", "sample"), Explain.StatSamples));
        if (s.LostSamples > 0 && h.TotalFrames > 0)
        {
            statistics.Add(Cover("Lost Samples", NodeValue.Integer(s.LostSamples, "samples", "sample"), StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic));
        }

        statistics.Add(Cover("Duration", NodeValue.Decimal(duration, 3, "s"), Explain.StatDuration));
        if (rate > 0)
        {
            statistics.Add(Cover("Sample Rate", NodeValue.Integer(rate, "Hz"), Explain.StatRate));
        }

        if (h.Channels > 0)
        {
            statistics.Add(Cover("Channels", NodeValue.Integer(h.Channels, "channels", "channel"), Explain.StatChannels, Topics.MidSideStereo));
            if (layout is not null)
            {
                statistics.Add(Cover("Channel Layout", ChannelLayouts.Describe(layout), Explain.StatLayout, Topics.Channels));
            }
        }

        // The header counts whole bytes. A file made from a WAVE file of, say, 20 bits in 24 says so only in the WAV header it stores.
        int audioBits = s.Wav is { ValidBits: int valid and > 0 } wav && wav.BitsPerSample == h.BitsPerSample && valid < h.BitsPerSample ? valid : h.BitsPerSample;
        if (h.BitsPerSample > 0)
        {
            statistics.Add(Cover("Bits Per Sample", NodeValue.Integer(audioBits, "bits"), Explain.StatBits));
            if (audioBits != h.BitsPerSample)
            {
                statistics.Add(Cover("Container Bits Per Sample", NodeValue.Integer(h.BitsPerSample, "bits"), Explain.StatContainerBits));
            }
        }

        statistics.Add(Cover("Compression Level", $"{ApeHeader.LevelName(h.CompressionLevel)} ({h.CompressionLevel})", Explain.StatLevel, Topics.Prediction));
        Node? silentNode = null;
        if (s.SilentFrames > 0)
        {
            statistics.Add(silentNode = Cover("Silent Frames", NodeValue.Integer(s.SilentFrames, "frames", "frame"), Explain.StatSilentFrames, Topics.Frames));
        }

        statistics.Add(h.HasStoredCrc
            ? Cover("Stored Frame Checksums", NodeValue.Integer(s.StoredCrcs, "frames", "frame"), Explain.StatStoredCrcs, Topics.Crc)
            : Cover("Stored Frame Checksums", NodeValue.Integer(h.ReadsChecksum ? s.Frames : 0, "frames", "frame"), Explain.StatStoredChecksums, Topics.Crc));
        if (h.HasDescriptor)
        {
            string md5 = s.ComputedMd5 is null ? "not compared" : h.Md5.Span.SequenceEqual(s.ComputedMd5) ? "matches" : "differs";
            statistics.Add(Cover("Descriptor MD5", md5, Explain.StatMd5, Topics.DescriptorMd5));
        }

        StreamFigures figures = s.Figures ?? new StreamFigures(rate);
        Node Covered(string name, NodeValue? value, string description) => Cover(name, value, description);
        figures.AddTo(statistics, Covered, "Frame", "frames", true, out _);
        Node? anchor = statistics.Children.FirstOrDefault(c => c.Name == "Average Bitrate");
        long pcm = CompressionRatio.PcmBitsPerSecond(rate, h.Channels, h.BitsPerSample);
        Node? ratio = CompressionRatio.AddTo(statistics, Covered, pcm, figures.AverageBitrate, figures.MinimumBitrate, figures.MaximumBitrate);
        Node? stereoNode = s.Stereo.AddTo(statistics, (name, value, description, topic) => Cover(name, value, description, topic), Explain.StatStereoCoding, Topics.MidSideStereo, "Frame", "Frames");
        s.AddLeading(statistics);

        string? channelMode = h.Channels switch
        {
            1 => "Mono",
            // Every frame of two channels codes them as mid and side, but for pseudo-stereo and silence.
            2 when s.Stereo.Total > 0 && s.Stereo.CountOf(0) == 0 => "Stereo",
            2 => "Joint stereo",
            > 2 => "Multichannel",
            _ => null,
        };
        List<Series> series = figures.Series(anchor, s.Context.CancellationToken);
        CompressionRatio.AddTo(series, pcm, ratio, s.Context.CancellationToken, figures.SecondKbps);
        return new StreamInfo
        {
            Nodes = [stream],
            Codec = "Monkey's Audio",
            SampleRate = rate,
            Channels = h.Channels,
            ChannelMode = channelMode,
            ChannelLayout = layout,
            BitsPerSample = h.BitsPerSample > 0 ? audioBits : null,
            Samples = samples,
            LostSamples = h.TotalFrames > 0 ? s.LostSamples : 0,
            Duration = duration,
            AverageBitrate = figures.AverageBitrate,
            IsVbr = figures is { Units: > 0 } && figures.MaximumBitrate > figures.MinimumBitrate,
            Encoder = encoder?.Value?.ToString(),
            EncoderConfidence = ClaimRoles.Resolved(encoder).Confidence ?? (h.ProgramVersion != 0 ? Confidence.High : Confidence.Medium),
            Writer = ClaimRoles.Resolved(writer).Name,
            WriterConfidence = ClaimRoles.Resolved(writer).Confidence,
            Processor = ClaimRoles.Resolved(processor).Name,
            ProcessorConfidence = ClaimRoles.Resolved(processor).Confidence,
            Verification = verification,
            Series = series,
            CategorySeries = CategorySeriesOf(s, series, stereoNode, silentNode),
        };
    }

    private static List<CategorySeries> CategorySeriesOf(State s, List<Series> series, Node? stereoNode, Node? silentNode)
    {
        List<CategorySeries> result = [];
        if (series.Count == 0)
        {
            return result;
        }

        if (stereoNode is not null && s.Stereo.Build(series[0], stereoNode, Explain.StereoCodingSeries, Topics.MidSideStereo, null) is { } stereo)
        {
            result.Add(stereo);
        }

        if (silentNode is not null && s.SilentFlags.Count == series[0].X.Length)
        {
            result.Add(s.SilentFlags.Build(series[0].X, series[0], silentNode, Explain.SilentFramesSeries, Topics.Frames));
        }

        return result;
    }

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
