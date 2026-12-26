namespace Encspect.Formats.Opus;

// One extension in the padding of a packet: where it lies in the padding, what it takes there (its ID byte, length bytes and data) and
// where its data lies. A repeated instance (RTE) has no ID byte.
internal readonly record struct ExtensionItem(int Id, int Frame, int Offset, int Size, int DataOffset, int DataLength, bool IsRepeated);

internal interface IExtensionVisitor
{
    void Visit(ReadOnlySpan<byte> padding, in ExtensionItem item);
}

// The extensions of Opus packet padding (draft-ietf-mlcodec-opus-extension-07, section 2): an ID byte of 7 bits of ID and a length
// flag L, IDs 3 to 31 short (no data or one byte), 32 to 127 long (the rest of the padding, or a coded length); 0 padding, 1 a frame
// separator, 2 "Repeat These Extensions". An extension that runs past the padding, or past the packet's last frame, is discarded with
// all that follows it (section 2.7), which is padding then.
internal static class OpusExtensions
{
    public const int OpusHd = 124;
    public const int Dred = 126;

    // DRED's experimental payload starts with 'D' and the draft's version number (draft-ietf-mlcodec-opus-dred-07, section 5).
    public static bool IsDredData(ReadOnlySpan<byte> data) => data.Length > 2 && data[0] == (byte)'D';

    public static void Walk<T>(ReadOnlySpan<byte> padding, int frames, ref T visitor, CancellationToken cancellationToken)
        where T : IExtensionVisitor
    {
        // A padding byte of 0 ends the extensions (section 2.1), so padding as RFC 6716 writes it, all zero, costs one look.
        if (padding.Length == 0 || padding[0] == 0 || frames <= 0)
        {
            return;
        }

        // The extensions the next RTE repeats (section 2.3): those since the start, the last frame advance or the last RTE, as
        // their ID bytes; the index of the last long one among them.
        var pending = new List<byte>();
        int lastLong = -1;
        int frame = 0;
        int position = 0;
        long steps = 0;
        while (position < padding.Length)
        {
            if (++steps % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int idByte = padding[position];
            int id = idByte >> 1;
            bool l = (idByte & 1) != 0;
            if (id == 0)
            {
                if (!l)
                {
                    return;
                }

                position++;
                continue;
            }

            if (id == 1)
            {
                int increment = 1;
                if (l)
                {
                    if (position + 1 >= padding.Length)
                    {
                        return;
                    }

                    increment = padding[position + 1];
                    position += 2;
                    if (increment == 0)
                    {
                        continue;
                    }
                }
                else
                {
                    position++;
                }

                frame += increment;
                if (frame >= frames)
                {
                    return;
                }

                pending.Clear();
                lastLong = -1;
                continue;
            }

            if (id == 2)
            {
                position++;
                if (!Repeat(padding, frames, frame, pending, lastLong, l, ref position, ref visitor, cancellationToken))
                {
                    return;
                }

                pending.Clear();
                lastLong = -1;
                if (!l && ++frame >= frames)
                {
                    return;
                }

                continue;
            }

            if (!Payload(padding, position + 1, id, l, rest: padding.Length, out int dataStart, out int dataLength))
            {
                return;
            }

            visitor.Visit(padding, new ExtensionItem(id, frame, position, dataStart + dataLength - position, dataStart, dataLength, false));
            position = dataStart + dataLength;
            if (id >= 32)
            {
                lastLong = pending.Count;
            }

            pending.Add((byte)idByte);
        }
    }

    // The data of one extension starting at start (after its ID byte): false where it does not fit. rest is where the data of a long
    // extension without a length ends.
    private static bool Payload(ReadOnlySpan<byte> padding, int start, int id, bool l, int rest, out int dataStart, out int dataLength)
    {
        dataStart = start;
        dataLength = 0;
        if (id < 32)
        {
            dataLength = l ? 1 : 0;
        }
        else if (!l)
        {
            dataLength = rest - start;
            return dataLength >= 0;
        }
        else
        {
            long length = 0;
            int value;
            do
            {
                if (dataStart >= padding.Length)
                {
                    return false;
                }

                value = padding[dataStart++];
                length += value;
            }
            while (value == 255);

            if (length > padding.Length - dataStart)
            {
                return false;
            }

            dataLength = (int)length;
        }

        return dataStart + dataLength <= padding.Length;
    }

    // The payloads of the repeats follow the RTE byte, frame by frame. All long ones are coded with a length but the last of the last
    // frame, which takes the RTE's flag; without a length it leaves room for the short ones after it.
    private static bool Repeat<T>(ReadOnlySpan<byte> padding, int frames, int frame, List<byte> pending, int lastLong, bool rteL, ref int position, ref T visitor,
        CancellationToken cancellationToken)
        where T : IExtensionVisitor
    {
        if (pending.Count == 0)
        {
            return true;
        }

        // A repeat takes no byte for a flag without data, so one RTE byte stands for up to 47 instances of each (section 4); the
        // visits stay under 48 times the padding's bytes.
        int trailing = 0;
        for (int i = lastLong + 1; i < pending.Count; i++)
        {
            if (pending[i] >> 1 < 32)
            {
                trailing += pending[i] & 1;
            }
        }

        for (int target = frame + 1; target < frames; target++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < pending.Count; i++)
            {
                int id = pending[i] >> 1;
                bool l = (pending[i] & 1) != 0;
                int rest = padding.Length;
                if (id >= 32)
                {
                    l = true;
                    if (!rteL && target == frames - 1 && i == lastLong)
                    {
                        l = false;
                        rest = padding.Length - trailing;
                    }
                }

                if (!Payload(padding, position, id, l, rest, out int dataStart, out int dataLength))
                {
                    return false;
                }

                visitor.Visit(padding, new ExtensionItem(id, target, position, dataStart + dataLength - position, dataStart, dataLength, true));
                position = dataStart + dataLength;
            }
        }

        return true;
    }
}
