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

    // The records a chain needs where the data goes on after it, where the rate field disagrees with the frames, or where records before it are damaged.
    private const int Records = 3;

    // The damaged records at the start that are looked past.
    private const int DamagedRecords = 8;

    private static readonly MpegAudioParser Frames = new();

    public string Name => "DCC-Studio";

    public SniffResult Sniff(SniffContext context)
    {
        var blocks = new BlockReader(context.Reader);
        long start = context.Reader.Start;
        long end = context.Reader.End;
        if (MpegAudioParser.ReadRateField(blocks, start, end) is not { } field || !MpegAudioParser.IsDccRateField(field))
        {
            return SniffResult.None;
        }

        // The records lie on a fixed grid, so a file whose first records are damaged is found by the ones after them.
        for (int damaged = 0; damaged <= DamagedRecords; damaged++)
        {
            long from = start + 2 + ((long)damaged * MpegAudioParser.RecordBytesOfField(field));
            if (!MpegAudioParser.TryReadRecordHeader(blocks, from, end, null, out MpegHeader first))
            {
                continue;
            }

            // At 32 and 48 kHz a record is the frame alone, so only the rate field tells the file from a stream with two bytes before it: it must agree.
            // It must also agree where records are skipped, since it gives their length.
            bool agrees = field == first.SampleRate / 1000;
            if (!agrees && (damaged > 0 || first.SampleRate != 44100))
            {
                continue;
            }

            int frames = 0;
            long position = from;
            while (frames < SniffResult.MaxFrames && MpegAudioParser.TryReadRecordHeader(blocks, position, end, first, out MpegHeader header) && position + MpegAudioParser.FrameBytes(header) <= end)
            {
                frames++;
                position += MpegAudioParser.RecordBytes(header);
            }

            bool isShort = damaged == 0 && frames > 0 && agrees && MpegAudioParser.EndsWithin(blocks, position, end, first)
                && MpegAudioParser.AreWellFormedRecords(blocks, from, frames);
            if (frames >= Records || isShort)
            {
                return new SniffResult(ChainClass, start, frames, End: Math.Min(position, end));
            }
        }

        return SniffResult.None;
    }

    public void Parse(ParseContext context) => Frames.ParseRecords(context);
}
