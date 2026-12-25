using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// The frames of a DCC-Studio file (DccStudioParser): Layer I frames on a grid of records of one length, followed by the grid rather than by their own lengths.
public sealed partial class MpegAudioParser
{
    private const int DccBitrate = 384;

    // The file's first two bytes, little-endian, or null where the data is shorter.
    internal static int? ReadRateField(BlockReader blocks, long position, long end) =>
        position + 2 <= end ? blocks.ByteAt(position) | (blocks.ByteAt(position + 1) << 8) : null;

    // The sampling rate in kHz that the file states, the whole kHz of 32000, 44100 and 48000 Hz.
    internal static bool IsDccRateField(int field) => field is 32 or 44 or 48;

    // The header of a frame such a file holds: MPEG-1 Layer I, 384 kbps, no CRC, two channels, and, where first is given, of its stream.
    internal static bool TryReadRecordHeader(BlockReader blocks, long position, long end, MpegHeader? first, out MpegHeader header)
    {
        header = default;
        if (position + 4 > end || !blocks.TryReadUInt32(position, out uint raw))
        {
            return false;
        }

        header = new MpegHeader(raw);
        return header is { IsValid: true, IsMpeg1: true, Layer: 1, IsProtected: false, IsMono: false, IsFreeFormat: false } && header.Bitrate == DccBitrate
            && (first is not { } stream || header.IsSameStream(stream));
    }

    // A record holds the frame with its padding slot where the sampling rate needs one (44.1 kHz), else the frame alone.
    internal static int RecordBytes(MpegHeader header) => ((12 * DccBitrate * 1000 / header.SampleRate) + (header.SampleRate == 44100 ? 1 : 0)) * 4;

    // The frame's bytes, at most its record's: a padding bit set where the record has no room for the slot does not make the frame longer.
    internal static int FrameBytes(MpegHeader header) => Math.Min(header.FrameLength(), RecordBytes(header));

    // Whether the data ends at position, or before a whole header or frame that starts there.
    internal static bool EndsWithin(BlockReader blocks, long position, long end, MpegHeader first) =>
        end - position < 4 || (TryReadRecordHeader(blocks, position, end, first, out MpegHeader header) && position + FrameBytes(header) > end);

    internal static bool AreWellFormedRecords(BlockReader blocks, long position, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (!IsWellFormedRun(blocks, position, 1, 0))
            {
                return false;
            }

            blocks.TryReadUInt32(position, out uint raw);
            position += RecordBytes(new MpegHeader(raw));
        }

        return true;
    }

    internal void ParseRecords(ParseContext context) => Parse(context, null, null, null, areRecords: true);

    // Whether a record starts at position inside a file whose records are lost or cut: the next one follows at its length, or the data ends
    // there, or, unless strict, within this record.
    private static bool StartsRecord(BlockReader blocks, long position, long end, MpegHeader? first, bool isStrict)
    {
        if (!TryReadRecordHeader(blocks, position, end, first, out MpegHeader header))
        {
            return false;
        }

        long next = position + RecordBytes(header);
        return next == end || TryReadRecordHeader(blocks, next, end, header, out _) || (!isStrict && next + 4 > end);
    }

    private static long FindRecord(BlockReader blocks, long from, long limit, long end, MpegHeader? first, bool isStrict)
    {
        for (long position = blocks.IndexOf(0xFF, from, limit); position >= 0; position = blocks.IndexOf(0xFF, position + 1, limit))
        {
            if (StartsRecord(blocks, position, end, first, isStrict))
            {
                return position;
            }
        }

        return -1;
    }

    // The rate field's node, under the file's root; the finding about it waits for the first frame (CheckRateField).
    private static void AddRateField(StreamState state, Node root, long start, long end)
    {
        if (ReadRateField(state.Blocks, start, end) is not { } field)
        {
            return;
        }

        state.Build.RateField = field;
        state.Build.RateFieldNode = root.Add(new Node("Sample Rate Field", start, 2, NodeValue.Integer(field, "kHz"))
        {
            Description = Explain.RateField,
            Topic = Topics.DccStudio,
        });
    }

    private static void CheckRateField(StreamState state, MpegHeader header)
    {
        int field = state.Build.RateField;
        if (field != header.SampleRate / 1000 && state.Build.RateFieldNode is { } node)
        {
            state.Findings.AddNow(Severity.Warning, "dcc-studio.rate-mismatch",
                $"The file states a sampling rate of {field.ToString(CultureInfo.InvariantCulture)} kHz at its start, but its frames are at {header.SampleRate.ToString(CultureInfo.InvariantCulture)} Hz.", node);
        }
    }

    // The records from start to end: each frame, then the filling up to the record's length.
    private static void ParseRecordSegment(StreamState state, Node root, long start, long end)
    {
        (BlockReader blocks, FindingCollector findings, BuildContext build) = (state.Blocks, state.Findings, state.Build);
        RegionState region = AddRegion(state, root, start, end);
        int frames = 0;
        long position = start;
        while (position < end)
        {
            state.CheckCancellation(frames);
            if (TryReadRecordHeader(blocks, position, end, build.FirstRecord, out MpegHeader header))
            {
                if (build.FirstRecord is null)
                {
                    build.FirstRecord = header;
                    CheckRateField(state, header);
                }

                long recordEnd = position + RecordBytes(header);
                long limit = Math.Min(end, recordEnd);
                // A record that lost bytes ends where the next one starts.
                if (recordEnd < end && !TryReadRecordHeader(blocks, recordEnd, end, header, out _)
                    && FindRecord(blocks, position + 4, recordEnd, end, header, isStrict: true) is var cut and >= 0)
                {
                    limit = cut;
                }

                long frameEnd = position + FrameBytes(header);
                Entry frame = AddFrame(state, region, position, Math.Min(limit, frameEnd), header, 0, limit < Math.Min(end, frameEnd));
                if (header.Padding == 1)
                {
                    long at = position;
                    findings.Add(Severity.Warning, "dcc-studio.padding-bit-set", HeaderField(at, "HasPadding"), count =>
                        $"{Frames(count, "sets", "set")} the padding bit, which DCC-Studio's records have clear, the first at {findings.At(at)}.");
                }

                if (limit >= frameEnd)
                {
                    if (limit > frameEnd)
                    {
                        AddFilling(state, frameEnd, limit);
                    }

                    if (limit < recordEnd)
                    {
                        long at = position;
                        long held = limit - position;
                        long size = recordEnd - position;
                        findings.Add(Severity.Warning, "dcc-studio.record-cut", FindingNode(frame), count =>
                            $"{Counts.Of(count, "record", "records")} {Counts.Agree(count, "ends", "end")} before the record's length after a whole frame, the first at {findings.At(at)} with {held} of {size} bytes.");
                    }
                }

                position = limit;
                frames++;
                continue;
            }

            long next = FindRecord(blocks, position + 1, end, end, build.FirstRecord, isStrict: false);
            long gapEnd = next < 0 ? end : next;
            AddGap(state, position, gapEnd, end, frames == 0, next < 0 && frames > 0, null);
            position = gapEnd;
        }

        region.Node!.Value = NodeValue.Integer(frames, "frames", "frame");
        region.End = build.Frames.Count;
    }

    // The bytes of a record after its frame: no audio, and no loss of sync.
    private static void AddFilling(StreamState state, long from, long to)
    {
        var filling = Entry.Filling(from, to - from);
        state.Build.Frames.Add(filling);
        if (ZeroRunEnd(state.Blocks, from, to) != to)
        {
            FindingCollector findings = state.Findings;
            findings.Add(Severity.Warning, "dcc-studio.filling-not-zero", GapNode(filling, null), count =>
                $"The filling after {Counts.Of(count, "frame", "frames")} holds bytes that are not zero, the first at {findings.At(from)}.");
        }
    }
}
