using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// mp3HD (docs/design/mp3hd.md): the data of the ID3v2 frame XHD3 before the stream, read where the first stream is MPEG-1 Layer III, and held against the
// stream's frames. The lossless frames are read in MpegAudioParser.Mp3HdFrames.cs.
public sealed partial class MpegAudioParser
{
    // An ID3v2 tag's size has 28 bits. A tag this close below them may be cut: mp3HD encoder 1.5.0 ends the whole file there without a message.
    private const long TagSizeLimit = (1L << 28) - 1;
    private const long NearTagSizeLimit = 1 << 16;
    private const long SamplesPerMp3HdFrame = 1152;
    private const int FullTableEntries = 100;

    private static void ReadMp3Hd(StreamState state, ParseContext context)
    {
        if (context.TagPayloads.Count == 0 || FirstStreamStart(state.Build.Frames) is not { } first || state.Build.Frames[first].Parsed is not { IsMpeg1: true, Layer: 3 })
        {
            return;
        }

        // The first that can be read, of the first tag that has any.
        TagPayload payload = context.TagPayloads.FirstOrDefault(p => p.TagOffset == context.TagPayloads[0].TagOffset && p.Refusal is null) ?? context.TagPayloads[0];
        ReportFurtherPayloads(context, payload);
        if (payload.Refusal is { } refusal)
        {
            context.AddFinding(Severity.Info, "mp3hd.not-decoded", $"The mp3HD data cannot be read: {refusal}. The file is analyzed as MP3.", payload.Node);
            return;
        }

        Mp3HdData data = Mp3HdReader.Read(payload, context);
        ReportSampleCount(context, data);
        bool hasTableMismatch = CompareMp3Stream(state, context, first, data, out bool isMp3SizeOff);
        ReadLosslessFrames(state, context, first, payload, data, isMp3SizeOff, ref hasTableMismatch);
        ReportTableAndTagSize(context, payload, data, hasTableMismatch);
    }

    private static int? FirstStreamStart(ChunkedList<Entry> frames)
    {
        for (int i = 0; i < frames.Count; i++)
        {
            if (!frames[i].IsGap)
            {
                return i;
            }
        }

        return null;
    }

    // One payload is read. More of them in its tag are duplicates; those of a later tag belong to no stream that is read.
    private static void ReportFurtherPayloads(ParseContext context, TagPayload used)
    {
        List<TagPayload> same = context.TagPayloads.Where(p => p != used && p.TagOffset == used.TagOffset).ToList();
        if (same.Count > 0)
        {
            context.AddFinding(Severity.Warning, "mp3hd.duplicate-data", $"The tag holds {Counts.Of(same.Count + 1, "XHD3 frame", "XHD3 frames")}; only one is read.", same[0].Node, same.Count);
        }

        List<TagPayload> later = context.TagPayloads.Where(p => p.TagOffset != used.TagOffset).ToList();
        if (later.Count > 0)
        {
            context.AddFinding(Severity.Info, "mp3hd.not-decoded", $"A later ID3v2 tag holds mp3HD data too; the data of the first tag are the ones that go with the stream.", later[0].Node, later.Count);
        }
    }

    private static void ReportSampleCount(ParseContext context, Mp3HdData data)
    {
        if (data.SampleCount == 0 && data.FrameDataLength > 0)
        {
            context.AddFinding(Severity.Warning, "mp3hd.size-mismatch", "The mp3HD header states no samples, but holds coded frames.", data.SampleCountNode);
        }
    }

    // The MP3 size in the header and the MP3 entries of the table, against the frames of the first stream. Both count from the information frame, so without one nothing is compared.
    private static bool CompareMp3Stream(StreamState state, ParseContext context, int first, Mp3HdData data, out bool isMp3SizeOff)
    {
        isMp3SizeOff = false;
        ChunkedList<Entry> frames = state.Build.Frames;
        // Without the information frame nothing says how many frames there were: it may be gone with others after it.
        if (!frames[first].IsVbrHeader)
        {
            isMp3SizeOff = true;
            return false;
        }

        MpegHeader header = frames[first].Parsed;
        FrameAccessTable? table = data.Table is { Mp3Width: > 1, Mp3Entries.Count: > 0 } t ? t : null;
        long end = frames[first].End;
        long inGroup = 0;
        long sum = 0;
        int entry = 0;
        bool isComplete = true;
        bool hasTableMismatch = false;
        for (int i = first + 1; i < frames.Count; i++)
        {
            state.CheckCancellation(i);
            ref readonly Entry frame = ref frames[i];
            if (frame.IsGap)
            {
                continue;
            }

            // Another information frame starts a file that was appended, which the header's sizes and the table do not cover.
            if (!header.IsSameStream(frame.Parsed) || frame.IsVbrHeader)
            {
                break;
            }

            end = frame.End;
            if (table is null || entry >= table.Mp3Entries.Count)
            {
                continue;
            }

            sum += frame.Length;
            isComplete &= !frame.IsTruncated;
            if (++inGroup == table.FramesPerEntry)
            {
                // A cut frame is reported as such and by the MP3 size, not by the table as well.
                if (isComplete && sum != table.Mp3Entries[entry] && !hasTableMismatch)
                {
                    hasTableMismatch = true;
                    context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                        $"The frame access table gives its MP3 entry {entry} as {Counts.Of(table.Mp3Entries[entry], "byte", "bytes")}, but the frames of that group have {Counts.Number(sum)}.", table.Node);
                }

                (inGroup, sum, entry) = (0, 0, entry + 1);
            }
        }

        long size = end - frames[first].Offset;
        isMp3SizeOff = hasTableMismatch;
        if (data.Mp3Size is { } stated and > 0 && stated != size)
        {
            isMp3SizeOff = true;
            context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                $"The mp3HD header states an MP3 stream of {Counts.Of(stated, "byte", "bytes")}, but the stream has {Counts.Of(size, "byte", "bytes")} from its information frame on.", data.Mp3SizeNode);
        }

        return hasTableMismatch;
    }

    // The lossless entries cannot cover more than the frames' bytes. A group size above what the header's sample count gives shows that the table was laid out for
    // more audio than the data hold: in a tag at ID3v2's limit, the encoder stopped early (mp3hd.tag-size-limit, a warning); else the table does not fit.
    private static void ReportTableAndTagSize(ParseContext context, TagPayload payload, Mp3HdData data, bool hasTableMismatch)
    {
        FrameAccessTable? table = data.Table;
        if (table is not null && !hasTableMismatch && !data.IsTruncated)
        {
            long covered = table.LosslessEntries.Sum();
            if (covered > data.FrameDataLength)
            {
                hasTableMismatch = true;
                context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                    $"The lossless entries of the frame access table add up to {Counts.Of(covered, "byte", "bytes")}, but the lossless frames have {Counts.Number(data.FrameDataLength)}.", table.Node);
            }
        }

        if (data.SampleCount is not { } samples || samples == 0)
        {
            return;
        }

        bool isNearLimit = TagSizeLimit - payload.TagSize < NearTagSizeLimit;
        long frames = (samples + SamplesPerMp3HdFrame - 1) / SamplesPerMp3HdFrame;
        long largest = Math.Max(1, (frames + 1) / 100);
        // The rule holds for the encoder's full table of 100 entries; the short tables of very short files take other forms.
        bool isFull = table is { LosslessEntries.Count: FullTableEntries };
        bool isLaidOutForMore = isFull && table!.FramesPerEntry > largest;
        string tag = $"The ID3v2 tag with the mp3HD data has {Counts.Number(payload.TagSize)} of at most {Counts.Number(TagSizeLimit)} bytes, where mp3HD encoder 1.5.0 stops the lossless data and the MP3 stream without a message.";
        if (isLaidOutForMore && isNearLimit && !hasTableMismatch)
        {
            long missing = (SamplesPerMp3HdFrame * ((100 * table!.FramesPerEntry) - 1)) - samples;
            context.AddFinding(Severity.Warning, "mp3hd.tag-size-limit",
                $"{tag} The recording is cut off: the frame access table is laid out for {Counts.Number(table.FramesPerEntry)} frames per entry, more than the header's sample count gives, so about {Counts.Of(missing, "sample", "samples")} of the original or more are missing.", payload.Node);
        }
        else if (isNearLimit && samples % SamplesPerMp3HdFrame == 0)
        {
            string extent = isFull && !hasTableMismatch ? " If it is, fewer than 100 frames are missing." : string.Empty;
            context.AddFinding(Severity.Info, "mp3hd.tag-size-limit", $"{tag} The sample count is a whole number of frames, so the recording may be cut short.{extent}", payload.Node);
        }
        else if (isLaidOutForMore && !hasTableMismatch)
        {
            context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                $"The frame access table has {Counts.Number(table!.FramesPerEntry)} frames per entry, more than the {Counts.Number(largest)} that the header's {Counts.Of(samples, "sample", "samples")} give.", table.Node);
        }
    }
}
