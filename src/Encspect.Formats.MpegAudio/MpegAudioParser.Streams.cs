using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio;

// The streams of the file: frames of one version, layer, sample rate and free format or not, in
// file order across gaps and tags, so a stream that an embedded tag splits into two regions is one
// stream, and a change of those parameters starts the next (MpegHeader.IsSameStream).
public sealed partial class MpegAudioParser
{
    // At most MaxStreams streams: the frames from the change that would start the next one on are in no stream
    // (mpeg-audio.streams-limited), and a configuration that returns starts a stream of its own.
    private static void AddStreams(StreamState state, ParseContext context)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        int start = -1;
        int end = -1;
        int streams = 0;
        bool isLimited = false;
        MpegHeader? previous = null;
        for (int i = 0; i < frames.Count; i++)
        {
            state.CheckCancellation(i);
            if (frames[i].IsGap)
            {
                continue;
            }

            var header = frames[i].Parsed;
            if (!isLimited && previous is { } last && !header.IsSameStream(last))
            {
                AddWithMultilingual(state, context, start, end);
                streams++;
                start = -1;
                isLimited = streams >= MaxStreams;
            }

            if (isLimited)
            {
                long offset = frames[i].Offset;
                state.Findings.Add(Severity.Warning, "mpeg-audio.streams-limited", FindingNode(frames[i]), count =>
                    $"{(count == 1 ? "One frame is" : $"{Counts.Number(count)} frames are")} in no stream: the analyzer keeps at most {MaxStreams} streams, one per run of one version, layer, sample rate and free format or not, and the frame at {state.Findings.At(offset)} is the first to start another.");
                continue;
            }

            start = start < 0 ? i : start;
            end = i + 1;
            previous = header;
        }

        if (start >= 0 && !isLimited)
        {
            AddWithMultilingual(state, context, start, end);
        }
    }

    // The stream, and after it that of its multilingual channels, which plays beside it (not counted toward MaxStreams).
    private static void AddWithMultilingual(StreamState state, ParseContext context, int start, int end)
    {
        StreamInfo stream = Stream(state, start, end);
        StreamInfo? multilingual = MultilingualStreamOf(state, start);
        context.AddStream(multilingual is null ? stream : stream with { PlaybackGroup = multilingual.PlaybackGroup });
        if (multilingual is not null)
        {
            context.AddStream(multilingual);
        }
    }

    // The stream of the frames among the records start to end.
    private static StreamInfo Stream(StreamState state, int start, int end)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        // The channel mode is the audio's: a VBR header frame need not state it (ffmpeg writes its
        // Info frame as stereo before joint stereo audio).
        int described = start;
        while (described < end - 1 && !IsAudio(frames[described]))
        {
            described++;
        }

        var header = new MpegHeader(frames[IsAudio(frames[described]) ? described : start].Header);
        long ticks = 0;
        long bits = 0;
        long samples = 0;
        long lost = 0;
        long lostTicks = 0;
        int? firstBitrate = null;
        bool isVbr = false;
        int audio = 0;
        bool hasTwoChannels = false;
        bool hasJointStereo = false;
        long crcsStored = 0;
        long crcsChecked = 0;
        long crcsFailed = 0;
        var regions = new List<RegionState>();
        int region = RegionOf(state, start);
        Mp3ProScan? pro = state.Build.ProScans.FirstOrDefault(p => p.FirstFrame >= start && p.FirstFrame < end);
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap)
            {
                continue;
            }

            while (i >= (state.Regions[region].End ?? frames.Count))
            {
                region++;
            }

            if (regions.Count == 0 || regions[^1] != state.Regions[region])
            {
                regions.Add(state.Regions[region]);
            }

            if (frame.Crc >= 0)
            {
                crcsStored++;
                if (frame.ComputedCrc >= 0)
                {
                    crcsChecked++;
                    crcsFailed += frame.ComputedCrc != frame.Crc ? 1 : 0;
                }
            }

            if (IsCut(frame))
            {
                int declared = frame.Parsed.Samples;
                samples += declared;
                lost += declared;
                lostTicks += Ticks(frame);
            }

            if (IsAudio(frame))
            {
                ticks += Ticks(frame);
                bits += frame.Length * 8;
                samples += frame.Parsed.Samples;
                lost += frame.IsUnreadable || IsSbrLost(pro, i) ? frame.Parsed.Samples : 0;
                hasTwoChannels |= !frame.Parsed.IsMono;
                hasJointStereo |= frame.Parsed.ChannelModeBits == 1;
                int? bitrate = BitrateOf(frame);
                isVbr |= audio > 0 && bitrate != firstBitrate;
                firstBitrate = audio == 0 ? bitrate : firstBitrate;
                audio++;
            }
        }

        Node? encoder = regions.Select(r => r.Encoder).FirstOrDefault(e => e is not null);
        (string? encoderName, Confidence? encoderConfidence) = ClaimRoles.Resolved(encoder);
        (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(regions.Select(r => r.Writer).FirstOrDefault(w => w is not null));
        (IReadOnlyList<Speaker> layout, int multilingual) = Layout(state, start, end, header);
        (List<Series> series, List<CategorySeries> categories) = Series(state, start, end, audio, regions, hasTwoChannels, hasJointStereo);
        long vbrxStored = 0;
        long vbrxFailed = 0;
        var stated = new StatedLevelList();
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            if (frames[i].IsVbrHeader && ReadVbrHeader(state.Build, frames[i]) is { } vbr)
            {
                vbr.AddStatedLevels(frames[i].Offset, stated);
                if (vbr.IsVbrxReadable)
                {
                    vbrxStored++;
                    vbrxFailed += vbr.IsTagCrcValid ? 0 : 1;
                }
            }
        }

        List<SurroundScan> surrounds = SurroundScansOf(state, start, end);
        bool isMp3Pro = pro is { IsMp3Pro: true };
        bool isDoubled = isMp3Pro || state.Build.PlusVScans.Any(p => p.FirstFrame >= start && p.FirstFrame < end && p.IsDoubled);
        if (isDoubled)
        {
            samples *= 2;
            lost *= 2;
        }

        var info = new StreamInfo
        {
            Nodes = regions.Select(r => r.Node!).ToList(),
            Codec = $"{header.VersionName} Layer {header.LayerName}",
            SampleRate = isDoubled ? header.SampleRate * 2 : header.SampleRate,
            Channels = layout.Count,
            CoreSampleRate = isDoubled ? header.SampleRate : 0,
            // MP3 Surround and MPEG-2 multichannel: the base frames hold one or two of the channels.
            CoreChannels = layout.Count > (header.IsMono ? 1 : 2) ? (header.IsMono ? 1 : 2) : 0,
            // "Joint stereo" wherever a frame of a stream that starts as stereo says so.
            ChannelMode = hasJointStereo && header.ChannelModeBits == 0 ? MpegHeader.ChannelModes[1] : header.ChannelMode,
            ChannelLayout = layout,
            MultilingualChannels = multilingual,
            Samples = samples,
            LostSamples = lost,
            Duration = (ticks + lostTicks) / (double)Clock,
            AverageBitrate = ticks > 0 ? state.Build.AreRecords ? DccBitrate : bits * (double)Clock / (ticks * 1000.0) : null,
            IsVbr = isVbr,
            Encoder = encoderName,
            EncoderConfidence = encoderConfidence,
            Writer = writerName,
            WriterConfidence = writerConfidence,
            Series = series,
            CategorySeries = categories,
            StatedLevels = stated.Items,
            StatedLevelsOmitted = stated.Omitted,
            Extension = ExtensionOf(state, start),
            Verification = state.Feed.Sessions.TryGetValue(start, out IDecodeSession? session)
                ? session.Finish([.. Checksums(pro, surrounds, state.Mp3Hd is { } hd && hd.FirstFrame >= start && hd.FirstFrame < end ? hd.Tally : null, crcsStored, crcsChecked, crcsFailed, vbrxStored, vbrxFailed), .. ExtensionChecksums(state, start)])
                : null,
        };
        if (state.Mp3Hd is not { } restored || restored.FirstFrame < start || restored.FirstFrame >= end)
        {
            return info;
        }

        // The audio is the lossless data's: the original's figures, and the bitrate of both parts.
        long original = Mp3HdSamples(restored);
        return info with
        {
            Codec = "mp3HD",
            CodingClass = CodingClass.Lossless,
            BitsPerSample = 16,
            ChannelMode = restored.CodesTogether && header.ChannelModeBits == 0 ? MpegHeader.ChannelModes[1] : info.ChannelMode,
            Samples = original,
            LostSamples = Math.Min(original, info.LostSamples + Mp3HdSamplesPastMp3(restored)),
            IsVbr = restored.IsVbr,
            Duration = original / (double)header.SampleRate,
            AverageBitrate = restored.AverageKbps > 0 ? restored.AverageKbps : info.AverageBitrate,
        };
    }

    // The channels of the stream's first audio frame: one for mono, two independent programs without
    // speaker positions for dual channel, left and right for stereo and joint stereo. Where the file
    // carries the MPEG-2 multichannel extension (ISO/IEC 13818-3) and every frame of the stream
    // that carries it states the same configuration, the stream has the configuration's channels in
    // the order of the decoder's output: left and right, which the base frames carry, the center,
    // the surround channels or the second stereo program, then the LFE. Multilingual channels are
    // other programs, not speakers, so they are counted apart.
    private static (IReadOnlyList<Speaker> Layout, int Multilingual) Layout(StreamState state, int start, int end, MpegHeader header)
    {
        if (state.Feed.IsDecodedAsSurround(start))
        {
            return (ChannelLayouts.FromWaveMask(0x3F, 6), 0);
        }

        IReadOnlyList<Speaker> layout = header.IsMono ? ChannelLayouts.Mono : header.ChannelModeBits == 2 ? ChannelLayouts.Discrete(2) : ChannelLayouts.Stereo;
        if (!state.Build.HasMultichannel)
        {
            return (layout, 0);
        }

        (Layer2Multichannel? first, bool hasExtension, bool isChanged) = ScanMultichannel(state, start, end, isReporting: true);
        if (first is null || isChanged)
        {
            return (layout, 0);
        }

        // The stream states its configuration's channels, but PlanFor gives the decoder none of them.
        if (hasExtension && !IsDecodableWithExtension(state, start, end))
        {
            string configuration = first.Configuration;
            state.Findings.Add(Severity.Info, "mpeg-audio.multichannel-base-only", FindingNode(state.Build.Frames[start]), _ =>
                $"Only the stereo base of the multichannel configuration ({configuration}) is decoded: the main channels' data do not fit every base frame, and the extension bitstream is missing or not used.");
        }

        return (first.Layout, first.MultilingualChannels);
    }

    // What the decoder is told of a stream with the multichannel extension: the speakers and the configuration, or null where the file carries none or its configuration
    // changes. Where an extension bitstream holds part of the data, the pairs must be in use and unshifted, or every frame's main data must fit the base frame.
    private static MultichannelPlan? PlanFor(StreamState state, int start, int end)
    {
        if (!state.Build.HasMultichannel)
        {
            return null;
        }

        (Layer2Multichannel? first, bool hasExtension, bool isChanged) = ScanMultichannel(state, start, end, isReporting: false);
        if (first is null || isChanged || (hasExtension && !IsDecodableWithExtension(state, start, end)))
        {
            return null;
        }

        return new MultichannelPlan(first.Layout, first.ChannelKey, first.Center is 1 or 3, first.Surround, first.HasLfe);
    }

    private static bool IsDecodableWithExtension(StreamState state, int start, int end) =>
        (state.Build.Extension is { IsDecodable: true } extension && extension.StreamStart == start) || AllMainDataFit(state, start, end, out _);

    // Whether the stream is decoded to all its main channels without reading a second file, and how many of its frames are lost to that because their side information
    // continues in the file: for the findings that say what was decoded.
    private static bool IsDecodedFromBaseAlone(StreamState state, int start, int end, out int lost)
    {
        lost = 0;
        (Layer2Multichannel? first, _, bool isChanged) = ScanMultichannel(state, start, end, isReporting: false);
        return first is not null && !isChanged && AllMainDataFit(state, start, end, out lost);
    }

    // Whether the base frames hold the main channels' data whole, so that nothing needs the extension bitstream but the frames that nothing checks, whose number is
    // continued.
    private static bool AllMainDataFit(StreamState state, int start, int end, out int continued)
    {
        ChunkedList<Entry> frames = state.Build.Frames;

        // Frames that nothing checks count as in ScanMultichannel, only where no frame's CRC holds: damage in one base allocation must cost that frame, not the stream's.
        bool isAnyVerified = false;
        continued = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap || !frame.IsMultichannelCandidate)
            {
                continue;
            }

            (Layer2Multichannel mc, byte[] bytes, _, _, _) = ReadCandidate(state.Build, frame, frame.Parsed);
            if (!mc.IsCrcValid)
            {
                continued += !mc.Fits && mc.HasExtension ? 1 : 0;
                continue;
            }

            isAnyVerified = true;

            if (mc.HasExtension)
            {
                mc.ReadData(bytes);
                if (!mc.DataFits)
                {
                    return false;
                }
            }
        }

        return isAnyVerified || continued == 0;
    }

    // The first frame of the stream among the records start to end whose multichannel extension is verified, or, where none is, continues in an extension bitstream;
    // whether any frame of the same kind has an extension bitstream, and whether a later one states other channels (reported once, where reporting).
    private static (Layer2Multichannel? First, bool HasExtension, bool IsChanged) ScanMultichannel(StreamState state, int start, int end, bool isReporting)
    {
        ChunkedList<Entry> frames = state.Build.Frames;

        // What the frames whose CRC holds state, and what those whose side information continues in an extension bitstream that is not there state, which
        // nothing checks. A frame whose CRC fails sets and changes nothing: damage in the base allocation moves the header, which then reads anything. The
        // second counts only where no frame's CRC holds.
        (Layer2Multichannel? First, int FirstIndex, Layer2Multichannel? Change, int ChangeIndex) verified = (null, -1, null, -1);
        (Layer2Multichannel? First, int FirstIndex, Layer2Multichannel? Change, int ChangeIndex) unchecked_ = (null, -1, null, -1);
        bool isExtensionVerified = false;
        bool isExtensionUnchecked = false;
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

            isExtensionVerified |= mc.IsCrcValid && mc.HasExtension;
            isExtensionUnchecked |= !mc.IsCrcValid && mc.HasExtension;
            ref var tally = ref mc.IsCrcValid ? ref verified : ref unchecked_;
            if (tally.First is null)
            {
                (tally.First, tally.FirstIndex) = (mc, i);
            }
            else if (mc.ChannelKey != tally.First.ChannelKey && tally.Change is null)
            {
                (tally.Change, tally.ChangeIndex) = (mc, i);
            }
        }

        var found = verified.First is null ? unchecked_ : verified;
        bool hasExtension = verified.First is null ? isExtensionUnchecked : isExtensionVerified;
        if (found.Change is not { } to)
        {
            return (found.First, hasExtension, false);
        }

        if (isReporting)
        {
            Layer2Multichannel from = found.First!;
            long offset = frames[found.ChangeIndex].Offset;
            state.Findings.Add(Severity.Info, "mpeg-audio.multichannel-configuration-changes", FindingNode(frames[found.FirstIndex]), _ =>
                $"The multichannel configuration changes within the stream, from {from.Configuration} to {to.Configuration} at {state.Findings.At(offset)}, so the stream reports the channels of its stereo base.");
        }

        return (found.First, hasExtension, true);
    }

    // The region that holds a record: the last that starts at or before it.
    private static int RegionOf(StreamState state, int index)
    {
        int low = 0;
        int high = state.Regions.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = state.Regions[middle].First <= index ? (middle + 1, high) : (low, middle);
        }

        return low - 1;
    }

    // Per frame, the bitrate its header gives (a free-format frame's from its length) and the bit
    // reservoir fill when it starts; per second of audio, the bits of the frames that start in it
    // over their duration and their mean reservoir fill, rounded half to even. The reservoir fill
    // is there when every frame is Layer III. The coding series (MpegAudioParser.Coding.cs) share
    // the frames' offsets and the intervals of the seconds. Only these arrays grow with the number
    // of frames.
    private static (List<Series> Series, List<CategorySeries> Categories) Series(StreamState state, int start, int end, int count,
        IReadOnlyList<RegionState> regions, bool hasTwoChannels, bool hasJointStereo)
    {
        if (count == 0)
        {
            return ([], []);
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        var offsets = new double[count];
        var bitrates = new double[count];
        var fills = new double[count];
        var seconds = new List<(long Bits, long Ticks, long Fill, int Count)>();
        var firstUnits = new List<int>();
        long time = 0;
        bool hasSideInfo = true;
        int firstAudio = -1;
        for (int i = start; i < end; i++)
        {
            if (IsAudio(frames[i]))
            {
                firstAudio = i;
                break;
            }
        }

        StreamCoding coding = new(state.Build, offsets, count, regions, new MpegHeader(frames[firstAudio].Header), hasTwoChannels, hasJointStereo,
            state.Build.ProScans.FirstOrDefault(p => p.FirstFrame >= start && p.FirstFrame < end),
            state.Build.PlusVScans.FirstOrDefault(p => p.FirstFrame >= start && p.FirstFrame < end));
        int n = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (!IsAudio(frame))
            {
                continue;
            }

            var header = frame.Parsed;
            offsets[n] = frame.Offset;
            bitrates[n] = header.IsFreeFormat ? ComputedBitrate(frame, header) : header.Bitrate;
            fills[n] = frame.ReservoirFill;
            hasSideInfo &= frame.HasSideInfo;

            // Frames last less than a second, so every second has a frame that starts in it.
            int second = (int)(time / Clock);
            while (seconds.Count <= second)
            {
                seconds.Add(default);
                firstUnits.Add(n);
            }

            coding.Add(frame, header, second, i);
            n++;
            (long b, long t, long f, int c) = seconds[second];
            seconds[second] = (b + (frame.Length * 8), t + Ticks(frame), f + frame.ReservoirFill, c + 1);
            time += Ticks(frame);
        }

        double[] starts = Enumerable.Range(0, seconds.Count).Select(s => (double)s).ToArray();
        RegionState first = state.Regions[RegionOf(state, firstAudio)];
        MpegHeader firstHeader = new(frames[firstAudio].Header);
        var bitrate = new Series("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates)
        {
            // A free-format stream's computed bitrates fall between the table's steps.
            DeclaredRange = firstHeader.IsFreeFormat ? null : MpegHeader.BitrateRange(firstHeader.IsMpeg1, firstHeader.Layer),
            Description = SeriesText.Bitrate,
            Concept = GraphConcept.BitDistribution,
            Quantity = "Bitrate",
        };
        var series = new List<Series>
        {
            bitrate,
            new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts,
                // DCC-Studio's records state the rate only in the frame headers (the statistics' Average Bitrate says why).
                seconds.Select(s => s.Ticks > 0 ? state.Build.AreRecords ? DccBitrate : (double)RoundHalfEven((Int128)s.Bits * Clock, (Int128)s.Ticks * 1000) : 0).ToArray(), first.Distribution)
            {
                Description = SeriesText.BitrateOverTime,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Bitrate",
            },
        };

        if (hasSideInfo)
        {
            series.Add(new("Reservoir Fill", "bytes", SeriesAxis.FrameOffset, offsets, fills)
            {
                Description = SeriesText.ReservoirFill,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Reservoir Fill",
            });
            series.Add(new("Reservoir Fill Over Time", "bytes", SeriesAxis.Seconds, starts,
                seconds.Select(s => s.Count > 0 ? (double)RoundHalfEven(s.Fill, s.Count) : 0).ToArray(), first.MaximumFill)
            {
                Description = SeriesText.ReservoirFillOverTime,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Reservoir Fill",
            });
        }

        if (state.Build.Extension is { Pairing.IsUsed: true } extension && extension.StreamStart == start)
        {
            AddExtensionSeries(series, state, extension, start, end, offsets, starts, first.Distribution);
        }

        var categories = new List<CategorySeries>();
        var index = new TimeIndex(starts, firstUnits.ToArray());
        coding.Build(bitrate, index, starts, series, categories);
        AddSurroundSeries(state, start, end, offsets, starts, regions, SurroundScansOf(state, start, end), bitrate, index, series, categories);
        AddLosslessSeries(state, start, end, offsets, starts, bitrate, index, series, categories);
        return (series, categories);
    }

    // The checksums the stream states: the frames' CRC-16, for an mp3PRO stream the elements' 7-bit CRC, for an MP3 Surround stream the elements' CRC-12 and a VBRX header's CRC-16 over the bytes of its frame before it.
    private static ChecksumTally[] Checksums(Mp3ProScan? pro, IReadOnlyList<SurroundScan> surrounds, ChecksumTally? lossless, long stored, long checkedCount, long failed, long vbrxStored, long vbrxFailed)
    {
        var tallies = new List<ChecksumTally>
        {
            new() { Name = FrameCrc, Covers = ChecksumCoverage.Header, Stored = stored, Checked = checkedCount, Failed = failed },
        };
        if (pro is not null)
        {
            tallies.Add(new ChecksumTally { Name = SbrCrc, Covers = ChecksumCoverage.CodedData, Stored = pro.Tally.CrcStored, Checked = pro.Tally.CrcStored, Failed = pro.Tally.CrcFailed });
        }

        if (surrounds.Count > 0)
        {
            // A failed element of the Info frame counts with those of the frames.
            long failedInfo = surrounds.Count(s => s.IsInfoElementFailed);
            long checkedElements = surrounds.Sum(s => (long)(s.Verified + s.Failed + s.Headers.Count)) + failedInfo;
            tallies.Add(new ChecksumTally
            {
                Name = SurroundCrc,
                Covers = ChecksumCoverage.CodedData,
                Stored = checkedElements + surrounds.Sum(s => (long)s.BadLength),
                Checked = checkedElements,
                Failed = surrounds.Sum(s => (long)s.Failed) + failedInfo,
            });
        }

        if (vbrxStored > 0)
        {
            tallies.Add(new ChecksumTally { Name = VbrxCrc, Covers = ChecksumCoverage.Header, Stored = vbrxStored, Checked = vbrxStored, Failed = vbrxFailed });
        }

        if (lossless is not null)
        {
            tallies.Add(lossless);
        }

        return [.. tallies];
    }
}
