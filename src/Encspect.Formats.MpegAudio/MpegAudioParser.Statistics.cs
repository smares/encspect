using System.Globalization;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio;

// Statistics of each region's audio frames, and how they compare with what a VBR header claims.
// They count complete audio frames: not a frame that holds a VBR header, not a truncated last
// frame. Time runs on a clock of 1/14,112,000 s, ffmpeg's time base for MP3, which every MPEG
// sample rate divides, so frames of different sample rates add up exactly; figures are rounded
// half to even, as mp3guessenc's printf rounds them.
public sealed partial class MpegAudioParser
{
    private const long Clock = 14_112_000;

    private static void AddStatistics(StreamState state)
    {
        foreach (RegionState region in state.Regions)
        {
            region.Statistics = Statistics(state, region);
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        for (int i = 0; i < frames.Count; i++)
        {
            state.CheckCancellation(i);
            if (frames[i].IsVbrHeader)
            {
                CheckHeaderCounts(state, i);
            }
        }
    }

    private static Node? Statistics(StreamState state, RegionState region)
    {
        if (region.AudioFrames == 0)
        {
            return null;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        int end = region.End ?? frames.Count;
        long ticks = 0;
        long bits = 0;
        long samples = 0;
        long lost = 0;
        long lostTicks = 0;
        long cutStart = long.MaxValue;
        long cutEnd = 0;
        bool hasSideInfo = true;
        int maximumFill = 0;
        long fillSum = 0;
        int fillFrames = 0;
        int crcVerified = 0;
        int crcFailed = 0;
        int free = 0;
        long freeBits = 0;
        long freeTicks = 0;
        var fixedRates = new SortedDictionary<int, int>();
        Mp3ProScan? pro = SbrOf(region) is { IsMp3Pro: true } scan ? scan : null;
        for (int i = region.First; i < end; i++)
        {
            state.CheckCancellation(i - region.First);
            ref readonly Entry frame = ref frames[i];
            if (IsCut(frame))
            {
                // A frame cut by the end of the data or the next frame declares its samples (Samples and Lost Samples), but its bytes are no
                // audio frame's, so the frame count and the bitrates leave it out.
                samples += frame.Parsed.Samples;
                lost += frame.Parsed.Samples;
                lostTicks += Ticks(frame);
                cutStart = Math.Min(cutStart, frame.Offset);
                cutEnd = Math.Max(cutEnd, frame.End);
            }

            if (!IsAudio(frame))
            {
                continue;
            }

            var header = frame.Parsed;
            if (frame.IsUnreadable || IsSbrLost(pro, i))
            {
                // Its samples and ticks are the audio's below; they are lost besides.
                lost += header.Samples;
            }

            ticks += Ticks(frame);
            bits += frame.Length * 8;
            samples += header.Samples;
            hasSideInfo &= frame.HasSideInfo;
            region.Tally.AddFigure(FigureOf(state.Build, frame, header));
            maximumFill = Math.Max(maximumFill, frame.ReservoirFill);
            fillSum += frame.ReservoirFill;
            fillFrames++;
            if (frame is { Crc: >= 0, ComputedCrc: >= 0 })
            {
                if (frame.Crc == frame.ComputedCrc)
                {
                    crcVerified++;
                }
                else
                {
                    crcFailed++;
                }
            }

            if (BitrateOf(frame) is { } kbps)
            {
                fixedRates[kbps] = fixedRates.GetValueOrDefault(kbps) + 1;
            }
            else
            {
                free++;
                freeBits += frame.Length * 8;
                freeTicks += Ticks(frame);
            }
        }

        int sampleRate = frames[FirstFrame(frames, region)].Parsed.SampleRate;
        if (SbrOf(region) is { IsMp3Pro: true } || PlusVOf(region) is { IsDoubled: true })
        {
            // The output of an MP3+V decoder of a half-rate stream and of an mp3PRO decoder has twice the core's rate and so twice its samples (docs/design/mp3pro.md, "Rate and samples in the report").
            samples *= 2;
            lost *= 2;
            sampleRate *= 2;
        }

        int audio = region.AudioFrames;
        long start = Math.Min(region.AudioStart, cutStart);
        long length = Math.Max(region.AudioEnd, cutEnd) - start;
        Node node = new("Statistics", start, length, $"{FramesText(audio)}, {DurationText(ticks + lostTicks)}") { Kind = NodeKind.Statistics, Description = Explain.Statistics };
        Add("Frames", NodeValue.Integer(audio), Explain.StatFrames);
        Add("Samples", NodeValue.Integer(samples), Explain.StatSamples);
        if (lost > 0)
        {
            // The Statistics node reaches over the cut frames' bytes, so this one covers the units it counts.
            Add("Lost Samples", StreamInfo.LostSamplesValue(lost, samples, sampleRate, null), StreamInfo.LostSamplesDescription, Topics.SamplesAndLostSamples);
        }

        Add("Duration", Duration(ticks + lostTicks), Explain.StatDuration);

        // Free format, without a bitrate, sorts last.
        var counts = fixedRates.Select(r => ((int?)r.Key, r.Value)).ToList();
        if (free > 0)
        {
            counts.Add((null, free));
        }

        Add("Bitrate Mode", audio == 1 ? "unknown" : counts.Count > 1 ? "variable" : "constant", Explain.BitrateMode, Topics.BitrateModes);
        // A DCC-Studio record leaves out the padding slot of a frame that had one, so the frames' own bytes understate the stream's rate at 44.1 kHz; it is the header's.
        Add("Average Bitrate", state.Build.AreRecords
            ? NodeValue.Decimal(DccBitrate, 1, "kbps")
            : NodeValue.Decimal(RoundHalfEven((Int128)bits * Clock * 10, (Int128)ticks * 1000) / 10.0, 1, "kbps"), state.Build.AreRecords ? Explain.DccAverageBitrate : Explain.AverageBitrate);
        if (fixedRates.Count > 0)
        {
            Add("Minimum Bitrate", NodeValue.Integer(fixedRates.Keys.First(), "kbps"), Explain.MinimumBitrate);
            Add("Maximum Bitrate", NodeValue.Integer(fixedRates.Keys.Last(), "kbps"), Explain.MaximumBitrate);
        }

        if (crcVerified + crcFailed > 0)
        {
            Add("Verified Frame Checksums", NodeValue.Integer(crcVerified, "frames", "frame"), Explain.StatFrameChecksums, Topics.Crc);
            if (crcFailed > 0)
            {
                Add("Failed Frame Checksums", NodeValue.Integer(crcFailed, "frames", "frame"), Explain.StatFrameChecksumsFailed, Topics.Crc);
            }
        }

        region.Distribution = Add("Bitrate Distribution", NodeValue.Integer(counts.Count, "bitrates", "bitrate"), Explain.Distribution, Topics.BitrateModes);
        foreach ((int? rate, int count) in counts)
        {
            long tenths = RoundHalfEven(count * 1000L, audio);
            Node entry = region.Distribution.Add(rate is { } kbps ? $"{Number(kbps)} kbps" : $"free ({Number(RoundHalfEven((Int128)freeBits * Clock, (Int128)freeTicks * 1000))} kbps)", start, length,
                $"{FramesText(count)} ({TenthsText(tenths)}%)", Explain.DistributionEntry);
            AddFrameSizes(entry, region.Tally, rate);
        }

        // The bitrate and reservoir fill over time are series of the stream (AddStreams), which
        // the text tree shows after these nodes.
        if (hasSideInfo)
        {
            region.MaximumFill = Add("Maximum Reservoir Fill", NodeValue.Integer(maximumFill, "bytes"), Explain.MaximumFill, Topics.BitReservoir);
            Add("Average Reservoir Fill", NodeValue.Decimal(RoundHalfEven((Int128)fillSum * 10, fillFrames) / 10.0, 1, "bytes"), Explain.AverageFill, Topics.BitReservoir);
        }

        AddTally(node, region, start, length, bits / 8, ticks);
        AddExtensionStatistics(node, state, region, start, length, ticks);
        if (region.Surrounds.Count > 0)
        {
            SurroundRecord first = region.Surrounds[0].Records[0];
            int rate = state.Build.Frames[first.Frame].Parsed.SampleRate;
            int backDelay = state.Feed.IsDecodedAsSurround(first.Frame) ? (int)(0.027 * rate) : 0;
            AddSurroundStatistics(node, region, region.Surrounds, start, length, ticks, bits, backDelay);
        }

        if (SbrOf(region) is { } sbrScan)
        {
            AddSbrStatistics(node, region, sbrScan, start, length, ticks, bits);
        }

        if (PlusVOf(region) is { } plusVScan)
        {
            AddPlusVStatistics(node, region, plusVScan, start, length, ticks, bits);
        }

        Node? lameGapless = null;
        (long Delay, long Padding)? lame = null;

        // Each header's figures cover the frames it describes; where those are not all of the
        // region's (files were joined), the node says which.
        int firstFrame = FirstFrame(frames, region);
        for (int i = region.First; i < end; i++)
        {
            if (frames[i].IsVbrHeader)
            {
                AddHeaderComparison(i);
            }
        }

        // The gapless figures an ID3v2 tag's iTunSMPB comment states, for the first region of audio, named as the MP4 parser names them and in the
        // node the LAME tag's figures are in.
        if (state.Context?.GaplessClaims.FirstOrDefault() is { } claim && state.Regions.FirstOrDefault(r => r.AudioFrames > 0) == region)
        {
            lameGapless ??= node.Add(new Node("Gapless", start, length) { Description = Explain.Gapless, Topic = Topics.GaplessPlayback });
            lameGapless.Add("Encoder Delay (iTunSMPB)", lameGapless.Offset, lameGapless.Length, NodeValue.Integer(claim.Delay, "samples"), Explain.SmpbDelay);
            lameGapless.Add("Samples (iTunSMPB)", lameGapless.Offset, lameGapless.Length, NodeValue.Integer(claim.Samples, "samples"), Explain.SmpbSamples);
            lameGapless.Add("Encoder Padding (iTunSMPB)", lameGapless.Offset, lameGapless.Length, NodeValue.Integer(claim.Padding, "samples"), Explain.SmpbPadding);
            long sum = claim.Delay + claim.Samples + claim.Padding;
            if (sum != samples)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.itunsmpb-total", lameGapless, _ =>
                    $"The iTunSMPB comment at {state.Findings.At(claim.Source.Offset)} gives an encoder delay, samples and padding that add up to {Number(sum)}, but the frames of the region hold {Number(samples)} samples.");
            }

            if (lame is { } tag && (tag.Delay != claim.Delay || tag.Padding != claim.Padding))
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.gapless-disagree", lameGapless, _ =>
                    $"The LAME tag gives an encoder delay of {Number(tag.Delay)} and a padding of {Number(tag.Padding)}, but the iTunSMPB comment at {state.Findings.At(claim.Source.Offset)} gives an encoder delay of {Number(claim.Delay)} and a padding of {Number(claim.Padding)}; players that read one or the other play different samples.");
            }
        }

        return node;

        Node Add(string name, NodeValue value, string description, string? topic = null) => node.Add(name, start, length, value, description, topic);

        void AddHeaderComparison(int index)
        {
            Entry frame = frames[index];
            VbrHeader header = ReadVbrHeader(state.Build, frame);
            Coverage covered = Covered(state, index);
            (int inside, long from, long span) = AudioIn(state, region, covered);
            if (inside == 0)
            {
                (from, span) = (node.Offset, node.Length);
            }

            string? scope = index == firstFrame && inside == audio ? null
                : $"{FramesText(covered.Frames)} after the {header.Type} header at {state.Findings.At(frame.Offset)}";
            Node? counts = header.FrameCount is null && header.ByteCount is null ? null
                : node.Add(new Node("VBR Header", from, span, scope) { Description = Explain.HeaderCounts, Topic = Topics.XingHeader });
            if (header.FrameCount is { } claimedFrames)
            {
                counts!.Add("Claimed Frames", from, span, NodeValue.Integer(claimedFrames), Explain.ClaimedFrames);
                counts.Add("Counted Frames", from, span, NodeValue.Integer(covered.Frames), Explain.CountedFrames);
            }

            if (header.ByteCount is { } claimedBytes)
            {
                counts!.Add("Claimed Bytes", from, span, NodeValue.Integer(claimedBytes), Explain.ClaimedBytes);
                counts.Add("Counted Bytes", from, span, NodeValue.Integer(frame.Length + covered.Bytes), Explain.CountedBytes);
            }

            if (header.HasLameTag && (!header.HasVbrx || header.IsVbrxBlockValid))
            {
                Node gapless = node.Add(new Node("Gapless", from, span, scope) { Description = Explain.Gapless, Topic = Topics.GaplessPlayback });
                if (lameGapless is null)
                {
                    lameGapless = gapless;
                    lame = (header.EncoderDelay, header.EncoderPadding);
                }

                // A VBRX counts the core's samples; an mp3PRO decoder outputs twice as many, so the figures are given in the stream's own.
                bool isVbrx = header.HasVbrx;
                long factor = (isVbrx && pro is not null) || PlusVOf(region) is { IsDoubled: true } ? 2 : 1;
                bool isExact = isVbrx && VbrxConsistent(header, covered);
                (string delayText, string paddingText, string countText) = !isVbrx && factor == 2 ? (Explain.PlusVEncoderDelay, Explain.PlusVEncoderPadding, Explain.GaplessSamples)
                    : !isVbrx ? (Explain.EncoderDelay, Explain.EncoderPadding, Explain.GaplessSamples)
                    : factor == 2 ? (Explain.VbrxGaplessDelayPro, Explain.VbrxGaplessPaddingPro, isExact ? Explain.VbrxGaplessSamplesProExact : Explain.VbrxGaplessSamplesPro)
                    : (Explain.VbrxGaplessDelayCore, Explain.VbrxGaplessPaddingCore, isExact ? Explain.VbrxGaplessSamplesCore : Explain.VbrxGaplessSamplesCoreDerived);
                gapless.Add("Encoder Delay", from, span, NodeValue.Integer(header.EncoderDelay * factor, "samples"), delayText);
                gapless.Add("Encoder Padding", from, span, NodeValue.Integer(header.EncoderPadding * factor, "samples"), paddingText);
                long count = isExact && factor == 2 ? (long)header.VbrxSamples : (covered.Samples - header.EncoderDelay - header.EncoderPadding) * factor;
                if (count >= 0)
                {
                    gapless.Add("Sample Count", from, span, NodeValue.Integer(count), countText);
                    gapless.Add("Duration", from, span, Duration(count * (Clock / (frame.Parsed.SampleRate * factor))), Explain.GaplessDuration);
                }

                if (isExact)
                {
                    gapless.Add("Original Length", from, span, NodeValue.Integer((long)header.VbrxSamples, "samples"), Explain.VbrxOriginalLength);
                    gapless.Add("Sample Rate", from, span, NodeValue.Integer(frame.Parsed.SampleRate * 2, "Hz"), Explain.VbrxOriginalRate);
                }
            }
        }
    }

    // Xing's and Fraunhofer's encoders count the header's own frame, LAME does not; byte counts
    // include it, and LAME's leave out what is not its own, such as a tag added between frames.
    // A truncated last frame was written whole, so it counts.
    private static void CheckHeaderCounts(StreamState state, int index)
    {
        FindingCollector findings = state.Findings;
        Entry frame = state.Build.Frames[index];
        VbrHeader header = ReadVbrHeader(state.Build, frame);
        Coverage covered = Covered(state, index);
        long position = frame.Offset;
        Node node = FindingNode(frame);
        if (header.FrameCount is { } claimedFrames && claimedFrames != covered.Frames && claimedFrames != covered.Frames + 1)
        {
            findings.Add(Severity.Warning, "mpeg-audio.vbr-frame-count-mismatch", node, count =>
                $"The {header.Type} header of {Frames(count)} claims a frame count the stream after it does not have, the first at {state.Findings.At(position)}: {Number(claimedFrames)} claimed, {Number(covered.Frames)} counted.");
        }

        // The LAME tag's delay and padding count from the frames after its own, so a count that
        // includes the header (LAME 3.94 beta 1 writes one) moves the end of the music by a frame.
        if (header.HasLameTag && !header.HasVbrx && header.FrameCount is { } counted && counted == covered.Frames + 1 && covered.Frames > 0)
        {
            int frameSamples = new MpegHeader(state.Build.Frames[covered.FirstFrame].Header).Samples;
            findings.Add(Severity.Warning, "mpeg-audio.vbr-frame-count-includes-header", node, count =>
                $"The Xing header of {Frames(count)} counts its own frame, though the LAME tag after it counts its delay and padding from the frames that follow; decoders that take the length from the count, such as ffmpeg and mpg123, play {Number(frameSamples)} samples more than were encoded. The first at {state.Findings.At(position)}.");
        }

        long bytes = frame.Length + covered.Bytes;
        if (header.ByteCount is { } claimedBytes && claimedBytes != bytes && claimedBytes != bytes - frame.Length)
        {
            findings.Add(Severity.Warning, "mpeg-audio.vbr-byte-count-mismatch", node, count =>
                $"The {header.Type} header of {Frames(count)} claims a byte count the stream after it does not have, the first at {state.Findings.At(position)}: {Number(claimedBytes)} claimed, {Number(bytes)} counted.");
        }

        long samples = covered.Samples;
        if (header.IsVbrxValid)
        {
            if (!VbrxConsistent(header, covered))
            {
                ulong stored = header.VbrxSamples;
                int delay = header.EncoderDelay;
                int padding = header.EncoderPadding;
                findings.Add(Severity.Warning, "mpeg-audio.vbrx-sample-count-mismatch", node, count =>
                    $"The VBRX header of {Frames(count)} gives {stored.ToString(CultureInfo.InvariantCulture)} source samples, a delay of {Number(delay)} and a padding of {Number(padding)}, which do not add up to the {Number(samples)} samples of the frames after it (half the source samples, rounded up, plus delay and padding), so its sample count is not used; the first at {state.Findings.At(position)}.");
            }
            else if (header.EncoderDelay != 1057 || header.EncoderPadding < 529)
            {
                int delay = header.EncoderDelay;
                int padding = header.EncoderPadding;
                findings.Add(Severity.Info, "mpeg-audio.vbrx-gapless-unusual", node, count =>
                    $"The VBRX header of {Frames(count)} gives a delay of {Number(delay)} and a padding of {Number(padding)}, where its specification documents a delay of 1057 and a padding of at least 529; the values are used as stored. The first at {state.Findings.At(position)}.");
            }
        }

        if (header.HasLameTag && !header.HasVbrx && header.EncoderDelay + header.EncoderPadding > samples)
        {
            findings.Add(Severity.Warning, "mpeg-audio.gapless-exceeds-stream", node, count =>
                $"The LAME tag of {Frames(count)} gives an encoder delay and padding of {Counts.Of(header.EncoderDelay + header.EncoderPadding, "sample", "samples")}, more than the {Number(samples)} of the stream after it; the first at {state.Findings.At(position)}.");
        }
    }

    // VBRX: half the source samples, rounded up, plus delay and padding make the samples of the frames after the header (the core's, 576 per frame).
    private static bool VbrxConsistent(VbrHeader header, Coverage covered) =>
        header.IsVbrxValid && covered.Frames > 0 && (long)((header.VbrxSamples / 2) + (header.VbrxSamples & 1)) + header.EncoderDelay + header.EncoderPadding == covered.Samples;

    // Whether the stream after a VBR header holds less than the header claims: its last frame is
    // truncated, or the counts are more than the frames and bytes there.
    private static bool IsCutShort(in Entry frame, VbrHeader header, Coverage covered) =>
        covered.HasTruncated || header.FrameCount > covered.Frames + 1 || header.ByteCount > frame.Length + covered.Bytes;

    // The frames a VBR header describes: from its frame to the end of its stream, the next VBR
    // header or a change of version, layer or sample rate, across gaps and tags. Each header's
    // frames end where the next header's start, so finding them all reads every record once.
    private static Coverage Covered(StreamState state, int index)
    {
        if (state.Coverages.TryGetValue(index, out Coverage known))
        {
            return known;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        var header = frames[index].Parsed;
        int count = 0;
        long bytes = 0;
        long samples = 0;
        bool hasTruncated = false;
        int first = -1;
        int last = index;
        for (int i = index + 1; i < frames.Count; i++)
        {
            state.CheckCancellation(i - index);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap)
            {
                continue;
            }

            var next = frame.Parsed;
            if (frame.IsVbrHeader || next.VersionBits != header.VersionBits || next.Layer != header.Layer
                || next.SampleRateIndex != header.SampleRateIndex)
            {
                break;
            }

            first = first < 0 ? i : first;
            last = i;
            count++;
            bytes += frame.Length;
            samples += next.Samples;
            hasTruncated |= frame.IsTruncated;
        }

        return state.Coverages[index] = new Coverage(first, last + 1, count, bytes, samples, hasTruncated);
    }

    // How many of a region's complete audio frames a header describes, and the bytes from the first
    // to the last of them.
    private static (int Frames, long Offset, long Length) AudioIn(StreamState state, RegionState region, Coverage covered)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        int count = 0;
        long start = 0;
        long end = 0;
        for (int i = Math.Max(covered.FirstFrame, region.First); covered.Frames > 0 && i < Math.Min(covered.End, region.End ?? frames.Count); i++)
        {
            ref readonly Entry frame = ref frames[i];
            if (IsAudio(frame))
            {
                start = count == 0 ? frame.Offset : start;
                end = frame.End;
                count++;
            }
        }

        return (count, start, end - start);
    }

    // The index of a region's first frame.
    private static int FirstFrame(ChunkedList<Entry> frames, RegionState region)
    {
        int i = region.First;
        while (i < (region.End ?? frames.Count) && frames[i].IsGap)
        {
            i++;
        }

        return i;
    }

    private static VbrHeader ReadVbrHeader(BuildContext build, in Entry frame) =>
        VbrHeader.TryRead(build.Store.Span(frame.Data, frame.DataLength).ToArray(), frame.Parsed)!;

    // The frames a VBR header describes: the records FirstFrame to End, gaps among them not
    // counted; FirstFrame is -1 where there are none.
    private readonly record struct Coverage(int FirstFrame, int End, int Frames, long Bytes, long Samples, bool HasTruncated);

    private static bool IsCut(in Entry entry) => !entry.IsGap && !entry.IsVbrHeader && entry.IsTruncated;

    private static bool IsAudio(in Entry entry) => !entry.IsGap && !entry.IsVbrHeader && !entry.IsTruncated;

    private static int? BitrateOf(in Entry frame)
    {
        var header = frame.Parsed;
        return header.IsFreeFormat ? null : header.Bitrate;
    }

    // The bitrate a free-format frame's length gives: its bytes over its duration, padding included (ISO/IEC 11172-3 2.4.2.3 turned around).
    private static double ComputedBitrate(in Entry frame, MpegHeader header) => frame.Length * 8.0 * header.SampleRate / header.Samples / 1000;

    private static long Ticks(in Entry frame)
    {
        var header = frame.Parsed;
        return header.Samples * (Clock / header.SampleRate);
    }

    // For a non-negative numerator and a positive denominator.
    private static long RoundHalfEven(Int128 numerator, Int128 denominator)
    {
        (Int128 quotient, Int128 rest) = Int128.DivRem(numerator, denominator);
        if (rest * 2 > denominator || (rest * 2 == denominator && quotient % 2 != 0))
        {
            quotient++;
        }

        return (long)quotient;
    }

    private static string DurationText(long ticks) => Duration(ticks).ToString();

    // In seconds, rounded half to even to the millisecond.
    private static NodeValue Duration(long ticks) => NodeValue.Decimal(RoundHalfEven((Int128)ticks * 1000, Clock) / 1000.0, 3, "s");

    private static string TenthsText(long tenths) => $"{Number(tenths / 10)}.{Number(tenths % 10)}";

    private static string FramesText(int count) => count == 1 ? "1 frame" : $"{Number(count)} frames";

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
