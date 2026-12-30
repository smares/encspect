using System.Collections;
using System.Globalization;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// The lossless frames of mp3HD (docs/design/mp3hd.md): each read beside its MP3 frame, whose lines the parser computes to compare the checks, then the decision
// whether the data belong to the stream.
public sealed partial class MpegAudioParser
{
    internal const string LosslessCheck = "lossless granule check";

    // The delay of the transforms, in samples at the start of the decoder's output.
    private const long Mp3HdDelay = 961;

    // How many granules past the last MP3 frame's are read at most: the encoder's files have no more than a few, and the count they follow from is only stated.
    private const long MaxGranulesPastMp3 = 16;

    // What a stream's lossless data gave, for its verification and series.
    private sealed class Mp3HdStream(int firstFrame)
    {
        public int FirstFrame => firstFrame;

        public ChunkedList<Mp3HdFrame> Frames { get; } = new();

        public ChunkedList<Mp3HdPlace> Places { get; } = new();

        public Mp3HdFrameNodes Nodes { get; set; } = null!;

        // What the decoder is fed from.
        public TagPayload Payload { get; init; } = null!;

        public Mp3HdData Data { get; init; } = null!;

        public List<int> Audio { get; init; } = [];

        // The first of them that is there.
        public int HeadFrame => Audio.FindIndex(i => i >= 0) is var at and >= 0 ? Audio[at] : FirstFrame;

        public Node? SizeNode { get; set; }

        public Node? StereoNode { get; set; }

        public Node? FramesNode { get; set; }

        public Node? RatioNode { get; set; }

        public double AverageKbps { get; set; }

        // Whether "Lossless Stereo Coding" counts a granule that is not left/right.
        public bool CodesTogether { get; set; }

        // The MP3 lines past the last MP3 frame are zero, as the encoder took them. False where the MP3 stream is cut, or the header wants more than it can have
        // left out: the granules there have no lines, and their samples are lost.
        public bool IsWhole { get; set; }

        // Where numbers must be proven, per number of an MP3 frame whether it is: its unit's lines and residual are then known to go together.
        public BitArray? Proven { get; set; }

        // The units' own bitrates, MP3 and lossless frame together, are not all the same.
        public bool IsVbr { get; set; }

        // The lossless frames that have an MP3 frame: those the series place, and so those the tally counts.
        public int Paired { get; set; }

        public long Stored { get; set; }

        public long Checked { get; set; }

        public long Failed { get; set; }

        public ChecksumTally Tally => new() { Name = LosslessCheck, Covers = ChecksumCoverage.CodedData, Stored = Stored, Checked = Checked, Failed = Failed };
    }

    // The MP3 frames of the first stream as the lossless frames take them, in file order, and the lines of the one asked for. The first one has no lossless frame.
    private sealed class Mp3HdMp3Frames(StreamState state, List<int> frames, int channels)
    {
        private readonly int[] _planes = new int[2 * LentLayout.PerChannel];
        private readonly int[] _counts = new int[4];
        private readonly GranuleSyntax[] _granules = new GranuleSyntax[4];
        private readonly Mp3HdLines _lines = new();
        private int _computed = -1;

        // The positions a damaged frame wrote are as unknown as a missing one's.
        public void Lose() => _computed = -2;

        // Whether the lines of the last frame computed took an intensity stereo position from before missing frames.
        public bool ReadStalePosition => _lines.HasReadStale;

        public Mp3HdFrameLines Result { get; } = new();

        // The frame last computed has Huffman data that show damage: values past their part of the main data, or a table that does not exist.
        public bool IsDamaged { get; private set; }

        public int Count => frames.Count;

        // Computes the lines of the frame, which must be asked for in order, since intensity stereo positions carry over. False where they are not there.
        public bool TryCompute(int index)
        {
            Result.Clear();
            IsDamaged = false;
            if (frames[index] < 0)
            {
                return false;
            }

            // Intensity stereo positions carry over, so frames missing before this one leave them unknown.
            if ((index != _computed && index != _computed + 1) || (frames[index] > 0 && state.Build.Frames[frames[index] - 1].IsGap))
            {
                _lines.Lose();
            }

            _lines.ClearStaleRead();
            ref readonly Entry entry = ref state.Build.Frames[frames[index]];
            MpegHeader header = entry.Parsed;
            bool isDamaged = false;
            if ((header.IsMono ? 1 : 2) != channels || !state.Feed.TryWalk(state, entry, header, _planes, _counts, _granules, out isDamaged))
            {
                return false;
            }

            IsDamaged = isDamaged || UsesUndefinedTable(_granules.AsSpan(0, 2 * channels));

            Span<Mp3HdLines.Channel> pair = stackalloc Mp3HdLines.Channel[2];
            for (int gr = 0; gr < 2; gr++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int at = (gr * channels) + ch;
                    ReadOnlySpan<int> block = _planes.AsSpan((ch * LentLayout.PerChannel) + (gr * LentLayout.GranuleStride), LentLayout.GranuleStride);
                    int n = Mp3HdLines.Dequantize(_granules[at], block[..LentLayout.Values], block.Slice(LentLayout.ScalefactorOffset, LentLayout.Scalefactors), _counts[at], Result.Lines[(gr * 2) + ch]);
                    pair[ch] = new Mp3HdLines.Channel(_granules[at], n);
                    Result.BlockTypes[(gr * 2) + ch] = _granules[at].BlockType;
                    Result.Counts[(gr * 2) + ch] = n;
                }

                if (channels == 2)
                {
                    ReadOnlySpan<int> right = _planes.AsSpan(LentLayout.PerChannel + (gr * LentLayout.GranuleStride), LentLayout.GranuleStride);
                    if (!_lines.ApplyStereo(header.ChannelModeBits, header.ModeExtension, pair[0], pair[1], right[..LentLayout.Values],
                        right.Slice(LentLayout.ScalefactorOffset, LentLayout.Scalefactors), Result.Lines[gr * 2], Result.Lines[(gr * 2) + 1]))
                    {
                        return false;
                    }

                    if (header.ChannelModeBits == 1)
                    {
                        Result.Counts[gr * 2] = Result.Counts[(gr * 2) + 1] = Math.Max(Result.Counts[gr * 2], Result.Counts[(gr * 2) + 1]);
                    }
                }

                for (int ch = 0; ch < channels; ch++)
                {
                    Reorder(_granules[(gr * channels) + ch], Result.Lines[(gr * 2) + ch]);
                }
            }

            Result.Summarize();
            _computed = index;
            return true;
        }
    }

    private static bool UsesUndefinedTable(ReadOnlySpan<GranuleSyntax> granules)
    {
        foreach (GranuleSyntax granule in granules)
        {
            if (granule.Table0 is 4 or 14 || granule.Table1 is 4 or 14 || granule.Table2 is 4 or 14)
            {
                return true;
            }
        }

        return false;
    }

    // The lines of short blocks come band by band, each window after window: they go to line 3 start + 3k + window of their band.
    private static void Reorder(in GranuleSyntax granule, int[] lines)
    {
        if (granule.BlockType != Layer3Syntax.ShortBlockType)
        {
            return;
        }

        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(granule);
        int start = 0;
        int entry = 0;
        for (; entry < granule.LongBandCount; entry++)
        {
            start += widths[entry];
        }

        Span<int> band = stackalloc int[3 * 256];
        for (; entry + 2 < widths.Length && widths[entry] != 0; entry += 3)
        {
            int width = widths[entry];
            if (start + (3 * width) > lines.Length)
            {
                break;
            }

            Span<int> at = lines.AsSpan(start, 3 * width);
            at.CopyTo(band);
            for (int window = 0; window < 3; window++)
            {
                for (int k = 0; k < width; k++)
                {
                    at[(3 * k) + window] = band[(window * width) + k];
                }
            }

            start += 3 * width;
        }
    }

    // The frames of the stream that starts at first, in file order, without information frames; FollowsGap where bytes that are no frames come before the frame.
    private static IEnumerable<(int Index, bool FollowsGap)> StreamAudioFrames(StreamState state, int first)
    {
        MpegHeader header = state.Build.Frames[first].Parsed;
        bool followsGap = false;
        for (int i = first; i < state.Build.Frames.Count; i++)
        {
            state.CheckCancellation(i);
            Entry frame = state.Build.Frames[i];
            if (frame.IsGap)
            {
                followsGap = true;
                continue;
            }

            if (!header.IsSameStream(frame.Parsed))
            {
                yield break;
            }

            if (!frame.IsVbrHeader)
            {
                yield return (i, followsGap);
                followsGap = false;
            }
        }
    }

    // Those frames, each at the number that the table's places or the distance give it: -1 where the frame of a number is lost. A frame's number says which lossless
    // frame goes with it, so after bytes that are no frames it must be found again (docs/design/mp3hd.md, "Finding the place again").
    private static List<int> AudioFramesOf(StreamState state, int first, FrameAccessTable? table)
    {
        var audio = new List<int>();
        var run = new List<int>();
        bool isAfterGap = false;
        // The number after the last frame that has one, carried along so that no run walks back over the lost ones.
        int known = 0;
        int read = 0;
        foreach ((int i, bool followsGap) in StreamAudioFrames(state, first))
        {
            state.CheckCancellation(read++);
            // Also a gap before the first run, after the information frame: the frames lost there have their numbers.
            if (followsGap)
            {
                if (run.Count > 0)
                {
                    PlaceRun(state, first, table, audio, run, isAfterGap, ref known);
                    run.Clear();
                }

                isAfterGap = true;
            }

            run.Add(i);
        }

        if (run.Count > 0)
        {
            PlaceRun(state, first, table, audio, run, isAfterGap, ref known);
        }

        return audio;
    }

    // Appends a run of frames without a break. After a break its number comes from a frame of the run that lies where the table has a group start, counted back;
    // else, where the stream has one bitrate, from the distance to the frame before the break. Where neither is there, the run's frames are lost.
    private static void PlaceRun(StreamState state, int first, FrameAccessTable? table, List<int> audio, List<int> run, bool isAfterGap, ref int known)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        if (!isAfterGap)
        {
            audio.AddRange(run);
            known = audio.Count;
            return;
        }

        long number = -1;
        if (table is { FramesPerEntry: > 0, Mp3Width: > 1 })
        {
            long start = frames[first].End;
            int at = 0;
            for (int entry = 0; entry < table.Mp3Entries.Count && number < 0; entry++)
            {
                start += table.Mp3Entries[entry];
                while (at < run.Count && frames[run[at]].Offset < start)
                {
                    at++;
                }

                if (at < run.Count && frames[run[at]].Offset == start)
                {
                    number = ((entry + 1) * table.FramesPerEntry) - at;
                }
            }
        }

        // Counted from the last frame that has a number, or else from the information frame.
        ref readonly Entry before = ref frames[known > 0 ? audio[known - 1] : first];
        long distance = frames[run[0]].Offset - before.End;
        if (number < 0)
        {
            MpegHeader header = before.Parsed;
            if (header.Bitrate > 0 && header.Bitrate == frames[run[0]].Parsed.Bitrate)
            {
                double length = 144.0 * header.Bitrate * 1000 / header.SampleRate;
                number = known + (long)Math.Floor((distance / length) + 0.5);
            }
        }

        // A number that does not fit the frames before, or lies further on than the gap's bytes could hold, is none.
        if (number < audio.Count || number - known > distance / 24)
        {
            for (int i = 0; i < run.Count; i++)
            {
                audio.Add(-1);
            }

            return;
        }

        while (audio.Count < number)
        {
            audio.Add(-1);
        }

        audio.AddRange(run);
        known = audio.Count;
    }

    // One reading of the lossless frames beside the MP3 frames at these numbers.
    private sealed record Mp3HdPass(Mp3HdStream Result, Mp3HdReading Reading, Mp3HdMp3Frames Mp3, long Position, bool IsCut, bool IsUnreadable, long Wanted, long Cap, long Needed);

    // frameCount is the number of MP3 frames the stream had, where the sample count gives it (docs/design/mp3hd.md, section 11); null where the sizes say it.
    private static Mp3HdPass ReadPass(StreamState state, ParseContext context, int first, TagPayload payload, Mp3HdData data, List<int> audio, long? frameCount)
    {
        var result = new Mp3HdStream(first) { Payload = payload, Data = data, Audio = audio };
        MpegHeader head = state.Build.Frames[result.HeadFrame].Parsed;
        int channels = head.IsMono ? 1 : 2;
        result.Nodes = new Mp3HdFrameNodes(result.Frames, result.Places, channels, data.StereoModeWidth);
        var mp3 = new Mp3HdMp3Frames(state, audio, channels);
        long end = data.FrameDataStart + data.FrameDataLength;
        var reader = new Mp3HdFrameReader(new Mp3HdBitReader(payload, end, data.IsStuffed), channels, data.StereoModeWidth, end);

        // The granules the header's sample count needs after the delay. mp3HD encoder 1.5.0 writes exactly these: where they pass the last MP3 frame, the lines
        // of the lossless frames after it are zero, and the last may hold one granule.
        long wanted = data.SampleCount is { } samples and > 0
            ? samples <= (long)int.MaxValue * 576 ? (Mp3HdDelay + samples + 575) / 576 : long.MaxValue
            : 0;
        // Past the last MP3 frame the lines are zero only where the stream is whole. In a cut stream they are not known: nothing there is compared or restored, and
        // the lossless frames are read to the end of the audio, so that the samples lost are counted. In any other stream the reading stops a little past the MP3.
        bool isCut = IsCutStream(state, first, data, audio, frameCount);
        long cap = isCut ? long.MaxValue : (2L * (mp3.Count - 1)) + MaxGranulesPastMp3;
        long needed = Math.Min(wanted, cap);
        bool isWhole = !isCut && wanted <= cap;
        result.IsWhole = isWhole;
        var reading = new Mp3HdReading(payload, data, mp3, result, end);
        long position = data.FrameDataStart;
        bool isUnreadable = false;
        _ = mp3.TryCompute(0);
        while (position < end && (result.Frames.Count < mp3.Count - 1 || reading.Granules < needed))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            int index = result.Frames.Count;
            reading.CheckPlace(ref position, index);
            Mp3HdFrameLines? lines = null;
            if (index + 1 >= mp3.Count && isWhole)
            {
                mp3.Result.Clear();
                lines = mp3.Result;
            }
            else if (index + 1 < mp3.Count && mp3.TryCompute(index + 1))
            {
                lines = mp3.Result;
            }

            long comparedBefore = reading.Compared;
            long heldBefore = reading.Held;
            if (!reader.TryRead(position, lines, out Mp3HdFrame frame, ref reading.Compared, ref reading.Held))
            {
                (reading.Compared, reading.Held) = (comparedBefore, heldBefore);
                if (reading.TrySkip(ref position, index))
                {
                    continue;
                }

                isUnreadable = true;
                break;
            }

            reading.CheckGroup(index, position - data.FrameDataStart);
            reading.Add(frame);
            position += frame.Length;
        }

        return new(result, reading, mp3, position, isCut, isUnreadable, wanted, cap, needed);
    }

    // The last MP3 frame is cut, or frames are gone from the stream's end. A stream with a frame gone from its middle is not cut, which the numbers alone tell.
    private static bool IsCutStream(StreamState state, int first, Mp3HdData data, List<int> audio, long? frameCount)
    {
        // Where no frame has a number yet, the stream's last frame says the same.
        Entry last = state.Build.Frames[audio.FindLastIndex(i => i >= 0) is var at and >= 0 ? audio[at] : StreamAudioFrames(state, first).Last().Index];
        return last.IsTruncated || (frameCount is { } frames ? audio.Count < frames : data.Mp3Size > last.End - state.Build.Frames[first].Offset);
    }

    // Reads the lossless frames and compares their checks, over other numbers of the MP3 frames where those of the first reading do not hold. hasTableMismatch is
    // set where a table entry does not fit the frames read.
    private static void ReadLosslessFrames(StreamState state, ParseContext context, int first, TagPayload payload, Mp3HdData data, bool isMp3SizeOff, ref bool hasTableMismatch)
    {
        if (data.LayerNode is not { } layer)
        {
            return;
        }

        // The first reading gives no frame a number where bytes are lost before the first run and neither the table nor the distance says how many: the numbering below
        // then searches for them.
        List<int> audio = AudioFramesOf(state, first, data.Table);
        if (audio.Count == 0)
        {
            return;
        }

        Mp3HdPass pass = ReadPass(state, context, first, payload, data, audio, null);
        Mp3HdNumbers? numbers = NumberMp3HdFrames(state, first, data, isMp3SizeOff, audio, pass);
        if ((numbers?.Audio ?? audio).TrueForAll(i => i < 0))
        {
            context.AddFinding(Severity.Info, "mp3hd.not-decoded",
                "The mp3HD data cannot be placed beside the MP3 frames: after bytes that are not frames, neither the frame access table, the distance nor the granule checks give any frame its number. The file is analyzed as MP3.", layer);
            return;
        }

        if (numbers is not null)
        {
            if (!numbers.Audio.SequenceEqual(audio) || IsCutStream(state, first, data, audio, numbers.FrameCount) != pass.IsCut)
            {
                pass = ReadPass(state, context, first, payload, data, numbers.Audio, numbers.FrameCount);
                audio = numbers.Audio;
            }
        }

        (Mp3HdStream result, Mp3HdReading reading, Mp3HdMp3Frames mp3, long position, _, bool isUnreadable, long wanted, long cap, long needed) = pass;
        result.Proven = numbers?.Proven;
        MpegHeader head = state.Build.Frames[result.HeadFrame].Parsed;
        long end = data.FrameDataStart + data.FrameDataLength;
        bool isWhole = result.IsWhole;
        if (reading.TableMismatch is var (entry, index, sum, relative) && !hasTableMismatch && !data.IsTruncated)
        {
            hasTableMismatch = true;
            context.AddFinding(Severity.Warning, "mp3hd.frame-size-mismatch",
                $"The frame access table's first {Counts.Of(entry + 1, "lossless entry", "lossless entries")} put lossless frame {Counts.Number(index)} at byte {sum} of the frames, but the frames before it have {Counts.Of(relative, "byte", "bytes")}.", data.Table!.Node);
        }

        reading.Finish(position, result.Frames.Count < mp3.Count - 1);
        long granules = reading.Granules;
        (long compared, long held) = reading.Checks;
        int firstFailed = -1;
        for (int i = 0; i < result.Frames.Count; i++)
        {
            state.CheckCancellation(i);
            Mp3HdFrame frame = result.Frames[i];
            for (int g = 0; g < frame.Granules && !frame.IsLost; g++)
            {
                Mp3HdCheck check = frame.Granule(g).Check;
                result.Stored++;
                result.Checked += check is Mp3HdCheck.Holds or Mp3HdCheck.Fails ? 1 : 0;
                if (check == Mp3HdCheck.Fails)
                {
                    result.Failed++;
                    firstFailed = firstFailed < 0 ? i : firstFailed;
                }
            }
        }

        bool hasBytesAfter = !isUnreadable && position < end;
        bool isStoppedByCap = hasBytesAfter && wanted > cap && granules >= needed;
        AddFrameNodes(context, payload, data, layer, result, position, end - position);
        ReportFrames(context, data, result, mp3.Count, position < end, isUnreadable, hasBytesAfter, isStoppedByCap, audio.Count, granules);
        // With no check compared, only a whole stream whose sizes fit says that the data are its own.
        bool belongs = reading.IsMostlyHeld ?? (isWhole && !hasTableMismatch && !isUnreadable && !hasBytesAfter && !data.IsTruncated);
        if (!belongs)
        {
            string why = compared > 0
                ? $"{Counts.Number(held)} of {Counts.Of(compared, "lossless granule check", "lossless granule checks")} that could be compared hold"
                : "no lossless granule check could be compared, and the MP3 stream is cut or the sizes do not fit";
            context.AddFinding(Severity.Warning, "mp3hd.data-mismatch",
                $"The mp3HD data do not belong to these MP3 frames ({why}): they may be of another encode, or the MP3 data were changed. The file is analyzed as MP3.", result.FramesNode ?? layer);
            return;
        }

        if (reading.Lost.Count > 0)
        {
            (int from, int to) = reading.Lost[0];
            long frames = reading.Lost.Sum(r => (long)(r.To - r.From));
            double seconds = frames * 1152.0 / head.SampleRate;
            context.AddFinding(Severity.Warning, "mp3hd.position-lost",
                $"The reading of the lossless frames lost its place in {Counts.Of(reading.Lost.Count, "stretch", "stretches")} of the data: {Counts.Of(frames, "frame", "frames")} ({seconds.ToString("0.0", CultureInfo.InvariantCulture)} s) cannot be read, the first stretch from lossless frame {Counts.Number(from)} to {to - 1}.{(reading.Lost[0].To < result.Frames.Count ? " Reading goes on where the frame access table gives the place again." : "")}",
                result.Nodes.Frame(from), reading.Lost.Count);
        }

        if (result.Failed > 0)
        {
            context.AddFinding(Severity.Warning, "mp3hd.checksum-mismatch",
                $"{Counts.Number(result.Failed)} of {Counts.Of(result.Checked, "lossless granule check", "lossless granule checks")} {Counts.Agree(result.Failed, "fails", "fail")}, the first in lossless frame {Counts.Number(firstFailed)}: the lossless data or the MP3 frames are damaged there.",
                result.Nodes.Frame(firstFailed), (int)Math.Min(result.Failed, int.MaxValue));
        }

        // Without one whole lossless frame nothing is restored: the stream stays the MP3 stream, and the findings tell of the data.
        if (result.Frames.Count == 0)
        {
            return;
        }

        if (numbers is { Change: var (unit, change) })
        {
            int lossless = Math.Clamp(unit - 1, 0, result.Frames.Count - 1);
            string what = change > 0 ? $"{Counts.Of(change, "MP3 frame is", "MP3 frames are")} missing" : $"{Counts.Of(-change, "MP3 frame is", "MP3 frames are")} repeated";
            context.AddFinding(Severity.Warning, "mp3hd.frames-renumbered",
                $"The MP3 frames are numbered anew from the one that goes with lossless frame {Counts.Number(lossless)}: {what} at or before it.", result.Nodes.Frame(lossless), numbers.Changes);
        }

        state.Mp3Hd = result;
        result.Paired = Math.Min(result.Frames.Count, mp3.Count - 1);
        AddLosslessStatistics(state, first, result);
    }

    private static void AddFrameNodes(ParseContext context, TagPayload payload, Mp3HdData data, Node layer, Mp3HdStream result, long rest, long restLength)
    {
        ByteRange all = payload.SpanOf(data.FrameDataStart, data.FrameDataLength);
        int count = result.Frames.Count;
        ByteRange unread = restLength > 0 ? payload.SpanOf(rest, restLength) : default;
        Mp3HdFrameNodes nodes = result.Nodes;
        int total = count + (restLength > 0 ? 1 : 0);
        var node = new Node("Lossless Frames", all.Offset, all.Length, NodeValue.Integer(count, "frames", "frame"),
            () => new BlockedChildren([], total, i => i < count ? nodes.Frame(i) : Unread(unread, restLength)))
        {
            Description = ExplainMp3Hd.LosslessFrames,
            Topic = Topics.Mp3Hd,
        };
        layer.Add(node);
        result.FramesNode = node;
        if (data.Table is { FramesPerEntry: > 0 } table)
        {
            // Entry j covers frames gj-1 to gj+g-2, so the entries' sizes end before frame g times their number, less one.
            long covered = table.LosslessEntries.Count == 0 ? 0 : (table.FramesPerEntry * table.LosslessEntries.Count) - 1;
            long past = table.FramesPerEntry > count && covered > 0 ? 0 : Math.Max(0, count - covered);
            table.Node.Add(new Node("Frames Past the Last Entry", table.Node.Offset, table.Node.Length, NodeValue.Integer(past, "frames", "frame"))
            {
                Description = ExplainMp3Hd.FramesPast,
                Topic = Topics.Mp3Hd,
                Ranges = table.Node.Ranges,
            });
        }
    }

    private static Node Unread(ByteRange range, long length) =>
        new("Unread Frame Data", range.Offset, range.Length, NodeValue.Integer(length, "bytes"))
        {
            Description = ExplainMp3Hd.UnreadFrames,
            Topic = Topics.Mp3Hd,
        };

    private static void ReportFrames(ParseContext context, Mp3HdData data, Mp3HdStream result, int audioFrames, bool hasRest, bool isUnreadable, bool hasBytesAfter, bool isStoppedByCap,
        int mp3Frames, long granules)
    {
        Node node = result.FramesNode!;
        int read = result.Frames.Count;
        if (isUnreadable)
        {
            // Data that stop inside a frame because they are cut have their own finding.
            if (!data.IsTruncated)
            {
                context.AddFinding(Severity.Warning, "mp3hd.frame-invalid",
                    $"Lossless frame {Counts.Number(read)} cannot be read: a code is longer than the format has, or the data break or end inside it. It and the frames after it are not read.", node);
            }
        }
        else if (isStoppedByCap)
        {
            context.AddFinding(Severity.Warning, "mp3hd.data-after-frames",
                $"The mp3HD data are read no further than {Counts.Number(MaxGranulesPastMp3)} granules past the last MP3 frame: the header's sample count needs more than the MP3 stream gives, so the stream is cut or the count is wrong. The bytes after that are not read.", node);
        }
        else if (read < audioFrames - 1 && !data.IsTruncated)
        {
            context.AddFinding(Severity.Warning, "mp3hd.frames-missing",
                $"The mp3HD data end after {Counts.Of(read, "lossless frame", "lossless frames")}, but the MP3 stream has {Counts.Of(audioFrames - 1, "frame", "frames")} for them.", node);
        }
        else if (hasBytesAfter)
        {
            context.AddFinding(Severity.Warning, "mp3hd.data-after-frames",
                "Bytes follow the last lossless frame that the MP3 frames and the header's sample count need.", node);
        }

        // The header's count includes its start offset; the first MP3 frame gives no output.
        long available = Math.Max(0, OutputSamples(mp3Frames, granules) - Mp3HdDelay);
        if (data.SampleCount is { } samples && samples > available && !data.IsTruncated && !isUnreadable && !isStoppedByCap)
        {
            context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                $"The mp3HD header states {Counts.Of(samples, "sample", "samples")}, but the frames give only {available}.", data.SampleCountNode!);
        }
    }

    // The stream's statistics where its audio is the lossless data's: the original's figures first, then those of the MP3 frames as they were, under "Core".
    private static Node StreamStatistics(StreamState state, RegionState region, Node mp3, Mp3HdStream result)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        MpegHeader header = frames[result.HeadFrame].Parsed;
        long samples = Mp3HdSamples(result);
        long ticks = 0;
        long core = 0;
        long lossless = 0;
        double lowest = double.MaxValue;
        double highest = 0;
        double lowestOfAll = double.MaxValue;
        double highestOfAll = 0;
        for (int u = 0; u < result.Audio.Count; u++)
        {
            state.CheckCancellation(u);
            if (result.Audio[u] < 0)
            {
                continue;
            }

            ref readonly Entry frame = ref frames[result.Audio[u]];
            long bytes = u >= 1 && u - 1 < result.Frames.Count ? result.Frames[u - 1].Length : 0;
            long duration = Ticks(frame);
            ticks += duration;
            core += frame.Length;
            double kbps = (frame.Length + bytes) * 8.0 * Clock / (duration * 1000.0);
            lowestOfAll = Math.Min(lowestOfAll, kbps);
            highestOfAll = Math.Max(highestOfAll, kbps);

            // The compression ratio's extremes are those of units with both parts.
            if (bytes > 0)
            {
                lowest = Math.Min(lowest, kbps);
                highest = Math.Max(highest, kbps);
            }
        }

        result.IsVbr = highestOfAll > lowestOfAll;

        // In a cut stream the lossless frames past the MP3 frames restore nothing and have no duration here.
        for (int i = 0; i < (result.IsWhole ? result.Frames.Count : result.Paired); i++)
        {
            state.CheckCancellation(i);
            lossless += result.Frames[i].Length;
        }

        long start = mp3.Offset;
        long length = mp3.Length;
        var node = new Node("Statistics", start, length, mp3.Value) { Kind = NodeKind.Statistics, Description = ExplainMp3Hd.Statistics };
        Node Make(string name, NodeValue? value, string description) => new(name, start, length, value) { Description = description, Topic = Topics.Mp3Hd };
        long decoded = DecodedSamples(result);
        long coded = ticks > 0 ? ticks : 1;
        double coreKbps = core * 8.0 * Clock / (coded * 1000.0);
        double losslessKbps = lossless * 8.0 * Clock / (coded * 1000.0);
        result.AverageKbps = coreKbps + losslessKbps;
        node.Add(Make("Samples", NodeValue.Count(samples), ExplainMp3Hd.StatSamples));
        // As the stream states them: the MP3 stream's cut frames and, in a cut stream, the samples past its last frame.
        long lost = Mp3HdSamplesPastMp3(result);
        for (int i = region.First; i < (region.End ?? frames.Count); i++)
        {
            state.CheckCancellation(i - region.First);
            lost += IsCut(frames[i]) ? frames[i].Parsed.Samples : 0;
        }

        if (lost > 0)
        {
            node.Add(new Node("Lost Samples", start, length, StreamInfo.LostSamplesValue(Math.Min(samples, lost), samples, header.SampleRate, null))
            {
                Description = ExplainMp3Hd.StatLostSamples,
                Topic = StreamInfo.LostSamplesTopic,
            });
        }

        node.Add(Make("Coded Samples", NodeValue.Count(decoded), ExplainMp3Hd.StatCodedSamples));
        node.Add(Make("Duration", Duration((long)((Int128)samples * Clock / header.SampleRate)), ExplainMp3Hd.StatDuration));
        node.Add(Make("Bitrate Mode", result.Audio.Count == 1 ? "unknown" : result.IsVbr ? "variable" : "constant", ExplainMp3Hd.StatBitrateMode));
        node.Add(Make("Average Bitrate", Kbps(result.AverageKbps), ExplainMp3Hd.StatAverageBitrate));
        node.Add(Make("Core Bitrate", Kbps(coreKbps), ExplainMp3Hd.StatCoreBitrate));
        node.Add(Make("Lossless Bitrate", Kbps(losslessKbps), ExplainMp3Hd.StatLosslessBitrate));
        long pcm = CompressionRatio.PcmBitsPerSecond(header.SampleRate, result.Nodes.Channels, 16);
        result.RatioNode = CompressionRatio.AddTo(node, (name, value, description) => Make(name, value, name switch
        {
            "Lowest" => ExplainMp3Hd.StatLowestRatio,
            "Highest" => ExplainMp3Hd.StatHighestRatio,
            _ => description,
        }), pcm, result.AverageKbps, highest > 0 ? lowest : 0, highest);
        Node inner = node.Add("Core", start, length, mp3.Value, ExplainMp3Hd.StatCore, Topics.Mp3Hd);
        foreach (Node child in mp3.Children)
        {
            inner.Add(child);
        }

        region.Statistics = node;
        return node;
    }

    private static NodeValue Kbps(double value) => NodeValue.Decimal(DecimalRounding.Round(value, 1), 1, "kbps");

    // The decoder's output, the delay included: 576 samples a granule, of the MP3 frames after the first or of the lossless frames, whichever go further.
    private static long OutputSamples(int mp3Frames, long granules) => 576 * Math.Max(2L * (mp3Frames - 1), granules);

    private static long Granules(Mp3HdStream stream) =>
        stream.Frames.Count == 0 ? 0 : (2L * (stream.Frames.Count - 1)) + stream.Frames[stream.Frames.Count - 1].Granules;

    private static long DecodedSamples(Mp3HdStream stream) => OutputSamples(stream.Audio.Count, Granules(stream));

    // The tallies of the stream's lossless frames, under its statistics; the series anchor to them.
    private static void AddLosslessStatistics(StreamState state, int first, Mp3HdStream result)
    {
        RegionState region = state.Regions[RegionOf(state, first)];
        if (region.Statistics is not { } mp3 || result.Frames.Count == 0)
        {
            return;
        }

        Node statistics = StreamStatistics(state, region, mp3, result);

        long smallest = long.MaxValue;
        long largest = 0;
        var sizes = new Dictionary<int, int>();
        long[] codings = new long[4];
        for (int i = 0; i < result.Frames.Count; i++)
        {
            state.CheckCancellation(i);
            Mp3HdFrame frame = result.Frames[i];
            if (frame.IsLost)
            {
                continue;
            }

            smallest = Math.Min(smallest, frame.Length);
            largest = Math.Max(largest, frame.Length);
            sizes[frame.Length] = sizes.GetValueOrDefault(frame.Length) + 1;
            for (int g = 0; g < frame.Granules && i < result.Paired; g++)
            {
                codings[frame.Granule(g).StereoMode]++;
            }
        }

        result.CodesTogether = codings[1] + codings[2] + codings[3] > 0;

        // Every frame can be lost: then there is no size to name.
        if (sizes.Count == 0)
        {
            return;
        }

        long start = statistics.Offset;
        long length = statistics.Length;
        Node size = statistics.Add("Lossless Data Size", start, length, null, ExplainMp3Hd.StatLosslessSize, Topics.Mp3Hd);
        size.Add("Smallest", start, length, NodeValue.Integer(smallest, "bytes"), ExplainMp3Hd.StatLosslessSize);
        size.Add("Most Common", start, length, NodeValue.Integer(sizes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key, "bytes"), ExplainMp3Hd.StatLosslessSize);
        size.Add("Largest", start, length, NodeValue.Integer(largest, "bytes"), ExplainMp3Hd.StatLosslessSize);
        result.SizeNode = size;
        if (result.Nodes.Channels == 2)
        {
            long total = codings.Sum();
            Node stereo = statistics.Add("Lossless Stereo Coding", start, length, NodeValue.Integer(total, "granules", "granule"), ExplainMp3Hd.StatLosslessStereo, Topics.Mp3Hd);
            for (int code = 0; code < codings.Length; code++)
            {
                if (codings[code] > 0)
                {
                    stereo.Add(Mp3HdFrameNodes.StereoCodings[code], start, length, Share(GranulesText((int)codings[code]), codings[code], total), ExplainMp3Hd.ResidualStereo);
                }
            }

            result.StereoNode = stereo;
        }
    }

    private static Series Described(Series series, string description) => new(series.Name, series.Unit, series.Axis, series.X, series.Values, series.Anchor)
    {
        Description = description,
        Concept = series.Concept,
        Quantity = series.Quantity,
    };

    private static Series Core(Series series) => new("Core " + series.Name, series.Unit, series.Axis, series.X, series.Values, series.Anchor)
    {
        Description = series.Description,
        Concept = series.Concept,
        Quantity = "Core " + series.Quantity,
        DeclaredRange = series.DeclaredRange,
        Runs = series.Runs,
    };

    // The sizes per MP3 frame and per second, and the stereo coding of each frame's two granules. offsets are those of the stream's audio frames; the first
    // of the mp3HD stream has no lossless frame.
    private static void AddLosslessSeries(StreamState state, int start, int end, double[] offsets, double[] secondStarts, Series bitrate, TimeIndex time, List<Series> series, List<CategorySeries> categories)
    {
        if (state.Mp3Hd is not { SizeNode: { } anchor } result || result.FirstFrame < start || result.FirstFrame >= end)
        {
            return;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        var size = new Numeric(offsets.Length, offsets);
        var kbps = new double[offsets.Length];
        var seconds = new (long Bytes, long Ticks)[secondStarts.Length];
        var ratioX = new List<double>();
        var ratioKbps = new List<double>();
        var ratioSeconds = new (long Bytes, long Ticks)[secondStarts.Length];
        CategorySeriesBuilder? stereo = result.Nodes.Channels == 2 ? new("Lossless Stereo Coding", LosslessCodings, "granule", 2, ["Granule 0", "Granule 1"], concept: GraphConcept.StereoCoding) : null;
        long ticks = 0;
        int at = 0;
        int sizes = 0;
        Span<byte> codes = stackalloc byte[2];
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (!IsAudio(frame))
            {
                continue;
            }

            // The frame's number, past those of the frames that are lost. A repeated frame has none.
            while (at < result.Audio.Count && result.Audio[at] < i)
            {
                at++;
            }

            int unit = at;
            bool has = unit >= 1 && unit < result.Audio.Count && result.Audio[unit] == i && unit - 1 < result.Frames.Count && !result.Frames[unit - 1].IsLost;
            Mp3HdFrame lossless = has ? result.Frames[unit - 1] : default;
            int second = (int)(ticks / Clock);
            long bytes = frame.Length + (has ? lossless.Length : 0);
            if (sizes < kbps.Length && second < seconds.Length)
            {
                kbps[sizes] = bytes * 8.0 * Clock / (Ticks(frame) * 1000.0);
                seconds[second] = (seconds[second].Bytes + bytes, seconds[second].Ticks + Ticks(frame));
                if (has)
                {
                    ratioX.Add(offsets[sizes]);
                    ratioKbps.Add(kbps[sizes]);
                    ratioSeconds[second] = (ratioSeconds[second].Bytes + bytes, ratioSeconds[second].Ticks + Ticks(frame));
                }
            }

            size.Add(sizes++, second, has ? lossless.Length : null, 0);
            codes[0] = has ? lossless.First.StereoMode : CategorySeries.None;
            codes[1] = has && lossless.Granules > 1 ? lossless.Second.StereoMode : CategorySeries.None;
            stereo?.Add(codes);
            ticks += Ticks(frame);
        }

        if (size.Count == 0)
        {
            return;
        }

        // "Bitrate" counts both parts, as the stream's average does, so the series of the MP3 frames alone take the core's name.
        for (int i = 0; i < series.Count; i++)
        {
            if (series[i].Quantity == "Bitrate")
            {
                series[i] = Core(series[i]);
            }
        }

        Series[] combined =
        [
            new("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, kbps, anchor)
            {
                Description = ExplainMp3Hd.BitrateSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Bitrate",
            },
            new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, secondStarts, seconds.Select(s => s.Ticks > 0 ? s.Bytes * 8.0 * Clock / (s.Ticks * 1000.0) : 0).ToArray())
            {
                Description = ExplainMp3Hd.BitrateOverTimeSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Bitrate",
            },
        ];
        series.InsertRange(0, combined);

        series.Add(size.PerFrame("Lossless Data Size", "bytes", ExplainMp3Hd.LosslessSizeSeries, GraphConcept.BitDistribution, "Lossless Data Size", anchor, size.X));
        series.Add(size.PerSecond("Lossless Data Size Over Time", "bytes", ExplainMp3Hd.LosslessSizeSeries, GraphConcept.BitDistribution, "Lossless Data Size", secondStarts, anchor, share: false));
        if (result.RatioNode is { } ratio)
        {
            // The ratio of the MP3 frame and the lossless frame together, drawn from their bitrate as that of any lossless coding is, over the units that have both.
            int[] filled = Enumerable.Range(0, ratioSeconds.Length).Where(s => ratioSeconds[s].Ticks > 0).ToArray();
            var ratios = new List<Series>
            {
                new("Bitrate", "kbps", SeriesAxis.FrameOffset, ratioX.ToArray(), ratioKbps.ToArray(), anchor),
                new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, filled.Select(s => secondStarts[s]).ToArray(),
                    filled.Select(s => ratioSeconds[s].Bytes * 8.0 * Clock / (ratioSeconds[s].Ticks * 1000.0)).ToArray()),
            };
            long pcm = CompressionRatio.PcmBitsPerSecond(state.Build.Frames[result.HeadFrame].Parsed.SampleRate, result.Nodes.Channels, 16);
            CompressionRatio.AddTo(ratios, pcm, ratio, state.Context!.CancellationToken);
            series.AddRange(ratios.Skip(2).Select(s => Described(s, s.Axis == SeriesAxis.Seconds ? ExplainMp3Hd.RatioOverTimeSeries : ExplainMp3Hd.RatioSeries)));
        }

        if (stereo is not null && result.StereoNode is { } stereoNode)
        {
            categories.Add(stereo.Build(bitrate.X, bitrate, stereoNode, ExplainMp3Hd.LosslessStereoSeries, Topics.Mp3Hd, time));
        }
    }

    private static readonly Category[] LosslessCodings =
    [
        new(Mp3HdFrameNodes.StereoCodings[0], ExplainMp3Hd.ResidualStereo) { Topic = Topics.Mp3Hd },
        new(Mp3HdFrameNodes.StereoCodings[1], ExplainMp3Hd.ResidualStereo) { Topic = Topics.Mp3Hd },
        new(Mp3HdFrameNodes.StereoCodings[2], ExplainMp3Hd.ResidualStereo) { Topic = Topics.Mp3Hd },
        new(Mp3HdFrameNodes.StereoCodings[3], ExplainMp3Hd.ResidualStereo) { Topic = Topics.Mp3Hd },
    ];
}
