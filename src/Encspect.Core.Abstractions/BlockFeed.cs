namespace Encspect.Core;

// The parsers' side of the decoders "adpcm" and "gsm610": reads a data chunk of blocks in slices of whole blocks (and the bytes of a last block that the data cuts short as a slice of
// their own) and hands each to the session as a CodedFrame, with the position in samples that BlockCoding.SamplesIn gives. Like PcmFeed it reads nothing where the session decodes
// nothing.
public static class BlockFeed
{
    // The most bytes of a slice of whole blocks, or one block where that is more.
    public const int SliceBytes = 64 * 1024;

    // bytes bytes of blocks start at start in the reader's file.
    public static void Run(IDecodeSession session, ByteReader reader, long start, long bytes, BlockCoding coding, Node node)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(coding);
        ArgumentNullException.ThrowIfNull(node);
        if (!session.IsDecoding || coding.BlockBytes < 1 || bytes < 1 || start < reader.Start || start > reader.End)
        {
            return;
        }

        bytes = Math.Min(bytes, reader.End - start);
        long perSlice = Math.Max(1, SliceBytes / coding.BlockBytes) * coding.BlockBytes;
        byte[] buffer = [];
        long samples = 0;
        for (long done = 0; done < bytes && session.IsDecoding;)
        {
            int length = checked((int)Math.Min(perSlice, bytes - done));
            if (buffer.Length < length)
            {
                buffer = new byte[length];
            }

            long at = start + done;
            reader.Position = at;
            reader.Read(buffer.AsSpan(0, length));
            int count = (int)Math.Min(coding.SamplesIn(length), int.MaxValue);
            session.Decode(new CodedFrame(new MappedBytes(buffer.AsMemory(0, length), at), node.Name, samples, count) { Node = node });
            samples += count;
            done += length;
        }
    }
}
