using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Extension;

// An extension frame as the chain found it, or a gap (IsGap) of bytes that are no extension frame.
internal readonly struct ExtensionEntry
{
    private readonly long _length;
    private readonly byte _flags;

    private const byte GapFlag = 1;
    private const byte CrcFlag = 2;
    private const byte IdFlag = 4;

    public ExtensionEntry(long offset, long length, bool isGap, bool isCrcValid = false, bool isIdBitSet = false, int declared = 0, int storedCrc = 0)
    {
        StoredCrc = (ushort)storedCrc;
        Offset = offset;
        _length = length;
        _flags = (byte)((isGap ? GapFlag : 0) | (isCrcValid ? CrcFlag : 0) | (isIdBitSet ? IdFlag : 0));
        Declared = (ushort)declared;
    }

    public long Offset { get; }

    // The bytes there are: less than Declared for a frame the file ends inside.
    public long Length => _length;

    // ext_length.
    public ushort Declared { get; }

    // ext_crc_check.
    public ushort StoredCrc { get; }

    public bool IsGap => (_flags & GapFlag) != 0;

    public bool IsCrcValid => (_flags & CrcFlag) != 0;

    public bool IsIdBitSet => (_flags & IdFlag) != 0;

    public bool IsTruncated => !IsGap && Length < Declared;

    public ExtensionEntry CutAt(long end) => new(Offset, end - Offset, IsGap, IsCrcValid, IsIdBitSet, Declared, StoredCrc);

    public ExtensionEntry WithCrc(bool isValid) => new(Offset, Length, IsGap, isValid, IsIdBitSet, Declared, StoredCrc);

    public long End => Offset + Length;

    // The bytes of ext_data and ext_ancillary_data, after the header.
    public int DataLength => IsGap ? 0 : (int)Math.Max(Length - ExtensionChain.HeaderBytes, 0);
}

// The extension bitstream (ISO/IEC 13818-3 2.5.1.5, 2.5.2.10): a chain of frames of a 12-bit sync word 0x7FF, a CRC, an 11-bit length in bytes and an
// ID bit, then the data. The CRC, that of the Layer II frames, covers ext_length and what follows: 2.5.2.10 says 128 bits, or fewer where ext_data ends
// earlier; Philips' encoder covers 128 bits even then (the rest of a shorter frame), and mctoolamed checks them so. Where
// ext_data ends is not stated, so a frame on its own is taken to hold where the CRC does over the 128 bits (or the rest of a shorter frame), or over
// ext_length and the ID bit alone, that of a frame with no ext_data. A frame is
// taken by its sync word and length, where its CRC holds or the next sync word is at its end; otherwise the next frame whose CRC holds and that another
// frame or the end of the file follows is searched for, and the bytes before it are a gap.
internal sealed class ExtensionChain
{
    public const int HeaderBytes = 5;

    // The bits from the frame's start that the CRC covers at most: from ext_length (bit 28), 128 bits.
    private const int CrcStart = 28;
    private const int CrcEnd = CrcStart + 128;
    private const int DataStart = HeaderBytes * 8;

    private ExtensionChain()
    {
    }

    public ChunkedList<ExtensionEntry> Entries { get; } = new();

    public int Frames { get; private set; }

    public int CrcFailures { get; private set; }

    public int Gaps { get; private set; }

    // Whether the reading stopped before the end of the data, at the frames or the searched bytes a caller allows.
    public bool IsCapped { get; private set; }

    // Whether the CRC holds where ext_data has dataBits bits.
    public static bool CrcHolds(BlockReader blocks, in ExtensionEntry entry, int dataBits)
    {
        int covered = Math.Min(CrcEnd, DataStart + dataBits);
        return covered <= entry.Length * 8 && Crc16.ComputeBits(blocks.Read(entry.Offset, (covered + 7) / 8), CrcStart, covered - CrcStart) == entry.StoredCrc;
    }

    public static ExtensionChain Read(BlockReader blocks, long start, long end, CancellationToken cancellationToken, int maxFrames = int.MaxValue,
        long maxSearch = long.MaxValue)
    {
        var chain = new ExtensionChain();
        long position = start;
        for (int step = 0; position < end; step++)
        {
            if (step % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (chain.Frames >= maxFrames)
            {
                chain.IsCapped = true;
                break;
            }

            if (TryTake(blocks, position, end, out ExtensionEntry frame))
            {
                // A frame that no sync word follows may have lost bytes: where another frame starts inside the length it states, it ends there, cut.
                if (frame.End < end && !HasSync(blocks, frame.End)
                    && Search(blocks, position + HeaderBytes, frame.End, end, cancellationToken) is var inside and >= 0)
                {
                    frame = frame.CutAt(inside);
                }

                chain.Add(frame);
                position = frame.End;
                continue;
            }

            long limit = end - position > maxSearch ? position + maxSearch : end;
            long next = Search(blocks, position + 1, limit, end, cancellationToken);
            if (next < 0 && limit < end)
            {
                chain.IsCapped = true;
                break;
            }

            long gapEnd = next < 0 ? end : next;
            chain.Entries.Add(new ExtensionEntry(position, gapEnd - position, isGap: true));
            chain.Gaps++;
            position = gapEnd;
        }

        return chain;
    }

    private void Add(ExtensionEntry frame)
    {
        Entries.Add(frame);
        Frames++;
        CrcFailures += frame.IsCrcValid ? 0 : 1;
    }

    // The frame at position, where the chain takes it.
    private static bool TryTake(BlockReader blocks, long position, long end, out ExtensionEntry frame)
    {
        if (!TryReadFrame(blocks, position, end, out frame))
        {
            return false;
        }

        return frame.IsCrcValid || (!frame.IsTruncated && (frame.End == end || HasSync(blocks, frame.End)));
    }

    // The frame a sync word at position starts: its length of at least the header, its bytes cut at end.
    public static bool TryReadFrame(BlockReader blocks, long position, long end, out ExtensionEntry frame)
    {
        frame = default;
        if (position + HeaderBytes > end || !HasSync(blocks, position))
        {
            return false;
        }

        byte[] header = blocks.Read(position, HeaderBytes);
        int length = ((header[3] & 0x0F) << 7) | (header[4] >> 1);
        if (length < HeaderBytes)
        {
            return false;
        }

        long available = Math.Min(length, end - position);
        int stored = ((header[1] & 0x0F) << 12) | (header[2] << 4) | (header[3] >> 4);
        int covered = Math.Min(CrcEnd, length * 8);
        bool isValid = false;
        if (covered <= available * 8)
        {
            byte[] bytes = blocks.Read(position, (covered + 7) / 8);
            isValid = Crc16.ComputeBits(bytes, CrcStart, covered - CrcStart) == stored
                || Crc16.ComputeBits(bytes, CrcStart, DataStart - CrcStart) == stored;
        }

        frame = new ExtensionEntry(position, available, isGap: false, isValid, (header[4] & 1) != 0, length, stored);
        return true;
    }

    private static bool HasSync(BlockReader blocks, long position)
    {
        if (blocks.TryReadUInt32(position, out uint word))
        {
            return word >> 20 == 0x7FF;
        }

        return position >= blocks.Start && position + 2 <= blocks.End && blocks.Read(position, 2) is var bytes && bytes[0] == 0x7F && (bytes[1] & 0xF0) == 0xF0;
    }

    // The next frame from position on whose CRC holds and that a sync word or the end of the data follows, or -1.
    private static long Search(BlockReader blocks, long position, long limit, long end, CancellationToken cancellationToken)
    {
        for (long at = position; at < limit && at + HeaderBytes <= end; at++)
        {
            if ((at - position) % 65536 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (TryReadFrame(blocks, at, end, out ExtensionEntry frame) && frame.IsCrcValid
                && (frame.End >= end || HasSync(blocks, frame.End)))
            {
                return at;
            }
        }

        return -1;
    }
}
