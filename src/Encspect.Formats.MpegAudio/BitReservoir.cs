using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// Bytes of one frame's main data, at a file offset inside some frame's data; Owner is that frame's
// index among the file's frames and gaps.
internal readonly record struct MainDataRun(long Offset, int Length, int Owner)
{
    public long End => Offset + Length;
}

internal enum MainDataProblem
{
    None,
    BeforeStream,
    Overlap,
    AcrossGap,
    InHeaderFrame,
}

// IsLost: some of the frame's main data lie in bytes that are gone (the missing part of a cut frame) or behind junk big enough to have held a frame, so a decoder cannot have them.
internal readonly record struct MainDataPlacement(long Reservoir, int Earlier, MainDataProblem Problem, bool Overflows, bool IsLost = false, int MainDataBegin = 0);

// The Layer III bit reservoir (ISO/IEC 11172-3 2.4.2.7, main_data_begin): main data runs
// through the data of consecutive frames of one stream, the bytes after each frame's side
// information, as one byte stream. A frame's main data starts main_data_begin bytes before its own
// data. The stream continues across junk and tags between frames, which decoders disagree on, so
// main data that reaches back across them is reported; a new stream starts it empty. A Xing, Info
// or VBRI header frame is a valid frame without main data: minimp3 and mp3guessenc keep its bytes
// in the reservoir, as here, while mpg123 and ffmpeg skip the frame, so main data that reaches
// back into it is reported too.
//
// Every main-data byte is recorded as a run owned by its frame. Where main data overlaps the
// previous frame's or does not fit its frame, the earlier owner keeps the bytes.
internal sealed class BitReservoir(ChunkedList<MainDataRun> runs, Func<long, long>? hop = null)
{
    // main_data_begin is at most 511 bytes, so older frames never matter again.
    private const int Reach = 512;

    // Frames without data after their side information hold no reservoir bytes and are not kept,
    // so the list stays bounded whatever the frame lengths; a gap before one is carried over to
    // the next frame that has data.
    private readonly List<Area> _recent = [];
    private MpegHeader? _stream;
    private long _position;
    private long _previousEnd;
    private long? _frameEnd;
    private bool _gapPending;
    private long _junk;
    private int _lastLost;

    public void Reset()
    {
        _stream = null;
        _recent.Clear();
        _position = 0;
        _previousEnd = 0;
        _frameEnd = null;
        _gapPending = false;
        _junk = 0;
        _lastLost = 0;
    }

    // Junk between frames (a stretch where sync was lost): it adds no byte to the stream, but a decoder cannot tell whether a frame was in it.
    public void NoteJunk(long length) => _junk += length;

    // The container left bytes out before the next frame, whose main data are then gone.
    public void NoteLoss()
    {
        _gapPending = true;
        _junk += 1L << 40;
    }

    // Zero bytes between two frames of a chain: neither a frame nor a gap, since they cannot hold one and the stream goes on past them.
    public void NoteZeroBytes(long length) => _frameEnd += length;

    public MainDataPlacement Add(MpegHeader header, int owner, long frameOffset, long frameEnd, long dataOffset, int dataLength,
        int mainDataBegin, int mainDataLength, bool truncated, bool isHeaderFrame = false, int lostBytes = 0, int minimumFrameBytes = int.MaxValue)
    {
        if (_stream is not { } stream || !stream.IsSameStream(header))
        {
            Reset();
            _stream = header;
        }

        long start = _position;
        long end = start + dataLength + lostBytes;
        // The missing part of a cut frame is no free reservoir: the figure counts as if the stream had never held it.
        long reservoir = Math.Max(0, start - _previousEnd - _lastLost);
        long begin = start - mainDataBegin;
        long mainEnd = begin + mainDataLength;
        bool gapBefore = _gapPending || (_frameEnd is { } previousFrameEnd && previousFrameEnd != frameOffset && (hop?.Invoke(previousFrameEnd) ?? previousFrameEnd) != frameOffset);
        int earlierAreas = _recent.Count;
        if (dataLength > 0)
        {
            _recent.Add(new Area(start, dataLength, dataOffset, isHeaderFrame, gapBefore, _junk));
        }

        _gapPending = dataLength == 0 && gapBefore;
        _frameEnd = frameEnd;
        _lastLost = lostBytes;

        MainDataProblem problem = MainDataProblem.None;
        if (begin < 0)
        {
            problem = MainDataProblem.BeforeStream;
        }
        else if (mainDataBegin > reservoir)
        {
            problem = MainDataProblem.Overlap;
        }
        else if (begin < start && _recent.Any(a => a.IsHeaderFrame && begin < a.Start + a.Length))
        {
            // Before the gap test: main data that reaches into the header frame says the stream was cut and the header written afterwards, even where junk lies between.
            problem = MainDataProblem.InHeaderFrame;
        }
        else if (begin < start && CrossesGap(begin, gapBefore, earlierAreas))
        {
            problem = MainDataProblem.AcrossGap;
        }

        long ownStart = Math.Max(Math.Max(begin, _previousEnd), 0);
        long ownEnd = Math.Min(mainEnd, end);
        bool isLost = IsLost(begin, start, earlierAreas, _junk, minimumFrameBytes);
        int earlier = 0;
        foreach (Area area in _recent)
        {
            long from = Math.Max(ownStart, area.Start);
            long to = Math.Min(ownEnd, area.Start + area.Length);
            if (from < to)
            {
                runs.Add(new MainDataRun(area.FileOffset + (from - area.Start), (int)(to - from), owner));
                earlier += area.Start < start ? (int)(to - from) : 0;
            }
        }

        _previousEnd = Math.Max(_previousEnd, ownEnd);
        _position = end;
        _recent.RemoveAll(a => a.Start + a.Length <= _position - Reach);

        _junk = dataLength == 0 ? _junk : 0;
        return new MainDataPlacement(reservoir, earlier, problem, mainEnd > end && !truncated, isLost, mainDataBegin);
    }

    // Whether the bytes from begin to start are not all there: the stream positions between the kept areas are the missing parts of cut frames, and junk of at least a
    // smallest frame in between could have held a frame.
    private bool IsLost(long begin, long start, int earlierAreas, long currentJunk, int minimumFrameBytes)
    {
        if (begin >= start || begin < 0)
        {
            return false;
        }

        long covered = 0;
        long junk = currentJunk;
        for (int j = earlierAreas - 1; j >= 0; j--)
        {
            Area area = _recent[j];
            if (area.Start + area.Length > begin)
            {
                covered += Math.Min(start, area.Start + area.Length) - Math.Max(begin, area.Start);
            }

            if (area.Start <= begin)
            {
                break;
            }

            junk += area.JunkBefore;
        }

        return covered < start - begin || junk >= minimumFrameBytes;
    }

    // Whether main data starting at stream position begin lies in a frame before a gap: the gap
    // before the current frame, or one before an earlier frame that begin lies before.
    private bool CrossesGap(long begin, bool gapBefore, int earlierAreas)
    {
        if (gapBefore)
        {
            return true;
        }

        for (int j = earlierAreas - 1; j >= 0; j--)
        {
            if (_recent[j].Start <= begin)
            {
                return false;
            }

            if (j > 0 && _recent[j].HasGapBefore)
            {
                return true;
            }
        }

        return false;
    }

    // A frame's data in the reservoir's byte stream and in the file, and whether a gap or a tag
    // lies between it and the frame before it.
    private readonly record struct Area(long Start, int Length, long FileOffset, bool IsHeaderFrame, bool HasGapBefore, long JunkBefore);
}
