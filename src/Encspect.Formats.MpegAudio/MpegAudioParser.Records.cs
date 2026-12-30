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

    // The header of a frame such a file holds: MPEG-1 Layer I, 384 kbps, no CRC, of any channel mode, and, where first is given, of its stream.
    internal static bool TryReadRecordHeader(BlockReader blocks, long position, long end, MpegHeader? first, out MpegHeader header)
    {
        header = default;
        if (position + 4 > end || !blocks.TryReadUInt32(position, out uint raw))
        {
            return false;
        }

        header = new MpegHeader(raw);
        return header is { IsValid: true, IsMpeg1: true, Layer: 1, IsProtected: false, IsFreeFormat: false } && header.Bitrate == DccBitrate
            && (first is not { } stream || header.IsSameStream(stream));
    }

    // The record length of the sampling rate a rate field states.
    internal static int RecordBytesOfField(int field) => field switch { 32 => 576, 44 => 420, _ => 384 };

    // Whether a chain of records of one sampling rate starts at position: three, or fewer that reach the end of the data.
    private static bool StartsChain(BlockReader blocks, long position, long end)
    {
        if (!TryReadRecordHeader(blocks, position, end, null, out MpegHeader first))
        {
            return false;
        }

        int count = 0;
        while (count < 3 && TryReadRecordHeader(blocks, position, end, first, out MpegHeader header) && position + FrameBytes(header) <= end)
        {
            count++;
            position += RecordBytes(header);
        }

        return count >= 3 || (count > 0 && EndsWithin(blocks, position, end, first));
    }

    // Whether a record starts at position in a stream of records of stream's rate: a header of it, or a chain at another rate.
    private static bool IsRecordAt(BlockReader blocks, long position, long end, MpegHeader stream) =>
        TryReadRecordHeader(blocks, position, end, stream, out _) || StartsChain(blocks, position, end);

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
            blocks.TryReadUInt32(position, out uint raw);
            var header = new MpegHeader(raw);
            // As the record holds the frame: with the padding bit set it can state more bytes than the record, the file's last one more than the file.
            if (!IsWellFormedFrame(blocks.Read(position, FrameBytes(header)), header, allowsRealEncoderValues: false))
            {
                return false;
            }

            position += RecordBytes(header);
        }

        return true;
    }

    internal void ParseRecords(ParseContext context) => Parse(context, null, null, null, areRecords: true);

    // How many bytes a record may have lost for the one before it to still count the one after it as following.
    private const int LostBytes = 16;

    // Whether a record starts at position inside a file whose records are lost or cut: the next one follows at its length, or a little before it
    // where this one lost bytes, or the data ends there, or, unless strict, within this record.
    private static bool StartsRecord(BlockReader blocks, long position, long end, MpegHeader? stream, bool isStrict)
    {
        if (!TryReadRecordHeader(blocks, position, end, null, out MpegHeader header)
            || (stream is { } current && !header.IsSameStream(current) && !StartsChain(blocks, position, end)))
        {
            return false;
        }

        long next = position + RecordBytes(header);
        if (next == end || (next < end && IsRecordAt(blocks, next, end, header)) || (!isStrict && next + 4 > end))
        {
            return true;
        }

        for (long early = next - 1; early >= next - LostBytes; early--)
        {
            if (TryReadRecordHeader(blocks, early, end, header, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static long FindRecord(BlockReader blocks, long from, long limit, long end, MpegHeader? stream, bool isStrict)
    {
        for (long position = blocks.IndexOf(0xFF, from, limit); position >= 0; position = blocks.IndexOf(0xFF, position + 1, limit))
        {
            if (StartsRecord(blocks, position, end, stream, isStrict))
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
        int oddMode = 0;
        long position = start;
        while (position < end)
        {
            state.CheckCancellation(frames);
            if (TryReadRecordHeader(blocks, position, end, null, out MpegHeader header)
                && (build.RecordStream is not { } running || header.IsSameStream(running) || StartsChain(blocks, position, end)))
            {
                long recordEnd = position + RecordBytes(header);
                long limit = Math.Min(end, recordEnd);
                bool isInDoubt = false;
                // A record that lost bytes ends where the next one starts.
                if (recordEnd < end && !IsRecordAt(blocks, recordEnd, end, header))
                {
                    // As in ParseSegment: what shows the damage of a frame without a CRC-16.
                    isInDoubt = !header.IsProtected && FindRecord(blocks, recordEnd, end, end, header, isStrict: false) >= 0;
                    if (FindRecord(blocks, position + 4, recordEnd, end, header, isStrict: true) is var cut and >= 0)
                    {
                        limit = cut;
                    }
                }

                if (!header.IsProtected)
                {
                    if (oddMode == 0 && build.RecordStream is { } before && before.IsMono != header.IsMono)
                    {
                        oddMode = OddModeRun(blocks, position, header, before.IsMono, end, (p, of) => p + RecordBytes(of));
                    }

                    if (oddMode > 0)
                    {
                        oddMode--;
                        isInDoubt = true;
                    }
                }

                // Which bytes a record shorter than its length has lost, its frame's or its filling's, cannot be told, so the frame is read as cut: before
                // another record, and also before the end of the data, where a file that lost bytes looks like one that was cut off.
                long frameEnd = position + FrameBytes(header);
                bool isShort = limit >= frameEnd && limit < recordEnd;
                Entry frame = AddFrame(state, region, position, Math.Min(limit, frameEnd), header, 0, limit < Math.Min(end, frameEnd), isShort, isInDoubt);
                if (build.RecordStream is not { } previous)
                {
                    CheckRateField(state, header);
                }
                else if (!header.IsSameStream(previous))
                {
                    AddStreamChanged(state, previous, header, FindingNode(frame));
                }
                else if (header.ChannelModeBits != previous.ChannelModeBits)
                {
                    AddChannelModeChanged(findings, previous, header, FindingNode(frame), position);
                }

                build.RecordStream = header;
                // At 44.1 kHz a record has room for the padding slot, and a frame with it fills the record.
                if (header.Padding == 1 && header.SampleRate != 44100)
                {
                    long at = position;
                    findings.Add(Severity.Warning, "dcc-studio.padding-bit-set", HeaderField(at, "HasPadding"), count =>
                        $"{Frames(count, "sets", "set")} the padding bit, for which a record at its sampling rate has no room, the first at {findings.At(at)}.");
                }

                if (limit >= frameEnd)
                {
                    if (limit > frameEnd)
                    {
                        AddFilling(state, frameEnd, limit);
                    }

                    if (isShort)
                    {
                        long at = position;
                        long held = limit - position;
                        long size = recordEnd - position;
                        findings.Add(Severity.Warning, "dcc-studio.record-short", FindingNode(frame), count =>
                            $"{Counts.Of(count, "record", "records")} {Counts.Agree(count, "is", "are")} shorter than a record: bytes of the frame or of its filling are missing, so the frame is read as cut and its audio is lost. The first at {findings.At(at)} has {Counts.Number(held)} of {Counts.Number(size)} bytes.");
                    }
                }

                position = limit;
                frames++;
                continue;
            }

            long next = FindRecord(blocks, position + 1, end, end, build.RecordStream, isStrict: false);
            long gapEnd = next < 0 ? end : next;
            // Before the first record of the file nothing is junk: the records there are damaged.
            int lostRecord = build.RecordStream is null && next >= 0 && TryReadRecordHeader(blocks, next, end, null, out MpegHeader after) ? RecordBytes(after) : 0;
            AddGap(state, position, gapEnd, end, frames == 0, next < 0 && frames > 0, null, lostRecord);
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
