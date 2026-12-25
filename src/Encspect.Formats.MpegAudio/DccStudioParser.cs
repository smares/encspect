using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// DCC-Studio's .mpp files (docs/formats/dcc-studio.md): the sampling rate in kHz as a little-endian 16-bit word, then MPEG-1 Layer I frames at 384 kbps without a
// CRC, each in a record of one length: the frame itself at 32 and 48 kHz, 420 bytes at 44.1 kHz, where a frame of 416 bytes is followed by four filling bytes.
// The frames are read, reported and decoded by the MPEG audio parser's code; this parser only finds the layout.
public sealed class DccStudioParser : IFormatParser
{
    // The classes (docs/architecture.md, "Classes"): as an MPEG audio chain. The layout starts two bytes before the chain the MPEG audio parser finds in the same bytes,
    // so of the two this one wins (SniffResult.CompareByStart).
    private const int ChainClass = 90;

    // The records a chain needs where the data goes on after it, or where the rate field disagrees with the frames.
    private const int Records = 3;

    private static readonly MpegAudioParser Frames = new();

    public string Name => "DCC-Studio";

    public SniffResult Sniff(SniffContext context)
    {
        var blocks = new BlockReader(context.Reader);
        long start = context.Reader.Start;
        long end = context.Reader.End;
        if (MpegAudioParser.ReadRateField(blocks, start, end) is not { } field || !MpegAudioParser.IsDccRateField(field)
            || !MpegAudioParser.TryReadRecordHeader(blocks, start + 2, end, null, out MpegHeader first))
        {
            return SniffResult.None;
        }

        int frames = 0;
        long position = start + 2;
        while (frames < SniffResult.MaxFrames && MpegAudioParser.TryReadRecordHeader(blocks, position, end, first, out MpegHeader header) && position + MpegAudioParser.FrameBytes(header) <= end)
        {
            frames++;
            position += MpegAudioParser.RecordBytes(header);
        }

        bool isShort = frames > 0 && field == first.SampleRate / 1000 && MpegAudioParser.EndsWithin(blocks, position, end, first)
            && MpegAudioParser.AreWellFormedRecords(blocks, start + 2, frames);
        return frames >= Records || isShort ? new SniffResult(ChainClass, start, frames, End: Math.Min(position, end)) : SniffResult.None;
    }

    public void Parse(ParseContext context) => Frames.ParseRecords(context);
}
