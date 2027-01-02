using System.Text;
using Encspect.Core;

namespace Encspect.Formats.Aac;

internal sealed partial class BlockReader
{
    // The same bound the decoder puts on the sum of a list's gain elements.
    private const int CouplingExponentLimit = 60 * 128;

    // A coupling gain of 2^(-exponent * 2^scale / 8), cc_scale being 2^(1/8), 2^(1/4), 2^(1/2) or 2 (ISO/IEC 13818-7:2006/Cor.1:2009 12.3.3 for the minus), with the exponent
    // clamped to 64 octaves; the decoder further holds a gain to 10^8 (160 dB), which the figure does not.
    private void NoteCouplingGain(int exponent, int scale) => _recorder?.CouplingGain(Math.Clamp(-exponent * (1 << scale), -512, 512));

    // Printable text in a payload is shown when it runs at least this long.
    private const int MinimumText = 4;

    // A payload without text longer than this is cut from a skeleton; shorter ones stay, so their
    // nodes show their bytes.
    private const int KeptPayload = 16;

    // coupling_channel_element (ISO/IEC 14496-3 4.4.2): the elements it is coupled to, its
    // domain and gain scale, an individual_channel_stream and the gain element lists, Huffman-coded
    // with the scalefactor codebook.
    private void Coupling(ref AacBits bits, Node? parent, int start)
    {
        Node? n = Scratch();
        try
        {
            Head(n, 2, start);
            int tag = (int)bits.Read(4);
            Field(n, "Element Instance Tag", start + 3, start + 7, NodeValue.Integer(tag), Explain.ElementInstanceTag);
            int at = bits.Original;
            bool independent = bits.ReadBit();
            _lastCceIsIndependent = independent;
            Field(n, "IsIndependentlySwitched", at, at + 1, NodeValue.Boolean(independent), Explain.CceIndependentlySwitched);
            if (!independent && _setup.ObjectType == 4)
            {
                Soft("aac.ltp-with-dependent-coupling", "a dependently switched coupling channel element in a stream of the object type AAC LTP, where ISO/IEC 14496-3 4.6.7.4.3 allows none", at, at + 1, "IsIndependentlySwitched");
            }

            int coupled = (int)bits.Read(3) + 1;
            Field(n, "Coupled Elements", at + 1, at + 4, NodeValue.Integer(coupled), Explain.CceCoupledElements);
            int lists = 0;
            int[] targets = new int[coupled * BlockRecord.CceTargetInts];
            for (int c = 0; c < coupled; c++)
            {
                int targetStart = bits.Original;
                lists++;
                bool pair = bits.ReadBit();
                int targetTag = (int)bits.Read(4);
                string channels = string.Empty;
                int leftFlag = 0;
                int rightFlag = 0;
                if (pair)
                {
                    bool left = bits.ReadBit();
                    bool right = bits.ReadBit();
                    leftFlag = left ? 1 : 0;
                    rightFlag = right ? 1 : 0;
                    lists += left && right ? 1 : 0;
                    channels = left && right ? ", both channels" : left ? ", left channel" : right ? ", right channel" : ", no channel";
                }

                targets[(c * BlockRecord.CceTargetInts)] = pair ? 1 : 0;
                targets[(c * BlockRecord.CceTargetInts) + 1] = targetTag;
                targets[(c * BlockRecord.CceTargetInts) + 2] = leftFlag;
                targets[(c * BlockRecord.CceTargetInts) + 3] = rightFlag;
                Field(n, "Target", targetStart, bits.Original, n is null ? null : $"{(pair ? "CPE" : "SCE")} {targetTag}{channels}", Explain.CceTarget);
            }

            at = bits.Original;
            int domain = (int)bits.Read(1);
            Field(n, "Coupling Domain", at, at + 1, domain == 0 ? "0 (before TNS)" : "1 (after TNS)", Explain.CceDomain);
            int sign = (int)bits.Read(1);
            Field(n, "Gain Element Sign", at + 1, at + 2, NodeValue.Integer(sign), Explain.CceGainSign);
            int scale = (int)bits.Read(2);
            Field(n, "Gain Element Scale", at + 2, at + 4, NodeValue.Integer(scale), Explain.CceGainScale);
            _lastChannelElement = 2;
            _lastChannelTag = tag;
            NoteAudioElement(tag);
            Ics ics = _ics[0];
            ics.Slot = _store?.BeginCoupling(BlockRecord.KindCoupling, tag) ?? -1;
            _hasCoupling = true;
            _recorder?.Coupling(independent, domain);
            if (_store is not null && ics.Slot >= 0)
            {
                Span<int> header = _store.At(ics.Slot);
                header[BlockRecord.CceIndependent] = independent ? 1 : 0;
                header[BlockRecord.CceDomain] = domain;
                header[BlockRecord.CceSign] = sign;
                header[BlockRecord.CceScale] = scale;
                header[BlockRecord.CceTargets] = coupled;
                header[BlockRecord.CceLists] = lists;
                targets.CopyTo(header.Slice(BlockRecord.CceTarget, targets.Length));
            }

            ChannelStream(ref bits, n, ics, false, 0, "Channel", bits.Original);
            int gainsStart = bits.Original;
            int length;
            if (bits.IsSkeleton)
            {
                length = lists > 1 ? Cut(ref bits, CutKind.Gains) : 0;
            }
            else
            {
                for (int c = 1; c < lists; c++)
                {
                    int sum = 0;
                    bool common = independent || bits.ReadBit();
                    int slot = _store is not null && ics.Slot >= 0 ? _store.BeginCoupling(BlockRecord.KindCouplingGain, c) : -1;
                    Span<int> gain = slot >= 0 ? _store!.At(slot) : default;
                    if (common)
                    {
                        int value = Codebooks.Scalefactor.Decode(ref bits) - 60;
                        NoteCouplingGain(value, scale);
                        if (slot >= 0)
                        {
                            gain[BlockRecord.Flags] = BlockRecord.GainCommon;
                            gain[BlockRecord.GlobalGain] = value;
                        }

                        continue;
                    }

                    for (int g = 0; g < ics.Groups; g++)
                    {
                        for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
                        {
                            if (ics.Codebooks[(g * MaxBands) + sfb] != 0)
                            {
                                int value = Codebooks.Scalefactor.Decode(ref bits) - 60;

                                // The gain elements of a list add up; with a sign the lowest bit of the sum is the sign and the rest the exponent (4.6.8.3.3).
                                sum = Math.Clamp(sum + value, -CouplingExponentLimit, CouplingExponentLimit);
                                NoteCouplingGain(sign != 0 ? sum >> 1 : sum, scale);
                                if (slot >= 0)
                                {
                                    gain[BlockRecord.ScaleFactors + (g * MaxBands) + sfb] = value;
                                }
                            }
                        }
                    }
                }

                length = bits.Original - gainsStart;
                if (lists > 1)
                {
                    _cuts.Add(new BlockCut(CutKind.Gains, gainsStart, length, -1));
                }
            }

            if (lists > 1)
            {
                Field(n, "Gain Element Lists", gainsStart, gainsStart + length, NodeValue.Integer(lists - 1), Explain.CceGainLists);
            }

            _elements.Add(new ElementSpan(2, start, bits.Original, -1));
            if (_setup.ChannelConfiguration > 0)
            {
                Soft("aac.coupling-without-program",
                    $"a coupling channel element, which channel configuration {_setup.ChannelConfiguration} does not provide for",
                    start, start + 3, "Element ID");
            }

            if (parent is not null)
            {
                Close(parent, n!, "CCE", start, bits.Original, $"coupling channel element, tag {tag}", Explain.CceElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "CCE", start, bits, "coupling channel element", Explain.CceElement);
        }
    }

    // data_stream_element (ISO/IEC 14496-3 4.4.2): bytes for the application, which
    // decoders skip, byte-aligned to the raw data block where its flag says so.
    private void DataStream(ref AacBits bits, Node? parent, int start)
    {
        Node? n = Scratch();
        try
        {
            Head(n, 4, start);
            int tag = (int)bits.Read(4);
            Field(n, "Element Instance Tag", start + 3, start + 7, NodeValue.Integer(tag), Explain.ElementInstanceTag);
            bool aligned = bits.ReadBit();
            Field(n, "IsByteAligned", start + 7, start + 8, NodeValue.Boolean(aligned), Explain.DseByteAligned);
            int count = (int)bits.Read(8);
            Field(n, "Count", start + 8, start + 16, NodeValue.Integer(count, "bytes"), Explain.DseCount);
            if (count == 255)
            {
                int extra = (int)bits.Read(8);
                Field(n, "Escape Count", start + 16, start + 24, NodeValue.Integer(extra), Explain.DseEscapeCount);
                count += extra;
            }

            if (aligned)
            {
                bits.Align(_anchor);
            }

            DataBytes(ref bits, n, count, start, tag);
            _elements.Add(new ElementSpan(4, start, bits.Original, -1));
            if (_tally is not null)
            {
                _tally.DataStreamBytes += count;
            }

            if (parent is not null)
            {
                Close(parent, n!, "DSE", start, bits.Original, $"data stream element, tag {tag}, {Counts.Bytes(count)}", Explain.DataStreamElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "DSE", start, bits, "data stream element", Explain.DataStreamElement);
        }
    }

    // A payload of bytes: the bytes and any text they hold. A long one without text is cut; every
    // payload notes a cut, empty where it is kept, so a skeleton knows which it was.
    private void Payload(ref AacBits bits, Node? n, int length, string name, string description, bool inBytes = true, bool whole = false)
    {
        int start = bits.Original;
        bool kept = true;
        if (length < 0 || (long)start + length > bits.Bound)
        {
            throw new BlockOverrun();
        }

        if (bits.IsSkeleton)
        {
            (_, int cut, _) = bits.TakeCut();
            kept = cut == 0;
        }

        if (kept)
        {
            bits.Skip(length);
            (int textStart, int textLength) = FindText(ref bits, start, start + length);
            if (textLength > 0)
            {
                string text = TextAt(ref bits, textStart, textLength);
                n?.Add(_where.Bits(name, start, start + length, inBytes ? NodeValue.Integer(length / 8, "bytes") : NodeValue.Integer(length, "bits"), description));
                n?.Add(_where.Bits("Text", textStart * 8, (textStart + textLength) * 8, text, Explain.ElementText));
                if (_tally is not null)
                {
                    _tally.Texts++;
                    if (_tally.FirstText is null)
                    {
                        _tally.FirstText = text;
                        _tally.FirstTextBlock = _block;
                    }
                }

                if (!bits.IsSkeleton)
                {
                    _cuts.Add(new BlockCut(CutKind.Payload, start, 0, -1));
                }

                return;
            }

            if (!bits.IsSkeleton)
            {
                bool cut = !whole && length > KeptPayload * 8;
                _cuts.Add(new BlockCut(CutKind.Payload, start, cut ? length : 0, -1));
            }
        }

        if (n is not null && length > 0)
        {
            n.Add(_where.Bits(name, start, start + length, inBytes ? NodeValue.Integer(length / 8, "bytes") : NodeValue.Integer(length, "bits"), description));
        }
    }

    // The longest run of printable ASCII in the whole bytes of [start, end), counted from the start
    // of the access unit, which encoders that sign their streams write byte-aligned: its first byte
    // and length, or a length of 0.
    private static (int Start, int Length) FindText(ref AacBits bits, int start, int end)
    {
        int first = (start + 7) / 8;
        int last = end / 8;
        int best = -1;
        int bestLength = 0;
        int run = -1;
        for (int i = first; i <= last; i++)
        {
            bool printable = i < last && bits.ByteAt(i * 8) is >= 0x20 and < 0x7F;
            if (printable && run < 0)
            {
                run = i;
            }
            else if (!printable && run >= 0)
            {
                if (i - run > bestLength)
                {
                    (best, bestLength) = (run, i - run);
                }

                run = -1;
            }
        }

        return bestLength >= MinimumText ? (best, bestLength) : (0, 0);
    }

    private static string TextAt(ref AacBits bits, int start, int length)
    {
        var builder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            builder.Append((char)bits.ByteAt((start + i) * 8));
        }

        return builder.ToString();
    }

    // program_config_element (4.4.1.1) inside a raw data block, where channel configuration 0
    // leaves the layout to it; its comment is byte-aligned to the block.
    private void ProgramConfig(ref AacBits bits, Node? parent, int start)
    {
        Node? n = Scratch();
        try
        {
            Head(n, 5, start);
            int at = bits.Original;
            Field(n, "Element Instance Tag", at, at + 4, NodeValue.Integer(bits.Read(4)), Explain.PceTag);
            long objectType = bits.Read(2);
            Field(n, "Object Type", at + 4, at + 6, n is null ? null : $"{objectType} ({AacTables.ObjectTypeName((int)objectType + 1)})", Explain.PceObjectType);
            long rateIndex = bits.Read(4);
            Field(n, "Sample Rate", at + 6, at + 10, n is null ? null : AacTables.SampleRate((int)rateIndex) is { } rate ? NodeValue.Integer(rate, "Hz") : $"{rateIndex} (reserved)",
                Explain.PceSampleRate);
            int front = (int)bits.Read(4);
            Field(n, "Front Channel Elements", at + 10, at + 14, NodeValue.Integer(front), Explain.FrontElements);
            int side = (int)bits.Read(4);
            Field(n, "Side Channel Elements", at + 14, at + 18, NodeValue.Integer(side), Explain.SideElements);
            int back = (int)bits.Read(4);
            Field(n, "Back Channel Elements", at + 18, at + 22, NodeValue.Integer(back), Explain.BackElements);
            int lfe = (int)bits.Read(2);
            Field(n, "LFE Channel Elements", at + 22, at + 24, NodeValue.Integer(lfe), Explain.LfeElements);
            int data = (int)bits.Read(3);
            Field(n, "Associated Data Elements", at + 24, at + 27, NodeValue.Integer(data), Explain.DataElements);
            int coupling = (int)bits.Read(4);
            Field(n, "Valid Coupling Channel Elements", at + 27, at + 31, NodeValue.Integer(coupling), Explain.CouplingElements);
            Mixdown(ref bits, n, "HasMonoMixdown", Explain.HasMonoMixdown, "Mono Mixdown Element", Explain.MonoMixdown, 4);
            Mixdown(ref bits, n, "HasStereoMixdown", Explain.HasStereoMixdown, "Stereo Mixdown Element", Explain.StereoMixdown, 4);
            int matrix = bits.Original;
            bool hasMatrix = bits.ReadBit();
            Field(n, "HasMatrixMixdown", matrix, matrix + 1, NodeValue.Boolean(hasMatrix), Explain.HasMatrixMixdown);
            if (hasMatrix)
            {
                Field(n, "Matrix Mixdown Index", matrix + 1, matrix + 3, NodeValue.Integer(bits.Read(2)), Explain.MatrixMixdown);
                Field(n, "HasPseudoSurround", matrix + 3, matrix + 4, NodeValue.Boolean(bits.ReadBit()), Explain.PseudoSurround);
            }

            int channels = lfe;
            var lists = new List<(bool IsPair, int Tag)>[] { [], [], [] };
            foreach ((string position, int count, int list) in new[] { ("Front", front, 0), ("Side", side, 1), ("Back", back, 2) })
            {
                for (int i = 0; i < count; i++)
                {
                    int elementStart = bits.Original;
                    bool isPair = bits.ReadBit();
                    int tag = (int)bits.Read(4);
                    channels += isPair ? 2 : 1;
                    lists[list].Add((isPair, tag));
                    Field(n, $"{position} Element", elementStart, elementStart + 5, n is null ? null : $"{(isPair ? "CPE" : "SCE")} {tag}", Explain.PceChannelElement);
                }
            }

            var lfeTags = new List<int>();
            for (int i = 0; i < lfe; i++)
            {
                int tagStart = bits.Original;
                lfeTags.Add((int)bits.Read(4));
                Field(n, "LFE Element Tag", tagStart, tagStart + 4, NodeValue.Integer(lfeTags[^1]), Explain.LfeTag);
            }

            if (_tally is not null || _store is not null)
            {
                _blockProgram = ProgramConfigElement.Channels(lists[0], lists[1], lists[2], lfeTags);
                if (_store is not null)
                {
                    _store.Program = _blockProgram;
                }
            }

            for (int i = 0; i < data; i++)
            {
                int tagStart = bits.Original;
                Field(n, "Associated Data Element Tag", tagStart, tagStart + 4, NodeValue.Integer(bits.Read(4)), Explain.DataTag);
            }

            for (int i = 0; i < coupling; i++)
            {
                int elementStart = bits.Original;
                bool independent = bits.ReadBit();
                int tag = (int)bits.Read(4);
                Field(n, "Coupling Element", elementStart, elementStart + 5, n is null ? null : $"CCE {tag}{(independent ? ", independently switched" : string.Empty)}",
                    Explain.CouplingElement);
            }

            bits.Align(_anchor);
            int commentStart = bits.Original;
            int comment = (int)bits.Read(8);
            Field(n, "Comment Length", commentStart, commentStart + 8, NodeValue.Integer(comment, "bytes"), Explain.CommentLength);
            if (comment > 0)
            {
                int textStart = bits.Original;
                bits.Skip(comment * 8);
                if (n is not null)
                {
                    var text = new StringBuilder(comment);
                    for (int i = 0; i < comment; i++)
                    {
                        text.Append((char)bits.ByteAt(textStart + (8 * i)));
                    }

                    n.Add(_where.Bits("Comment", textStart, bits.Original, text.ToString(), Explain.Comment));
                }
            }

            _elements.Add(new ElementSpan(5, start, bits.Original, -1));
            if (parent is not null)
            {
                Close(parent, n!, "PCE", start, bits.Original, $"program config element, {Counts.Of(channels, "channel", "channels")}", Explain.ProgramConfigElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "PCE", start, bits, "program config element", Explain.ProgramConfigElement);
        }
    }

    private void Mixdown(ref AacBits bits, Node? n, string flag, string flagDescription, string name, string description, int width)
    {
        int at = bits.Original;
        bool present = bits.ReadBit();
        Field(n, flag, at, at + 1, NodeValue.Boolean(present), flagDescription);
        if (present)
        {
            Field(n, name, at + 1, at + 1 + width, NodeValue.Integer(bits.Read(width)), description);
        }
    }

    // fill_element (ISO/IEC 14496-3 4.4.2.7): a count of bytes, with an escape count where it is 15, then
    // extension payloads until the bytes are used up.
    private void Fill(ref AacBits bits, Node? parent, int start)
    {
        Node? n = Scratch();
        string summary = "fill element";
        try
        {
            Head(n, 6, start);
            int count = (int)bits.Read(4);
            Field(n, "Count", start + 3, start + 7, NodeValue.Integer(count), Explain.FillCount);
            if (count == 15)
            {
                int extra = (int)bits.Read(8);
                Field(n, "Escape Count", start + 7, start + 15, NodeValue.Integer(extra), Explain.FillEscapeCount);
                count += extra - 1;
            }

            int end = bits.Original + (count * 8);
            // A skeleton knows its limit only up to its next cut; the pass that wrote it checked this.
            if (!bits.IsSkeleton && end > bits.OriginalLimit)
            {
                throw new BlockError("aac.element-past-end", $"declares {Counts.Of(count, "byte", "bytes")}, more than its access unit holds after it", null);
            }

            var types = new List<int>(1);
            int left = count;
            int sbrAt = -1;
            while (left > 0)
            {
                int payloadStart = bits.Original;
                int used = ExtensionPayload(ref bits, n, left, out int type);
                types.Add(type);
                if (type is 13 or 14 && sbrAt < 0)
                {
                    sbrAt = payloadStart;
                }

                if (used > left)
                {
                    Soft("aac.fill-payload-overrun", $"an extension payload of {Counts.Of(used, "byte", "bytes")} in a fill element that has {Counts.Of(left, "byte", "bytes")} left", payloadStart, payloadStart + 4, "Extension Type");
                    bits.MoveTo(end);
                    break;
                }

                left -= used;
                if (bits.Original != end - (left * 8))
                {
                    bits.MoveTo(end - (left * 8));
                }
            }

            if (sbrAt >= 0 && types.Count > 1)
            {
                Soft("aac.fill-sbr-with-other-payload", "an SBR payload in a fill element with an extension payload of another type, which 4.5.2.1.5.2 does not allow", sbrAt, sbrAt + 4, "Extension Type");
            }

            if (_tally is not null)
            {
                _tally.FillBytes += count;
            }

            summary = count == 0 ? "fill element, no payload" : $"fill element, {string.Join(", ", types.Select(t => AacTables.ExtensionTypeName(t)))}, {Counts.Bytes(count)}";
            _elements.Add(new ElementSpan(6, start, bits.Original, -1));
            if (parent is not null)
            {
                Close(parent, n!, "FIL", start, bits.Original, summary, Explain.FillElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "FIL", start, bits, summary, Explain.FillElement);
        }
    }

    // extension_payload (ISO/IEC 14496-3 4.4.2.7, 4.5.2.7): its type, then SBR data, dynamic range control, fill
    // data, a data element or other bits. Returns the bytes it takes.
    private int ExtensionPayload(ref AacBits bits, Node? parent, int count, out int type, bool isNested = false)
    {
        Node? n = Scratch();
        int start = bits.Original;
        type = (int)bits.Read(4);
        Field(n, "Extension Type", start, start + 4, $"{type} ({AacTables.ExtensionTypeName(type)})", Explain.FillExtensionType);
        int end = start + (count * 8);
        int used = count;
        string? topic = type == 9 && _setup.IsEld ? Topics.Mps212 : type is 13 or 14 ? Topics.Sbr : type == 11 ? Topics.DynamicRange : type == 4 ? Topics.MpegDrc : type == 5 ? Topics.MediaAuthenticity : null;
        int limit = bits.Narrow(end);
        try
        {
            switch (type)
            {
                case 13 or 14:
                    SbrPayload(ref bits, n, type == 14, end);
                    break;
                case 11:
                    used = DynamicRange(ref bits, n);
                    break;
                case 4:
                    UniDrc(ref bits, n, start, end);
                    break;
                case 1:
                    FillData(ref bits, n, count, start);
                    break;
                case 5:
                    used = AuthData(ref bits, n, count, start);
                    break;
                case 8:
                    AddedTypes(ref bits, n, count, start);
                    break;
                // With no LDSpatialSpecificConfig, a payload too short to hold any frame data after ancType and its flags is not taken for MPEG Surround.
                case 9 when _setup.IsEld && (_setup.LdMps is not null || end - bits.Original >= 12):
                    LdMpsPayload(ref bits, n, end);
                    break;
                case 2:
                    used = DataElement(ref bits, n, count, end);
                    break;
                case 3 when _setup.IsEld && !isNested:
                    used = DataLength(ref bits, n, count, start);
                    break;
                default:
                    Payload(ref bits, n, (count * 8) - 4, "Other Bits", Explain.OtherBits, inBytes: false);
                    break;
            }
        }
        catch (BlockOverrun)
        {
            // The payload needs more than its fill element holds: what it holds is shown, and the
            // next element is read where the fill element's count ends.
            Soft(type is 13 or 14 ? "aac.sbr-past-fill" : "aac.fill-payload-overrun",
                type is 13 or 14 ? "SBR data that runs past its fill element" : $"an extension payload that needs more than the {Counts.Of(count, "byte", "bytes")} its fill element has left",
                start, start + 4, "Extension Type");
            if (type == 5)
            {
                used = count;
            }

            bits.Restore(limit);
            bits.MoveTo(end);
        }
        finally
        {
            bits.Restore(limit);
        }

        if (_tally is not null && type < 16)
        {
            _tally.Extensions[type]++;
            // The payload that EXT_DATA_LENGTH wraps counts under its own type, so the wrapper counts its header only.
            _tally.ExtensionBytes[type] += type == 3 && _setup.IsEld && !isNested ? Math.Min(used, count) - _wrappedBytes : Math.Min(used, count);
        }

        if (parent is not null)
        {
            Close(parent, n!, "Extension Payload", start, bits.Original, $"{AacTables.ExtensionTypeName(type)}, {Counts.Bytes(used)}", Explain.ExtensionPayload, topic);
        }

        return used;
    }

    // EXT_ADD_TYPES (ISO/IEC 14496-3:2019/Amd 1:2026 Table 4.59): extension_type_add, which 15 is added to, and the payload's other bytes, whose types none is defined for yet.
    private void AddedTypes(ref AacBits bits, Node? n, int count, int start)
    {
        int add = (int)bits.Read(4);
        Field(n, "Extension Type Add", start + 4, start + 8, n is null ? null : NodeValue.Text($"{add} (extension_type {15 + add})"), Explain.ExtensionTypeAdd);
        Payload(ref bits, n, (count - 1) * 8, "Other Bits", Explain.OtherBits, inBytes: false);
    }

    private int _wrappedBytes;

    // EXT_DATA_LENGTH (ISO/IEC 14496-3 4.4.2.7): a length, then an extension payload of that many bytes, as ELD streams with low-delay MPEG Surround wrap it.
    private int DataLength(ref AacBits bits, Node? n, int count, int start)
    {
        _wrappedBytes = 0;
        int length = (int)bits.Read(4);
        int header = 1;
        if (length == 15)
        {
            int add = (int)bits.Read(8);
            length += add;
            header++;
            if (add == 255)
            {
                length += (int)bits.Read(16);
                header += 2;
            }
        }

        Field(n, "Data Element Length", start + 4, bits.Original, NodeValue.Integer(length, "bytes"), Explain.PayloadDataLength);
        if (length > count - header)
        {
            throw new BlockOverrun();
        }

        _wrappedBytes = length;

        if (length > 0)
        {
            ExtensionPayload(ref bits, n, length, out _, isNested: true);
            bits.MoveTo(start + ((header + length) * 8));
        }

        return header + length;
    }

    // EXT_FILL_DATA: fill_nibble '0000' and fill bytes '10100101' (4.5.2.7).
    private void FillData(ref AacBits bits, Node? n, int count, int start)
    {
        int nibble = (int)bits.Read(4);
        Field(n, "Fill Nibble", start + 4, start + 8, NodeValue.Integer(nibble), Explain.FillNibble);
        int bytesStart = bits.Original;
        int length = (count - 1) * 8;
        if (bits.IsSkeleton)
        {
            if (length > 0)
            {
                Cut(ref bits, CutKind.Fill);
            }
        }
        else
        {
            bool valid = nibble == 0;
            for (int i = 0; i < count - 1; i++)
            {
                valid &= bits.Read(8) == 0xA5;
            }

            if (length > 0)
            {
                _cuts.Add(new BlockCut(CutKind.Fill, bytesStart, length, -1));
            }

            if (!valid)
            {
                if (_tally is not null)
                {
                    _tally.InvalidFillData++;
                }

                Soft("aac.fill-data-invalid", "fill data other than the fill nibble 0000 and fill bytes 10100101 the specification requires", start, bytesStart + length,
                    "Extension Payload");
            }
        }

        if (length > 0)
        {
            Field(n, "Fill Bytes", bytesStart, bytesStart + length, NodeValue.Integer(count - 1, "bytes"), Explain.FillBytes);
        }
    }

    // EXT_DATA_ELEMENT (4.4.2.7): its version and, for ANC_DATA, the length in bytes of 255 or less
    // each and the data bytes. Returns the bytes it takes.
    private int DataElement(ref AacBits bits, Node? n, int count, int end)
    {
        int at = bits.Original;
        int version = (int)bits.Read(4);
        Field(n, "Data Element Version", at, at + 4, version == 0 ? "0 (ANC_DATA)" : $"{version} (reserved)", Explain.DataElementVersion);
        if (version != 0)
        {
            Payload(ref bits, n, end - bits.Original, "Other Bits", Explain.OtherBits, inBytes: false);
            return count;
        }

        int lengthStart = bits.Original;
        int length = 0;
        int loops = 0;
        int part;
        do
        {
            part = (int)bits.Read(8);
            length += part;
            loops++;
        }
        while (part == 255);

        Field(n, "Data Element Length", lengthStart, bits.Original, NodeValue.Integer(length, "bytes"), Explain.DataElementLength);
        if (_tally is not null)
        {
            _tally.AncillaryElements++;
            _tally.AncillaryBytes += length;
        }

        Payload(ref bits, n, length * 8, "Data", Explain.AncillaryData);
        return length + loops + 1;
    }

    // dynamic_range_info (ISO/IEC 14496-3 4.4.2.7, with excluded_channels): the program it applies to, the
    // channels it leaves out, the bands it divides the spectrum into, the program's reference level
    // and per band a gain change in 0.25 dB steps (4.5.2.7). Returns the bytes it takes, its type
    // nibble's byte included.
    private int DynamicRange(ref AacBits bits, Node? n)
    {
        int bytes = 1;
        int bands = 1;
        int at = bits.Original;
        bool pce = bits.ReadBit();
        Field(n, "HasPceTag", at, at + 1, NodeValue.Boolean(pce), Explain.DrcHasPceTag);
        if (pce)
        {
            Field(n, "PCE Instance Tag", bits.Original, bits.Original + 4, NodeValue.Integer(bits.Read(4)), Explain.DrcPceTag);
            Field(n, "DRC Tag Reserved Bits", bits.Original, bits.Original + 4, NodeValue.Integer(bits.Read(4)), Explain.DrcReserved);
            bytes++;
        }

        at = bits.Original;
        bool excluded = bits.ReadBit();
        Field(n, "HasExcludedChannels", at, at + 1, NodeValue.Boolean(excluded), Explain.DrcHasExcluded);
        if (excluded)
        {
            int excludedStart = bits.Original;
            int masks = 0;
            bool more;
            do
            {
                bits.Skip(7);
                more = bits.ReadBit();
                masks++;
                bytes++;
            }
            while (more);

            Field(n, "Excluded Channels", excludedStart, bits.Original, NodeValue.Integer(masks * 7, "channel flags"), Explain.DrcExcluded);
        }

        at = bits.Original;
        bool hasBands = bits.ReadBit();
        Field(n, "HasDrcBands", at, at + 1, NodeValue.Boolean(hasBands), Explain.DrcHasBands);
        if (hasBands)
        {
            int increment = (int)bits.Read(4);
            Field(n, "DRC Band Increment", at + 1, at + 5, NodeValue.Integer(increment), Explain.DrcBandIncrement);
            int scheme = (int)bits.Read(4);
            Field(n, "DRC Interpolation Scheme", at + 5, at + 9, NodeValue.Integer(scheme), Explain.DrcInterpolation);
            if (scheme >= 9)
            {
                Soft("aac.drc-interpolation-reserved", $"dynamic_range_info with the reserved drc_interpolation_scheme {scheme} (Table 4.108), which has no effect without SBR (4.5.2.7.1)", at + 5, at + 9, "DRC Interpolation Scheme", Severity.Info);
            }

            bytes++;
            bands += increment;
            for (int i = 0; i < bands; i++)
            {
                int top = bits.Original;
                Field(n, "DRC Band Top", top, top + 8, NodeValue.Integer(bits.Read(8)), Explain.DrcBandTop);
                bytes++;
            }
        }

        at = bits.Original;
        bool reference = bits.ReadBit();
        Field(n, "HasProgramReferenceLevel", at, at + 1, NodeValue.Boolean(reference), Explain.DrcHasReference);
        if (reference)
        {
            int level = (int)bits.Read(7);
            Field(n, "Program Reference Level", at + 1, at + 8, NodeValue.Decimal(-level * 0.25, 2, "dBFS"), Explain.DrcReferenceLevel);
            if (_tally is not null)
            {
                _tally.CountProgramReferenceLevel(level);
            }

            Field(n, "Program Reference Level Reserved Bit", at + 8, at + 9, NodeValue.Integer(bits.Read(1)), Explain.DrcReserved);
            bytes++;
        }

        int lowest = int.MaxValue;
        for (int i = 0; i < bands; i++)
        {
            int gainStart = bits.Original;
            bool negative = bits.ReadBit();
            int control = (int)bits.Read(7);
            int quarters = negative ? -control : control;
            lowest = Math.Min(lowest, quarters);
            Field(n, "Dynamic Range", gainStart, gainStart + 8, NodeValue.Decimal(quarters * 0.25, 2, "dB", showsSign: true), Explain.DrcGain);
            bytes++;
        }

        if (_tally is not null)
        {
            _tally.DynamicRangeBands += bands;
            if (!_blockDynamicRange)
            {
                _tally.DynamicRangeBlocks++;
            }

            _blockDynamicRange = true;
            _recorder?.DrcGain(lowest * 2);
        }

        return bytes;
    }

    // An SBR extension payload (ISO/IEC 14496-3 4.4.2, sbr_extension_data): a CRC where its type says, whether an
    // SBR header follows and the header, then sbr_data for the channel element before the fill
    // element, read where a header with usable frequency tables is known; a skeleton cuts the data.
    private void SbrPayload(ref AacBits bits, Node? n, bool crc, int end)
    {
        // The extension payload starts with its four bits of extension_type, which the caller has read.
        int payloadStart = bits.Original - 4;

        // Table 4.80 gives an ELD stream's extension payloads no SBR data: it is read with the stream's grid (the low delay grid with ldSbrPresentFlag) and kept apart from the stream's own SBR data, headers and counts.
        bool misplaced = _setup.IsEld;
        if (misplaced)
        {
            Soft("aac.sbr-in-eld-extension", "an SBR payload in an extension payload of an ER AAC ELD stream, where Table 4.80 defines none, and the analyzer does not apply it", bits.Original - 4, bits.Original, "Extension Type");
        }
        else
        {
            _hasSbr = true;
        }

        if (crc)
        {
            int at = bits.Original;
            uint stored = bits.Read(10);
            Field(n, "SBR CRC", at, at + 10, NodeValue.Hex(stored, 3), Explain.SbrCrc);
            if (_tally is not null && !bits.IsSkeleton && end <= bits.OriginalLimit)
            {
                bool isEqual = Crc10.Of(bits.Window(at + 10, end)) == stored;
                _tally.SbrCrcChecked += misplaced ? 0 : 1;
                if (!isEqual)
                {
                    _tally.SbrCrcFailed += misplaced ? 0 : 1;
                    _hasSbrCrcFailure |= !misplaced;
                    Soft("aac.sbr-crc-mismatch", "an SBR payload whose CRC differs from the one computed over its data (4.5.2.8.1)", at, at + 10, "SBR CRC");
                }
            }
        }

        int flag = bits.Original;
        bool hasHeader = bits.ReadBit();
        Field(n, "HasSbrHeader", flag, flag + 1, NodeValue.Boolean(hasHeader), Explain.HasSbrHeader, Topics.Sbr);
        int key = misplaced ? EldExtensionKey : (_lastChannelElement << 4) | _lastChannelTag;
        SbrHeader? header = null;
        if (hasHeader)
        {
            header = ReadSbrHeader(ref bits, n);
        }

        int dataStart = bits.Original;
        int length = end - dataStart;
        if (length <= 0)
        {
            // The payload's count leaves no room for sbr_data after the CRC, the flag and the header.
            throw new BlockOverrun();
        }

        int psAt = -1;
        if (bits.IsSkeleton)
        {
            if (length > 0)
            {
                (_, int cutLength, int extra) = bits.TakeCut();
                length = cutLength;
                psAt = extra < 0 ? -1 : dataStart + extra;
            }
        }
        else
        {
            if (_tally is not null)
            {
                psAt = TallySbr(ref bits, key, header, payloadStart, dataStart, end, n, misplaced);
                ReportSbrPatches(dataStart, end);
            }

            if (length > 0)
            {
                _cuts.Add(new BlockCut(CutKind.Sbr, dataStart, length, psAt < 0 ? -1 : psAt - dataStart));
            }
        }

        if (psAt >= 0 && !misplaced)
        {
            _hasPs = true;
        }

        if (n is not null && length > 0)
        {
            Node data = _where.Bits("SBR Data", dataStart, dataStart + length, NodeValue.Integer(length, "bits"), Explain.SbrData, Topics.Sbr);
            if (psAt >= 0)
            {
                data.Add(_where.Bits("Parametric Stereo Extension", psAt, psAt + 2, "2 (EXT_ID_PS)", Explain.PsExtension, Topics.ParametricStereo));
            }

            n.Add(data);
        }

        bits.MoveTo(dataStart + length);
    }

    // Reports a header the tally pass found to need too many patches, once the end of the SBR data is known: low delay SBR data states no length, and the finding points to its node.
    private void ReportSbrPatches(int dataStart, int dataEnd)
    {
        if (_sbrPatchesOverLimit is > 0 and int patches)
        {
            Soft("aac.sbr-patches-over-limit", $"an SBR header whose frequency tables need {patches} patches, more than the {Sbr.MaxPatches} that 4.6.18.3.6 allows; decoded as Figure 4.48 gives them", dataStart, dataEnd, "SBR Data");
        }
    }

    private void SbrSize(int bits)
    {
        _tally!.SbrSize(bits);
        _recorder?.SbrSize(bits);
    }

    // The decision for a payload that cannot be used (SbrRecord.Decision): the series and the statistics count it for the channels the stream outputs, as they count the payloads read.
    private void DecideSbr(Span<int> record, bool counts, int decision)
    {
        if (!record.IsEmpty)
        {
            record[SbrRecord.Decision] = decision;
        }

        // The decoder loses the block for a payload of a single channel element or channel pair element that the stream outputs; a report made without decoding counts it the same.
        if (decision == SbrRecord.DecisionLost && counts && _lastChannelElement is 0 or 1)
        {
            _blockSbrLost = true;
        }

        if (counts)
        {
            // The series and the statistics count a payload before the first header as withheld, as they count one under tables that cannot be built.
            int category = decision == SbrRecord.DecisionBeforeHeader ? SbrRecord.DecisionWithheld : decision;
            _tally!.SbrDecisions[category]++;
            _recorder?.SbrDecision(category);
        }
    }

    // Reads the payload's sbr_data in the pass that counts the coding, with the element's header:
    // returns where its parametric stereo extension's ID lies, or -1.
    private int TallySbr(ref AacBits bits, int key, SbrHeader? header, int payloadStart, int dataStart, int end, Node? n, bool misplaced = false)
    {
        CodingTally tally = _tally!;
        _sbrPatchesOverLimit = 0;
        // The statistics and series of SBR count the channels the stream outputs: a coupling channel's payload is read (it is evidence and its syntax is checked) and left out of them.
        bool isCoupling = _lastChannelElement == 2 && !misplaced;
        bool counts = !isCoupling && !misplaced;
        if (header is not null)
        {
            if (counts)
            {
                tally.SbrHeaders++;
                tally.SbrPlainHeaders += FaacSbr.HeaderFits(header) ? 1 : 0;
                if (_sbrHeaderBlock.TryGetValue(key, out int before) && !FaacSbr.OnPeriod(header, _block - before))
                {
                    tally.SbrHeadersOnPeriod = false;
                }

                _sbrHeaderBlock[key] = _block;
            }

            if (!_sbr.TryGetValue(key, out SbrHeader? previous) || !previous.SameFrequencies(header))
            {
                (SbrBands? bands, string? error) = Sbr.Derive(header, _setup.SbrSampleRate);
                header = header with { Bands = bands, BandError = error };
                if (bands is not null && Sbr.Tables(header, _setup.SbrSampleRate).Tables is { } built && Sbr.PatchCount(built.Master, built.Kx, _setup.SbrSampleRate) is int patches and > Sbr.MaxPatches)
                {
                    _sbrPatchesOverLimit = patches;
                }
            }
            else
            {
                header = header with { Bands = previous.Bands, BandError = previous.BandError };
            }

            if (!counts)
            {
            }
            else if (tally.FirstHeader is null)
            {
                tally.FirstHeader = header;
            }
            else if (!tally.FirstHeader.SameFrequencies(header) || tally.FirstHeader.AmpRes != header.AmpRes)
            {
                tally.SbrHeaderChanged = true;
            }

            _sbr[key] = header;
        }

        // Any SBR payload signals SBR implicitly (1.6.5.2 item 1), wherever it lies. 4.5.2.8.2.2 puts one after each single channel element, channel pair element and independently switched
        // coupling channel element, whose id_aac is ID_SCE (Table 4.59, Note 1): it is read as a single channel element's. A payload after an LFE element or a dependently switched coupling
        // channel element (which is added to its targets before their SBR) or before any channel element has no AAC element to enhance: it is reported and not read or applied (decoders
        // differ on what they do with it; FAAC 2.0 and 2.1 write theirs after the LFE in 5.1).
        _hasSbrEvidence |= !misplaced;
        _hasAnyPayload = true;
        // The whole payload's bytes (cnt of the fill element), its CRC and header included; low delay SBR data states no length and is counted where it is read.
        if (counts && !_setup.HasLowDelaySbr)
        {
            SbrSize(end - payloadStart);
        }

        if (counts && _sbr.TryGetValue(key, out SbrHeader? inForce) && inForce.Bands is { } tables)
        {
            _recorder?.SbrEdges(Sbr.EdgeFrequency(tables.Kx, _setup.SbrSampleRate), Sbr.EdgeFrequency(tables.K2, _setup.SbrSampleRate));
        }

        Span<int> record = default;
        if (_store is not null && !misplaced && _lastChannelElement is 0 or 1 && _ics[0].Slot >= 0)
        {
            // The payload's values go to a slot of their own, after the channel streams; it stays invalid (the decoder then treats the frame as one without SBR data) until the data is read to its end.
            record = _store.BeginSbr(_lastChannelTag);
            if (!record.IsEmpty)
            {
                record[SbrRecord.ChannelSlot] = _ics[0].Slot;
                record[SbrRecord.Pair] = _lastChannelElement == 1 ? 1 : 0;
                record[SbrRecord.HasHeader] = header is null ? 0 : 1;
                record[SbrRecord.Valid] = 0;
                record[SbrRecord.HasPs] = 0;
                record[SbrRecord.CarriesPs] = 0;
            }
        }

        if (!misplaced && _lastChannelElement is not (0 or 1) && !(isCoupling && _lastCceIsIndependent))
        {
            Soft("aac.sbr-without-channel-element", "SBR data that follows no single channel element, channel pair element or independently switched coupling channel element, where 4.5.2.8.2.2 puts it", dataStart, end, "SBR Data");
            tally.SbrUnread += misplaced ? 0 : 1;
            return -1;
        }

        if (!_sbr.TryGetValue(key, out SbrHeader? current))
        {
            Soft("aac.sbr-before-header", "SBR data before the first SBR header of its element, which decoders cannot read", dataStart, end, "SBR Data");
            tally.SbrUnread += misplaced ? 0 : 1;
            DecideSbr(record, counts, SbrRecord.DecisionBeforeHeader);
            return -1;
        }

        if (current.Bands is null)
        {
            Soft("aac.sbr-header-invalid", $"an SBR header whose frequency tables cannot be built: {current.BandError}", dataStart, end, "SBR Data");
            tally.SbrUnread += misplaced ? 0 : 1;
            DecideSbr(record, counts, header is null ? SbrRecord.DecisionWithheld : SbrRecord.DecisionLost);
            return -1;
        }

        var sub = bits.Window(dataStart, end);
        try
        {
            if (!_psState.TryGetValue(key, out int[]? psState))
            {
                psState = new int[PsStateValues];
                _psState[key] = psState;
            }

            int hasHeader = record.IsEmpty ? 0 : record[SbrRecord.HasHeader];
            Span<int> figures = stackalloc int[Sbr.Figures];
            (int ps, string? error, bool plain) = Sbr.ReadData(ref sub, current, !misplaced && _lastChannelElement == 1, record, psState, figures, _phases);
            _sbrConsumedEnd = error is null ? sub.Original : end;
            // The node of the payload's data ends where it was read to for low delay SBR, whose data has no stated length.
            int dataEnd = _setup.HasLowDelaySbr ? _sbrConsumedEnd : end;
            if (!record.IsEmpty)
            {
                record[SbrRecord.HasHeader] = hasHeader;
            }
            if (error is not null)
            {
                Soft("aac.sbr-data-invalid", $"SBR data with {error}", dataStart, end, "SBR Data");
                tally.SbrUnread += misplaced ? 0 : 1;
                DecideSbr(record, counts, SbrRecord.DecisionLost);
                return -1;
            }

            if (counts)
            {
                tally.SbrPayloads++;
                tally.SbrDecisions[0]++;
                _recorder?.SbrDecision(0);
                tally.SbrPlainPayloads += plain ? 1 : 0;
                tally.SbrFigures(figures);
                if (_setup.HasLowDelaySbr)
                {
                    SbrSize(_sbrConsumedEnd - payloadStart);
                }

                tally.HasSbrEnhancements |= figures[Sbr.FigureEnhancements] != 0;
                _recorder?.SbrPayload(figures);
                if (figures[Sbr.FigurePsEnvelopes] >= 0 && _phases.HasPhases)
                {
                    tally.PsPhases(_phases);
                    _recorder?.PsPhases(_phases);
                }
                if (figures[Sbr.FigurePsIssues] > 0)
                {
                    if ((figures[Sbr.FigurePsIssues] & Sbr.PsOverrun) != 0)
                    {
                        Soft("aac.ps-extension-overrun", "parametric stereo phase data that runs past its extension (ISO/IEC 14496-3 8.4.2, ps_extension_size), which the decoder does not apply", dataStart, dataEnd, "SBR Data");
                    }

                    if ((figures[Sbr.FigurePsIssues] & Sbr.PsBorderPastFrame) != 0)
                    {
                        Soft("aac.ps-border-past-frame", "a parametric stereo envelope border (bs_border_position + 1, ISO/IEC 14496-3 8.4.2) past the frame's QMF slots (30 for a frame of 960 samples, 32 for 1,024), which the decoder holds to the frame's end", dataStart, dataEnd, "SBR Data");
                    }

                    if ((figures[Sbr.FigurePsIssues] & Sbr.PsPhaseWithoutIntensity) != 0)
                    {
                        Soft("aac.ps-phase-without-intensity", "parametric stereo phase differences with enable_iid 0, which 8.4.2 does not allow (their number follows the intensity differences' mode)", dataStart, dataEnd, "SBR Data");
                    }
                }
            }

            if (misplaced)
            {
                return -1;
            }

            if (ps == Sbr.PsInPair)
            {
                Soft("aac.ps-in-channel-pair", "the parametric stereo extension's ID in a channel pair's SBR data, where only a single channel element can carry it, so decoders do not apply it",
                    dataStart, dataEnd, "SBR Data");
                return -1;
            }

            // A coupling channel's own parametric stereo extension has no channel to apply to.
            return isCoupling ? -1 : ps;
        }
        catch (BlockOverrun)
        {
            Soft("aac.sbr-past-fill", "SBR data that runs past its fill element", dataStart, end, "SBR Data");
            tally.SbrUnread += misplaced ? 0 : 1;
            DecideSbr(record, counts, SbrRecord.DecisionLost);
            return -1;
        }
    }

    // sbr_header (ISO/IEC 14496-3 4.4.2), with the defaults of 4.5.2 for the fields it leaves out.
    private SbrHeader ReadSbrHeader(ref AacBits bits, Node? parent)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int ampRes = (int)bits.Read(1);
        Field(n, "bs_amp_res", start, start + 1, ampRes == 0 ? "0 (1.5 dB)" : "1 (3 dB)", Explain.SbrAmpRes);
        int startFrequency = (int)bits.Read(4);
        Field(n, "bs_start_freq", start + 1, start + 5, NodeValue.Integer(startFrequency), Explain.SbrStartFreq);
        int stopFrequency = (int)bits.Read(4);
        Field(n, "bs_stop_freq", start + 5, start + 9, NodeValue.Integer(stopFrequency), Explain.SbrStopFreq);
        int xover = (int)bits.Read(3);
        Field(n, "bs_xover_band", start + 9, start + 12, NodeValue.Integer(xover), Explain.SbrXoverBand);
        Field(n, "bs_reserved", start + 12, start + 14, NodeValue.Integer(bits.Read(2)), Explain.SbrReserved);
        bool extra1 = bits.ReadBit();
        Field(n, "HasHeaderExtra1", start + 14, start + 15, NodeValue.Boolean(extra1), Explain.SbrHeaderExtra1);
        bool extra2 = bits.ReadBit();
        Field(n, "HasHeaderExtra2", start + 15, start + 16, NodeValue.Boolean(extra2), Explain.SbrHeaderExtra2);
        var header = new SbrHeader { AmpRes = ampRes, FrameSlots = _setup.FrameLength == 960 ? 15 : 16, TimeSlots = _setup.LowDelaySbrTimeSlots, StartFrequency = startFrequency, StopFrequency = stopFrequency, XoverBand = xover, HasHeaderExtra1 = extra1, HasHeaderExtra2 = extra2 };
        if (extra1)
        {
            int at = bits.Original;
            header = header with { FrequencyScale = (int)bits.Read(2), AlterScale = (int)bits.Read(1), NoiseBands = (int)bits.Read(2) };
            Field(n, "bs_freq_scale", at, at + 2, NodeValue.Integer(header.FrequencyScale), Explain.SbrFreqScale);
            Field(n, "bs_alter_scale", at + 2, at + 3, NodeValue.Integer(header.AlterScale), Explain.SbrAlterScale);
            Field(n, "bs_noise_bands", at + 3, at + 5, NodeValue.Integer(header.NoiseBands), Explain.SbrNoiseBands);
        }

        if (extra2)
        {
            int at = bits.Original;
            header = header with { LimiterBands = (int)bits.Read(2), LimiterGains = (int)bits.Read(2), InterpolatedFrequency = (int)bits.Read(1), SmoothingMode = (int)bits.Read(1) };
            Field(n, "bs_limiter_bands", at, at + 2, NodeValue.Integer(header.LimiterBands), Explain.SbrLimiterBands);
            Field(n, "bs_limiter_gains", at + 2, at + 4, NodeValue.Integer(header.LimiterGains), Explain.SbrLimiterGains);
            Field(n, "bs_interpol_freq", at + 4, at + 5, NodeValue.Integer(header.InterpolatedFrequency), Explain.SbrInterpolFreq);
            Field(n, "bs_smoothing_mode", at + 5, at + 6, NodeValue.Integer(header.SmoothingMode), Explain.SbrSmoothingMode);
        }

        if (parent is not null)
        {
            Close(parent, n!, "SBR Header", start, bits.Original, $"start {startFrequency}, stop {stopFrequency}, crossover {xover}", Explain.SbrHeader, Topics.Sbr);
        }

        return header;
    }

    // --- Nodes -----------------------------------------------------------------------------------

    private Node? Scratch() => _nodes ? new Node("Scratch", 0, 0) : null;

    private Node Close(Node parent, Node scratch, string name, int start, int end, NodeValue? value, string description, string? topic = null, NodeKind kind = NodeKind.Detail)
    {
        Node node = _where.Bits(name, start, end, value, description, topic, kind);

        // A field read past where its element's length ends (SBR data that runs past its fill
        // element) widens the element, so it still holds every node read in it.
        long past = 0;
        foreach (Node child in scratch.Children)
        {
            past = child.Ranges is null && node.Ranges is null ? Math.Max(past, EndBit(child) - EndBit(node)) : past;
        }

        if (past > 0)
        {
            node = _where.Bits(name, start, end + (int)past, value, description, topic, kind);
        }

        foreach (Node child in scratch.Children)
        {
            node.Add(child);
        }

        parent.Add(node);
        return node;
    }

    private static long EndBit(Node node) => (node.Offset * 8) + (node.BitOffset ?? 0) + (node.BitLength ?? (node.Length * 8));

    private void Field(Node? parent, string name, int start, int end, NodeValue? value, string description, string? topic = null)
    {
        parent?.Add(_where.Bits(name, start, end, value, description, topic));
    }

    // A field of an integer value, whose value is only made where nodes are built.
    private void Int(Node? parent, string name, int start, int end, long value, string description, string? unit = null)
    {
        parent?.Add(_where.Bits(name, start, end, NodeValue.Integer(value, unit), description));
    }

    private void Head(Node? n, int id, int start)
    {
        if (n is not null)
        {
            n.Add(_where.Bits("Element ID", start, start + 3, $"{id} ({AacTables.ElementName(id)})", Explain.ElementId));
        }
    }

    // Closes a container that reading broke off in: its node runs to where reading stopped, or to the
    // end of the data where it ran past it, and becomes the error's node unless a deeper one is.
    private Exception Fail(Exception e, Node? parent, Node scratch, string name, int start, AacBits bits, NodeValue? value, string description, NodeKind kind = NodeKind.Detail)
    {
        BlockError error = e as BlockError ?? new BlockError("aac.element-past-end", "runs past the end of its access unit", null, toEnd: true);
        int end = error.ToEnd ? bits.OriginalLimit : Math.Max(bits.Original, start);
        if (parent is not null)
        {
            Node node = Close(parent, scratch, name, start, end, value, description, kind: kind);
            error.Node ??= node;
        }

        error.Element ??= name;
        return error;
    }

    private void Soft(string code, string what, int start, int end, string? nodeName, Severity? level = null, string? alone = null, string? ofFirst = null)
    {
        if (_tally is null)
        {
            return;
        }

        _soft.Add(new SoftFinding(code, what, nodeName is null ? null : _where.Bits(nodeName, start, end, null, string.Empty), level, alone, ofFirst));
    }

    // The bands of codebook book (13 noise substitution, 14 and 15 intensity stereo) of a channel, at
    // its section data.
    private void BandsNode(Node n, Ics ics, int book, string name, string description, string topic)
    {
        if (!HasBand(ics, b => b == book))
        {
            return;
        }

        n.Add(_where.Bits(name, ics.SectionStart, ics.SectionEnd, BandList(ics, (g, sfb) => ics.Codebooks[(g * MaxBands) + sfb] == book), description, topic));
    }

    // The intensity stereo bands of a pair's second channel, in phase (INTENSITY_HCB, 15) or out of
    // phase (INTENSITY_HCB2, 14), where ms_used inverts the sign (4.6.8.2.3). Only ms_mask_present 1
    // inverts, as the specification has it; ffmpeg also inverts with ms_mask_present 2, which marks every band.
    private void IntensityNode(Node n, Ics ics, bool masked)
    {
        if (!HasBand(ics, b => b is 14 or 15))
        {
            return;
        }

        bool OutOfPhase(int g, int sfb) => (ics.Codebooks[(g * MaxBands) + sfb] == 14) != (masked && _midSide[(g * MaxBands) + sfb]);
        string inPhase = BandList(ics, (g, sfb) => ics.Codebooks[(g * MaxBands) + sfb] is 14 or 15 && !OutOfPhase(g, sfb));
        string outOfPhase = BandList(ics, (g, sfb) => ics.Codebooks[(g * MaxBands) + sfb] is 14 or 15 && OutOfPhase(g, sfb));
        string value = inPhase == "none" ? $"{outOfPhase} out of phase" : outOfPhase == "none" ? $"{inPhase} in phase" : $"{inPhase} in phase; {outOfPhase} out of phase";
        Node channel = n.Children[^1];
        channel.Add(_where.Bits("Intensity Stereo Bands", ics.SectionStart, ics.SectionEnd, value, Explain.IntensityBands, Topics.Intensity));
    }

    private static bool HasBand(Ics ics, Func<int, bool> test)
    {
        for (int g = 0; g < ics.Groups; g++)
        {
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                if (test(ics.Codebooks[(g * MaxBands) + sfb]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The bands a test picks, as ranges ("0-3, 7"), per window group where there are several.
    private static string BandList(Ics ics, Func<int, int, bool> test)
    {
        var parts = new List<string>();
        for (int g = 0; g < ics.Groups; g++)
        {
            var ranges = new List<string>();
            int run = -1;
            for (int sfb = 0; sfb <= ics.MaxSfb; sfb++)
            {
                bool on = sfb < ics.MaxSfb && test(g, sfb);
                if (on && run < 0)
                {
                    run = sfb;
                }
                else if (!on && run >= 0)
                {
                    ranges.Add(run == sfb - 1 ? $"{run}" : $"{run}-{sfb - 1}");
                    run = -1;
                }
            }

            if (ranges.Count > 0)
            {
                parts.Add((ics.Groups > 1 ? $"group {g}: " : string.Empty) + string.Join(", ", ranges));
            }
        }

        return parts.Count == 0 ? "none" : string.Join("; ", parts);
    }

    private static string FlagList(ulong flags, int count)
    {
        var ranges = new List<string>();
        int run = -1;
        for (int i = 0; i <= Math.Min(count, 64); i++)
        {
            bool on = i < Math.Min(count, 64) && ((flags >> i) & 1) != 0;
            if (on && run < 0)
            {
                run = i;
            }
            else if (!on && run >= 0)
            {
                ranges.Add(run == i - 1 ? $"{run}" : $"{run}-{i - 1}");
                run = -1;
            }
        }

        return ranges.Count == 0 ? "none" : string.Join(", ", ranges);
    }

    private static string GroupText(Ics ics) =>
        ics.Groups == 1 ? "one group of 8 windows" : $"{ics.Groups} groups of {string.Join(", ", ics.GroupLengths.Take(ics.Groups))} windows";

    public static string WindowSequenceName(int sequence) => sequence switch
    {
        0 => "only long",
        1 => "long start",
        2 => "eight short",
        _ => "long stop",
    };

    private static string WindowSequenceText(int sequence) => $"{sequence} ({WindowSequenceName(sequence)})";

    private static string MaskText(int mask) => mask switch
    {
        0 => "0 (no mid/side)",
        1 => "1 (per band)",
        2 => "2 (all bands)",
        _ => "3 (reserved)",
    };

    // What each codebook number codes (4.6.3): the dimension, signedness and largest absolute value of
    // codebooks 1 to 11, and the band types 13 to 15.
    public static string CodebookName(int book) => book switch
    {
        0 => "zero",
        1 or 2 => "signed quadruples up to 1",
        3 or 4 => "unsigned quadruples up to 2",
        5 or 6 => "signed pairs up to 4",
        7 or 8 => "unsigned pairs up to 7",
        9 or 10 => "unsigned pairs up to 12",
        11 => "unsigned pairs up to 16, which escapes to larger values",
        12 => "reserved",
        13 => "noise substitution",
        14 => "intensity stereo, out of phase",
        _ => "intensity stereo, in phase",
    };
}
