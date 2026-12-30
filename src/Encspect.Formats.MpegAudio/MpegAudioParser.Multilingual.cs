using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// The multilingual channels of the MPEG-2 multichannel extension (ISO/IEC 13818-3 2.5.1.18): a stream of their own beside the main one, read frame by frame from the
// joined multichannel data whether or not anything decodes them (docs/design/mpeg2-extension.md, "What the multilingual channels become").
public sealed partial class MpegAudioParser
{
    internal const string MultilingualCodecId = "mpeg-multilingual";

    private const string MultilingualCodec = "MPEG-2 multilingual Layer II";

    // What the scan of one stream's frames found.
    private sealed class MultilingualStream
    {
        public required int Channels { get; init; }

        public required bool IsHalfRate { get; init; }

        public required int SampleRate { get; init; }

        public required Node Node { get; init; }

        public long Samples { get; set; }

        public long LostSamples { get; set; }

        public List<Series> Series { get; } = [];

        public int FrameSamples => IsHalfRate ? 576 : 1152;
    }

    // What the frames of one kind state about the multilingual channels.
    private sealed class MultilingualTally
    {
        public (int Channels, bool IsHalfRate, bool IsLayer3)? First;

        public int FirstIndex = -1;

        public int ChangedIndex = -1;

        // The number in the first frame that states any.
        public int? FirstWithChannels;
    }

    // Where the records of the stream that starts at start end.
    private static int StreamEnd(StreamState state, int start)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        int end = start;
        MpegHeader? previous = null;
        for (int i = start; i < frames.Count; i++)
        {
            state.CheckCancellation(i - start);
            if (frames[i].IsGap)
            {
                continue;
            }

            var header = frames[i].Parsed;
            if (previous is { } last && !header.IsSameStream(last))
            {
                break;
            }

            previous = header;
            end = i + 1;
        }

        return end;
    }

    // The frame's pair, where the decoding and the reading use it.
    private static PairedFrame? PairFor(StreamState state, int start, long offset) =>
        state.Build.Extension is { IsDecodable: true } extension && extension.StreamStart == start && extension.Find(offset) is { IsLost: false } pair ? pair : null;

    // The multilingual data of one frame, with the joined string they were read from, or null where the multichannel data cannot be read: the frame is cut, its CRC fails,
    // or its data run past what the frame and its extension frame hold. planes takes the sample codes (MultilingualData.Read).
    private static (MultilingualData Data, byte[] Bytes, int First, bool HasExtension)? ReadMultilingual(StreamState state, in Entry frame, PairedFrame? pair, MultilingualStream stream,
        Span<int> planes = default, int stride = 0)
    {
        if (frame.IsTruncated || !frame.IsMultichannelCandidate)
        {
            return null;
        }

        var header = frame.Parsed;
        var bytes = new byte[(int)frame.Length];
        state.Blocks.ReadInto(frame.Offset, bytes);
        var audio = Layer2AudioData.Read(bytes, header);
        int end = bytes.Length * 8;
        int[,] allocation = audio.BaseAllocation();
        var mc = Layer2Multichannel.Read(bytes, audio.End, end, allocation, header.SampleRate);
        if (pair is { } paired && mc.HeaderFits)
        {
            var extension = new byte[paired.DataLength];
            state.Build.Extension!.Blocks!.ReadInto(paired.DataOffset, extension);
            bytes = Join(bytes, mc.End, extension);
            mc = Layer2Multichannel.Read(bytes, audio.End, end, allocation, header.SampleRate, extension.Length * 8);
        }

        if (!mc.HeaderFits || !mc.IsCrcValid || mc.MultilingualChannels != stream.Channels || mc.IsMultilingualHalfRate != stream.IsHalfRate || mc.IsMultilingualLayer3)
        {
            return null;
        }

        mc.ReadData(bytes);
        if (!mc.DataFits)
        {
            return null;
        }

        var data = MultilingualData.Read(bytes, mc.DataEnd, mc.JoinedEnd, stream.Channels, stream.IsHalfRate, MultilingualData.TableOf(header.SampleRate, stream.IsHalfRate),
            withSamples: true, planes, stride);
        return (data, bytes, audio.End / 8, mc.HasExtension);
    }

    // Reads the multilingual channels of every stream that has them, once the multichannel decision and the pairing are made: the figures of the stream, the node under
    // its first region and the bytes each frame's nodes need.
    private static void ScanMultilingualStreams(StreamState state)
    {
        if (!state.Build.HasMultichannel)
        {
            return;
        }

        foreach ((int start, Node? _) in state.Feed.Deferred)
        {
            ScanMultilingual(state, start, StreamEnd(state, start));
        }
    }

    private static void ScanMultilingual(StreamState state, int start, int end)
    {
        ChunkedList<Entry> frames = state.Build.Frames;

        // As for the main configuration (ScanMultichannel): a frame whose CRC fails states nothing, and frames that nothing checks count only where none holds.
        MultilingualTally verified = new();
        MultilingualTally unchecked_ = new();
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap || !frame.IsMultichannelCandidate)
            {
                continue;
            }

            Layer2Multichannel mc = ReadMultichannel(state.Build, frame, frame.Parsed).Mc;
            if (!mc.IsCrcValid && (mc.Fits || !mc.HasExtension || mc.HasAncillaryOverflow))
            {
                continue;
            }

            MultilingualTally tally = mc.IsCrcValid ? verified : unchecked_;
            var key = (mc.MultilingualChannels, mc.IsMultilingualHalfRate, mc.IsMultilingualLayer3);
            if (mc.MultilingualChannels > 0)
            {
                tally.FirstWithChannels ??= mc.MultilingualChannels;
            }

            if (tally.First is null)
            {
                (tally.First, tally.FirstIndex) = (key, i);
            }
            else if (key != tally.First.Value && tally.ChangedIndex < 0)
            {
                tally.ChangedIndex = i;
            }
        }

        MultilingualTally chosen = verified.First is null ? unchecked_ : verified;
        if (chosen.FirstWithChannels is not { } stated || chosen.First is not { } found)
        {
            return;
        }

        int firstIndex = chosen.FirstIndex;
        int changedIndex = chosen.ChangedIndex;

        // A change of the main configuration leaves the stream with its stereo base; the channels beside it are then not read either.
        bool isConfigurationChanged = ScanMultichannel(state, start, end, isReporting: false).IsChanged;
        if (changedIndex >= 0 || found.IsLayer3 || isConfigurationChanged)
        {
            int at = changedIndex >= 0 ? changedIndex : firstIndex;
            long offset = frames[at].Offset;
            string why = changedIndex >= 0 ? "their number, sample rate or layer changes within the stream, the first time"
                : found.IsLayer3 ? "they are coded in Layer III, the first"
                : "the multichannel configuration changes within the stream, which starts";
            state.Findings.Add(Severity.Info, "mpeg-audio.multilingual-not-decoded", FindingNode(frames[at]), _ =>
                $"The multilingual channels of the MPEG-2 multichannel extension ({Counts.Of(stated, "channel", "channels")} in the first frame that states them) are not read: {why} at {state.Findings.At(offset)}.");
            return;
        }

        ReadMultilingualStream(state, start, end, found.Channels, found.IsHalfRate);
    }

    private static void ReadMultilingualStream(StreamState state, int start, int end, int channels, bool isHalfRate)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        int rate = frames[start].Parsed.SampleRate / (isHalfRate ? 2 : 1);
        long from = frames[start].Offset;
        long to = frames[end - 1].End;
        var node = new Node("Multilingual Audio", from, to - from, $"{Counts.Of(channels, "channel", "channels")}, {rate.ToString(System.Globalization.CultureInfo.InvariantCulture)} Hz")
        {
            Kind = NodeKind.Stream,
            Description = Explain.MultilingualAudio,
            Topic = Topics.Multilingual,
        };
        var stream = new MultilingualStream { Channels = channels, IsHalfRate = isHalfRate, SampleRate = rate, Node = node };
        var offsets = new List<double>();
        var bandwidths = new List<int?>();
        var shares = Enumerable.Range(0, channels).Select(_ => new List<int?>()).ToArray();
        var bits = new long[channels];
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap || !(IsAudio(frame) || IsCut(frame)))
            {
                continue;
            }

            stream.Samples += stream.FrameSamples;
            PairedFrame? pair = PairFor(state, start, frame.Offset);
            (MultilingualData Data, byte[] Bytes, int First, bool HasExtension)? read = ReadMultilingual(state, frame, pair, stream);
            if (read is not ({ } data, { } bytes, var firstByte, var hasExtension) || !data.Fits)
            {
                stream.LostSamples += stream.FrameSamples;
                // Where the frame announces an extension frame that is missing, cut or not paired, the data are not too long: the part that holds the rest is
                // absent, which the extension's own findings say.
                if (read is not null && (pair is { IsCut: false, IsLost: false } || !read.Value.HasExtension))
                {
                    long offset = frame.Offset;
                    state.Findings.Add(Severity.Warning, "mpeg-audio.multilingual-too-long", FindingNode(frame), count =>
                        $"{Frames(count, "has", "have")} multilingual data longer than the frame and its extension frame hold, the first at {state.Findings.At(offset)}.");
                }

                continue;
            }

            if (data.HasForbiddenValue)
            {
                long offset = frame.Offset;
                state.Findings.Add(Severity.Warning, "mpeg-audio.multilingual-value-forbidden", FindingNode(frame), count =>
                    $"{Frames(count, "has", "have")} a scalefactor index of 63 or a sample code of all ones in {(count == 1 ? "its" : "their")} multilingual data, which the standard leaves undefined, the first at {state.Findings.At(offset)}.");
            }

            // The side information, for the frame's nodes, at its bit position from the start of the multichannel candidate.
            int startByte = data.Start / 8;
            int length = Math.Max(Math.Min(bytes.Length, (data.SideInfoEnd + 7) / 8) - startByte, 0);
            state.Build.MultilingualFrames[frame.Offset] = (state.Build.Store.Add(bytes.AsSpan(startByte, length).ToArray()), (ushort)length,
                data.Start - (8 * firstByte), isHalfRate, channels, data.Table);

            offsets.Add(state.Build.Map?.FileOf(frame.Offset) ?? frame.Offset);
            long total = 0;
            for (int ch = 0; ch < channels; ch++)
            {
                total += data.Bits[ch];
                bits[ch] += data.Bits[ch];
            }

            bandwidths.Add(data.HighestSubband < 0 ? null : (data.HighestSubband + 1) * rate / 64);
            for (int ch = 0; ch < channels; ch++)
            {
                shares[ch].Add(total > 0 ? ShareTenths(data.Bits[ch], total) : null);
            }
        }

        AddMultilingualStatistics(state, stream, offsets, bandwidths, shares, bits);
        state.Build.Multilingual[start] = stream;
        RegionState region = state.Regions[RegionOf(state, start)];
        region.Multilingual.Add(node);
        if (state.Build.Map is { } map)
        {
            state.Build.MultilingualPlaced[start] = map.PlaceRecorded(node);
        }
    }

    private static void AddMultilingualStatistics(StreamState state, MultilingualStream stream, List<double> offsets, List<int?> bandwidths, List<int?>[] shares, long[] bits)
    {
        Node node = stream.Node;
        long start = node.Offset;
        long length = node.Length;
        if (stream.LostSamples > 0)
        {
            node.Add(new Node("Lost Samples", start, length, StreamInfo.LostSamplesValue(stream.LostSamples, stream.Samples, stream.SampleRate, null))
            {
                Description = StreamInfo.LostSamplesDescription,
                Topic = Topics.SamplesAndLostSamples,
            });
        }

        Series PerFrame(string name, string unit, string description, GraphConcept concept, List<int?> values, double scale, Node anchor, ValueRange? range = null)
        {
            var x = new List<double>();
            var y = new List<double>();
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] is { } value)
                {
                    x.Add(offsets[i]);
                    y.Add(value / scale);
                }
            }

            return new Series(name, unit, SeriesAxis.FrameOffset, x.ToArray(), y.ToArray(), state.Build.Map?.PlacedOf(anchor) ?? anchor)
            {
                Description = description,
                Concept = concept,
                Quantity = name,
                DeclaredRange = range,
            };
        }

        List<int> known = [.. bandwidths.OfType<int>()];
        if (known.Count > 0)
        {
            Node bandwidth = node.Add(new Node("Coded Bandwidth", start, length) { Description = Explain.MultilingualBandwidth, Topic = Topics.CodedBandwidth });
            bandwidth.Add("Lowest", start, length, NodeValue.Integer(known.Min(), "Hz"), Explain.BandwidthLowest);
            bandwidth.Add("Highest", start, length, NodeValue.Integer(known.Max(), "Hz"), Explain.BandwidthHighest);
            stream.Series.Add(PerFrame("Coded Bandwidth", "Hz", Explain.MultilingualBandwidth, GraphConcept.CodedBandwidth, bandwidths, 1, bandwidth));
        }

        long all = bits.Sum();
        if (all > 0)
        {
            Node share = node.Add(new Node("Channel Bit Share", start, length) { Description = Explain.MultilingualBitShare, Topic = Topics.Multilingual });
            for (int ch = 0; ch < stream.Channels; ch++)
            {
                share.Add(new Node($"Channel {ch + 1}", start, length, NodeValue.Decimal(ShareTenths(bits[ch], all) / 10.0, 1, "%")) { Description = Explain.MultilingualBitShare });
            }

            for (int ch = 0; ch < stream.Channels; ch++)
            {
                stream.Series.Add(PerFrame($"Channel Bit Share {ch + 1}", "%", Explain.MultilingualBitShare, GraphConcept.BitDistribution, shares[ch], 10.0, share,
                    ValueRange.Between(0, 100)));
            }
        }
    }

    // The stream of the multilingual channels beside the main stream that starts at start, or null.
    private static StreamInfo? MultilingualStreamOf(StreamState state, int start)
    {
        if (!state.Build.Multilingual.TryGetValue(start, out MultilingualStream? stream))
        {
            return null;
        }

        return new StreamInfo
        {
            Nodes = [state.Build.MultilingualPlaced.TryGetValue(start, out Node? placed) ? placed : stream.Node],
            Codec = MultilingualCodec,
            SampleRate = stream.SampleRate,
            Channels = stream.Channels,
            ChannelLayout = ChannelLayouts.Discrete(stream.Channels),
            Samples = stream.Samples,
            LostSamples = stream.LostSamples,
            Duration = stream.Samples / (double)stream.SampleRate,
            PlaybackGroup = start + 1,
            Series = stream.Series,
            Verification = state.Feed.Multilingual.TryGetValue(start, out IDecodeSession? session) ? session.Finish([]) : null,
        };
    }

    // The side information of a frame's multilingual data as nodes, under the node of its multichannel data, whose bit 0 is the file's byte offset.
    private static void AddMultilingualNodes(Node multichannel, BuildContext build, in Entry frame, long offset)
    {
        if (!build.MultilingualFrames.TryGetValue(frame.Offset, out var kept))
        {
            return;
        }

        byte[] bytes = build.Store.Span(kept.Data, kept.Length).ToArray();
        var data = MultilingualData.Read(bytes, kept.Bit % 8, int.MaxValue, kept.Channels, kept.IsHalfRate, kept.Table, withSamples: false);
        multichannel.Add(data.ToNode(offset + (kept.Bit / 8)));
    }
}
