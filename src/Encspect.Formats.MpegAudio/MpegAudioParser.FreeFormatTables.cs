namespace Encspect.Formats.MpegAudio;

public sealed partial class MpegAudioParser
{
    // Which allocation table a free-format Layer II stream takes. ISO/IEC 11172-3 lists free format with Tables B.2a (48 kHz) and B.2b (44.1 and 32 kHz), whatever the
    // bitrate the frame length gives, and TwoLAME writes so. Some streams take the table of that bitrate, as for a frame that states it (2.4.3.3.1). The frame does not say
    // which, so the stream's first frames are read both ways, and the standard's table stays unless the other one reads clearly better.

    // The frames read at most, and by how many frames one reading must be ahead: a damaged frame then does not decide.
    internal const int FreeTableLookAhead = 200;
    internal const int FreeTableMargin = 3;

    // The frames that all searches of one sniff, or of one parse, read at most: a full search for each stream a report keeps. After them the standard's table stays, so
    // that data made of thousands of chains or streams does not cost a full search for each. A search that decides after its first frames uses little of it.
    private const int MaxTableFrames = MaxStreams * FreeTableLookAhead;

    // How many frame lengths a lost header is looked past.
    private const int FreeTableResyncReach = 4;

    // True where the stream at position takes the tables of its real bitrate. Only Layer II free format can.
    internal static bool UsesRealBitrateTables(BlockReader blocks, long position, int freeLength, long end, ref int framesLeft)
    {
        if (!blocks.TryReadUInt32(position, out uint raw) || new MpegHeader(raw) is not { IsValid: true, IsFreeFormat: true, Layer: 2 } first)
        {
            return false;
        }

        // The frames whose CRC holds under one table or both count by it alone. Only where no frame of a stream holds one (no CRC, or an encoder that writes it wrong)
        // does the reading of the frames count.
        bool holdsCrc = false;
        int byCrc = 0;
        int byReading = 0;
        for (int frame = 0; frame < FreeTableLookAhead && framesLeft > 0 && position >= 0; frame++)
        {
            blocks.TryReadUInt32(position, out raw);
            var header = new MpegHeader(raw);
            int length = header.FrameLength(freeLength);
            if (position + length > end)
            {
                break;
            }

            framesLeft--;
            byte[] bytes = blocks.Read(position, length);
            MpegHeader real = header.WithFrameLength(length);
            if (Layer2AudioData.TableFor(real) != Layer2AudioData.TableFor(header))
            {
                bool isStandard = header.IsProtected && HoldsCrc(bytes, header);
                bool isReal = header.IsProtected && HoldsCrc(bytes, real);
                if (isStandard || isReal)
                {
                    holdsCrc = true;
                    byCrc += Vote(isStandard, isReal);
                }
                else
                {
                    byReading += Vote(ReadsCleanly(bytes, header), ReadsCleanly(bytes, real));
                }
            }

            if (Math.Abs(byCrc) >= FreeTableMargin || (!first.IsProtected && Math.Abs(byReading) >= FreeTableMargin))
            {
                break;
            }

            position = NextFreeFrame(blocks, position + length, first, freeLength, end);
        }

        return (holdsCrc ? byCrc : byReading) >= FreeTableMargin;
    }

    // 1 where only the real bitrate's table reads a frame, -1 where only the standard's does, else 0.
    private static int Vote(bool isStandard, bool isReal) => isStandard == isReal ? 0 : isReal ? 1 : -1;

    private static bool ReadsCleanly(byte[] bytes, MpegHeader header) =>
        Layer2AudioData.Read(bytes, header).End <= bytes.Length * 8 && UsesOnlySampleCodes(bytes, header);

    // The stream's next frame at position, or the first one behind it within a few frame lengths, or -1. One behind it counts only where another stands its length further on,
    // so a header in damaged bytes or a joined stream of another frame length gives no vote.
    private static long NextFreeFrame(BlockReader blocks, long position, MpegHeader stream, int freeLength, long end)
    {
        int length = stream.FrameLength(freeLength);
        long limit = Math.Min(end - 4, position + ((long)length * FreeTableResyncReach));
        for (long at = position; at <= limit; at++)
        {
            if (IsStreamHeader(blocks, at, stream, end, out MpegHeader found) && (at == position || at + found.FrameLength(freeLength) >= end - 4
                || IsStreamHeader(blocks, at + found.FrameLength(freeLength), stream, end, out _)))
            {
                return at;
            }
        }

        return -1;
    }

    private static bool IsStreamHeader(BlockReader blocks, long at, MpegHeader stream, long end, out MpegHeader header)
    {
        header = default;
        if (at + 4 > end || blocks.ByteAt(at) != 0xFF || !blocks.TryReadUInt32(at, out uint raw))
        {
            return false;
        }

        header = new MpegHeader(raw);
        return header.IsValid && header.IsSameStream(stream);
    }
}
