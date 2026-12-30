using Encspect.Core;

namespace Encspect.Formats.Asf;

public sealed partial class AsfParser
{
    // The largest media object put together in memory; a stream that states more is not followed.
    private const int MaxMediaObject = 1 << 24;

    // The second pass over the Data Object, for the codec: one stream's media objects, each put
    // together from the payloads that carry it (a media object may be fragmented across packets and
    // shares them with other streams), in the order they complete. A compressed payload's
    // sub-payloads are media objects of their own (section 5.2.3.2). The packets are read again from
    // the file, one at a time, as the codec asks for objects. A walk that only counts the bytes the objects hold (the PCM route, which counts before the decoder
    // runs, so that the findings do not wait for it) passes report as false in its second walk, so that the findings are made once.
    //
    // An incomplete object (the file ends inside it, the Data Object's stated end or the next object comes first) is handed over with the bytes
    // that arrived, flagged IsCut, after its finding (docs/design/samples-definition.md, "What containers hand over"); the object after a lost
    // one has FollowsGap. A fragment that does not continue an object (asf.fragment-order) and an object of an invalid size are dropped.
    private static IEnumerable<MappedBytes> MediaObjects(State state, int streamNumber, bool report = true)
    {
        ByteReader reader = state.Reader;
        FindingCollector? findings = report ? state.Findings : null;
        Node anchor = state.DataNode!;
        int packetSize = state.PacketSize;
        byte[] buffer = new byte[Math.Max(packetSize, 1024)];
        var packet = new ParsedPacket();
        long position = state.PacketsStart;
        long end = state.PacketsEnd;
        int readSize = packetSize > 0 ? packetSize : 1 << 16;

        byte[]? data = null;
        var ranges = new List<ByteRange>();
        uint number = 0;
        int collected = 0;

        // The object's stated size; its buffer grows with the fragments that arrive, so a packet that states a
        // large object and never delivers it costs what it holds, not what it states.
        int total = 0;
        bool followsGap = false;
        bool objectGap = false;
        uint previousNumber = 0;
        bool hasPrevious = false;

        // A media object number that skips forward means media objects the file does not hold: a loss before this object.
        void CheckNumber(uint next, int numberType)
        {
            if (hasPrevious && SkipsAhead(previousNumber, next, NumberWidth(numberType)))
            {
                findings?.Add(Severity.Warning, "asf.object-missing", streamNumber, anchor, n =>
                    $"{(n == 1 ? "A media object number of stream" : $"{Counts.Number(n)} media object numbers of stream")} {streamNumber} {(n == 1 ? "skips" : "skip")} ahead, so media objects are missing from the file; {(n == 1 ? "the object" : "the objects")} after the gap {(n == 1 ? "is" : "are")} handed to the codec's parser flagged as following a loss.");
                followsGap = true;
            }

            previousNumber = next;
            hasPrevious = true;
        }

        while (position < end)
        {
            reader.CancellationToken.ThrowIfCancellationRequested();
            long remaining = end - position;
            if (remaining < 2)
            {
                break;
            }

            int count = (int)Math.Min(readSize, remaining);
            if (buffer.Length < count)
            {
                buffer = new byte[count];
            }

            reader.Position = position;
            reader.Read(buffer.AsSpan(0, count));
            PacketParser.Parse(buffer.AsSpan(0, count), packetSize, packet, state.PacketSizeIsFixed);
            if (!state.PacketSizeIsFixed && packet.PacketLength > count && packet.PacketLength <= MaxPacketSize && packet.PacketLength <= remaining)
            {
                count = packet.PacketLength;
                if (buffer.Length < count)
                {
                    buffer = new byte[count];
                }

                reader.Position = position;
                reader.Read(buffer.AsSpan(0, count));
                PacketParser.Parse(buffer.AsSpan(0, count), packetSize, packet, state.PacketSizeIsFixed);
            }

            int length = StepOf(state, packet, count, remaining);

            foreach (PayloadView payload in packet.Payloads)
            {
                if (payload.StreamNumber != streamNumber)
                {
                    continue;
                }

                // A whole object that starts, plain or compressed, cuts off the one still open.
                if (data is not null && (payload.IsCompressed || payload.OffsetOrTime == 0))
                {
                    bool hasBytes = collected > 0;
                    findings?.Add(Severity.Warning, "asf.object-incomplete", streamNumber, hasBytes ? "next" : "next-empty", anchor, n =>
                        $"{(n == 1 ? "A media object of stream" : $"{Counts.Number(n)} media objects of stream")} {streamNumber} {(n == 1 ? "ends" : "end")} before all of its bytes arrive: the next one starts first. {Handed(n, hasBytes)}");
                    if (hasBytes)
                    {
                        yield return new MappedBytes(data.AsMemory(0, collected), ranges) { IsCut = true, FollowsGap = objectGap };
                    }

                    data = null;
                    ranges = [];
                    followsGap = true;
                }

                int numberType = (packet.PropertyFlags >> 4) & 3;
                if (payload.IsCompressed)
                {
                    uint subNumber = payload.ObjectNumber;
                    foreach ((MappedBytes? sub, bool isCut) in SubPayloads(buffer, position, payload))
                    {
                        // A sub-payload that is not handed over still has its number: the file holds it.
                        CheckNumber(subNumber, numberType);
                        if (sub is { } bytes)
                        {
                            yield return followsGap ? new MappedBytes(bytes.Data, bytes.FileStart) { FollowsGap = true } : bytes;
                            followsGap = false;
                        }
                        else if (isCut)
                        {
                            followsGap = true;
                        }

                        // Each sub-payload's number is one more than the one before it (section 5.2.3.2), within the field's width.
                        subNumber = (subNumber + 1) & (uint.MaxValue >> (32 - (8 * Math.Max(1, NumberWidth(numberType)))));
                    }

                    continue;
                }

                long dataOffset = position + payload.DataPosition;
                uint offset = payload.OffsetOrTime;
                uint size = payload.ReplicatedLength >= 8 ? payload.ObjectSize : (offset == 0 ? (uint)payload.DataLength : 0);
                if (offset == 0)
                {
                    if (size == 0 || size > MaxMediaObject)
                    {
                        findings?.Add(Severity.Warning, "asf.object-size-invalid", streamNumber, anchor, n =>
                            $"{(n == 1 ? "A media object of stream" : $"{Counts.Number(n)} media objects of stream")} {streamNumber} state{(n == 1 ? "s" : string.Empty)} a size of 0 or more than {Counts.Number(MaxMediaObject)} bytes; {(n == 1 ? "it is" : "they are")} not followed.");
                        followsGap = true;
                        continue;
                    }

                    CheckNumber(payload.ObjectNumber, numberType);

                    // A loss that happens while the object is open belongs to the next one.
                    objectGap = followsGap;
                    followsGap = false;
                    total = (int)size;
                    data = new byte[Math.Min(total, Math.Max(payload.DataLength, 1))];
                    ranges.Clear();
                    collected = 0;
                    number = payload.ObjectNumber;
                }
                else if (data is null || payload.ObjectNumber != number || offset != collected)
                {
                    findings?.Add(Severity.Warning, "asf.fragment-order", streamNumber, anchor, n =>
                        $"{(n == 1 ? "A fragment of a media object of stream" : $"{Counts.Number(n)} fragments of media objects of stream")} {streamNumber} {(n == 1 ? "does" : "do")} not continue the object before {(n == 1 ? "it" : "them")}; {(n == 1 ? "it is" : "they are")} dropped.");
                    followsGap = true;
                    continue;
                }

                int take = Math.Min(payload.DataLength, total - collected);
                if (take < payload.DataLength)
                {
                    findings?.Add(Severity.Warning, "asf.fragment-overrun", streamNumber, anchor, n =>
                        $"{(n == 1 ? "A fragment" : $"{Counts.Number(n)} fragments")} of stream {streamNumber} {(n == 1 ? "holds" : "hold")} more bytes than the media object's size leaves; the rest is dropped.");
                }

                if (data!.Length < collected + take)
                {
                    Array.Resize(ref data, (int)Math.Min(total, Math.Max(collected + take, data.Length * 2L)));
                }

                buffer.AsSpan(payload.DataPosition, take).CopyTo(data.AsSpan(collected));
                if (take > 0)
                {
                    ranges.Add(new ByteRange(dataOffset, take));
                }

                collected += take;
                if (collected == total)
                {
                    yield return new MappedBytes(data, ranges) { FollowsGap = objectGap };
                    data = null;
                    ranges = [];
                }
            }

            position += length;
        }

        if (data is not null)
        {
            bool isEndOfFile = end >= reader.Start + reader.Length;
            bool hasBytes = collected > 0;
            if (isEndOfFile)
            {
                findings?.Add(Severity.Warning, "asf.object-incomplete", streamNumber, hasBytes ? "file" : "file-empty", anchor, n =>
                    $"{(n == 1 ? "A media object of stream" : $"{Counts.Number(n)} media objects of stream")} {streamNumber} {(n == 1 ? "ends" : "end")} before all of its bytes arrive: the file ends inside {(n == 1 ? "it" : "them")}. {Handed(n, hasBytes)}");
            }
            else
            {
                findings?.Add(Severity.Warning, "asf.object-incomplete", streamNumber, hasBytes ? "end" : "end-empty", anchor, n =>
                    $"{(n == 1 ? "A media object of stream" : $"{Counts.Number(n)} media objects of stream")} {streamNumber} {(n == 1 ? "ends" : "end")} before all of its bytes arrive: the data ends first. {Handed(n, hasBytes)}");
            }

            if (hasBytes)
            {
                yield return new MappedBytes(data.AsMemory(0, collected), ranges) { IsCut = true, FollowsGap = objectGap };
            }
        }
    }

    private static string Handed(int count, bool hasBytes) => hasBytes
        ? $"{(count == 1 ? "Its bytes are" : "Their bytes are")} handed to the codec's parser as they are, flagged cut."
        : $"{(count == 1 ? "None of its bytes arrived" : "None of their bytes arrived")}, so nothing is handed over.";

    // The width in bytes of a Media Object Number Length Type (section 5.2.2); 0 is no number.
    private static int NumberWidth(int lengthType) => lengthType == 3 ? 4 : lengthType;

    // Whether next leaves out a number after previous. The field wraps at its width, so a smaller number also skips ahead where the step forward to it, across the wrap, is less than
    // half the field's range; further than that it reads as a step back, as after a restart of the numbering.
    private static bool SkipsAhead(uint previous, uint next, int width)
    {
        if (width == 0)
        {
            return false;
        }

        if (next >= previous)
        {
            return next - previous > 1;
        }

        long range = 1L << (8 * width);
        long step = next + range - previous;
        return step > 1 && step < range / 2;
    }

    // The sub-payloads of a compressed payload: a length byte and that many bytes each. An empty one, and one whose length runs past the payload's end (cut, the last one read),
    // has no bytes to hand over.
    private static IEnumerable<(MappedBytes? Bytes, bool IsCut)> SubPayloads(byte[] packet, long packetOffset, PayloadView payload)
    {
        int at = payload.DataPosition;
        int end = payload.DataPosition + payload.DataLength;
        while (at < end)
        {
            int length = packet[at];
            at++;
            if (at + length > end)
            {
                yield return (null, true);
                yield break;
            }

            if (length == 0)
            {
                yield return (null, false);
                continue;
            }

            yield return (new MappedBytes(packet.AsMemory(at, length).ToArray(), packetOffset + at), false);
            at += length;
        }
    }
}
