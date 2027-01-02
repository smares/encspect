using Encspect.Core;

namespace Encspect.Formats.Aac;

// The error resilient syntax of ER AAC LC, LTP and LD at epConfig 0 (ISO/IEC 14496-3 4.4.2.3, 4.5.2.4): er_raw_data_block has no element IDs and takes its elements in the order of the
// channel configuration, and each element's data lies in the order of the error sensitivity categories (Tables 4.166 and 4.167): the common side information of a channel pair, then for each
// channel its side information, the scalefactors of the reversible variable length coding, the temporal noise shaping data and the spectral data. The order the instances follow one another
// in is libxaac's (ixheaacd_channel.c, ixheaacd_individual_ch_stream and ixheaacd_read_block_data; Apache License 2.0, notice in THIRD-PARTY-NOTICES.md), which the ISO/IEC 14496-26
// streams confirm. The three tools are the virtual codebooks (4.6.16.1), RVLC (4.6.16.2) and the Huffman codeword reordering (4.6.16.3).
internal sealed partial class BlockReader
{
    private const int MaxHcrWords = 1024;

    private byte[] _hcrBits = [];
    private HcrWord[]? _hcrWords;
    private Hcr? _hcr;
    private int[]? _scratchSpectrum;
    private int[]? _scratchSbr;
    private int[]? _scratchMps;

    // The lag of the last long-term prediction of each channel stream, which ltp_lag_update 0 repeats (ER AAC LD, Table 4.57).
    private readonly int[] _ltpPreviousLag = new int[BlockRecord.MaxSlots];

    // er_raw_data_block (Table 4.21): the elements, then the extension payloads of the rest of the access unit, then byte alignment.
    private void ErElements(ref AacBits bits, Node? root, ref int sce, ref int cpe, ref int lfe)
    {
        foreach (int id in _setup.ErElements)
        {
            int start = bits.Original;
            _elementCount++;
            if (_elementCount <= 8)
            {
                _elementIds |= id << (3 * (_elementCount - 1));
            }

            _ics[0].Slot = -1;
            if (id == 1)
            {
                ChannelPair(ref bits, root, start);
                cpe++;
            }
            else
            {
                SingleChannel(ref bits, root, id, start);
                if (id == 0)
                {
                    sce++;
                }
                else
                {
                    lfe++;
                }
            }

            if (_tally is not null)
            {
                _tally.Elements[id]++;
            }

            if (id != 3 && _eldElements < _eldSlots.Length)
            {
                _eldSlots[_eldElements++] = _ics[0].Slot;
            }
        }

        if (_setup.HasLowDelaySbr)
        {
            ErLowDelaySbr(ref bits, root);
        }

        // cnt = bits_to_decode() / 8; while (cnt >= 1) cnt -= extension_payload(cnt) (Table 4.21).
        int blockEnd = bits.OriginalEnd;
        int left = (blockEnd - bits.Original) / 8;
        while (left >= 1)
        {
            int payloadStart = bits.Original;
            // A payload takes at least its type nibble's byte, so the loop always advances.
            int used = Math.Max(1, ExtensionPayload(ref bits, root, left, out int type));
            _elements.Add(new ElementSpan(6, payloadStart, bits.Original, -1));
            if (used > left)
            {
                Soft("aac.fill-payload-overrun", $"an extension payload of {Counts.Of(used, "byte", "bytes")} that needs more than the {Counts.Of(left, "byte", "bytes")} left in its access unit",
                    payloadStart, payloadStart + 4, "Extension Type");
                bits.MoveTo(blockEnd);
                break;
            }

            left -= used;
            // The next payload starts where this one's bytes end: payloads need not start on a byte of the access unit, so the end of the unit is no anchor.
            bits.MoveTo(payloadStart + (used * 8));

            if (type is 13 or 14)
            {
                _hasSbr = true;
            }
        }

        int alignStart = bits.Original;
        bits.Align(_anchor);
        if (root is not null && bits.Original > alignStart)
        {
            root.Add(_where.Bits("Byte Alignment", alignStart, bits.Original, NodeValue.Integer(bits.Original - alignStart, "bits"), Explain.ErByteAlignment));
        }
    }

    // individual_channel_stream of the error resilient types (Table 4.52, with the instances of Table 4.166 in order): global_gain, ics_info, section_data, the scalefactors (Huffman coded, or the
    // header of RVLC with its codes after the other side information), pulse data, the temporal noise shaping flag, gain control, the lengths of the reordered spectral data, the RVLC codes,
    // the temporal noise shaping data and the spectral data.
    private void ErChannelStream(ref AacBits bits, Node? parent, Ics ics, bool common, int channel, string name, int start)
    {
        Node? n = Scratch();
        int gain = 0;
        try
        {
            _ltpChannel = Math.Min(_channel + channel, BlockRecord.MaxSlots - 1);
            gain = (int)bits.Read(8);
            Int(n, "Global Gain", start, start + 8, gain, Explain.GlobalGain);
            Put(ics, BlockRecord.GlobalGain, gain);
            Put(ics, BlockRecord.Flags, common ? BlockRecord.FlagCommonWindow : 0);
            if (!common)
            {
                IcsInfo(ref bits, n, ics, false);
            }

            ErSectionData(ref bits, n, ics);
            bool isRvlc = _setup.HasScalefactorResilience;
            Node? rvlcHeader = null;
            if (isRvlc)
            {
                rvlcHeader = RvlcHeader(ref bits, n, ics);
            }
            else
            {
                ScaleFactors(ref bits, n, ics, gain);
            }

            if (n is not null)
            {
                BandsNode(n, ics, 13, "Noise Substitution Bands", Explain.NoiseBands, Topics.Pns);
            }

            int flagStart = bits.Original;
            bool pulse = false;
            if (!_setup.IsEld)
            {
                pulse = bits.ReadBit();
                Field(n, "HasPulseData", flagStart, flagStart + 1, NodeValue.Boolean(pulse), Explain.HasPulseData, Topics.PulseData);
                Or(ics, BlockRecord.Flags, pulse ? BlockRecord.FlagPulse : 0);
                if (pulse)
                {
                    PulseData(ref bits, n, ics, flagStart);
                }
            }

            flagStart = bits.Original;
            bool tns = bits.ReadBit();
            Field(n, "HasTnsData", flagStart, flagStart + 1, NodeValue.Boolean(tns), Explain.HasTnsData, Topics.Tns);
            Or(ics, BlockRecord.Flags, tns ? BlockRecord.FlagTns : 0);
            flagStart = bits.Original;
            bool gainControl = !_setup.IsEld && bits.ReadBit();
            if (!_setup.IsEld)
            {
                Field(n, "HasGainControlData", flagStart, flagStart + 1, NodeValue.Boolean(gainControl), Explain.HasGainControlData);
            }

            if (gainControl)
            {
                Soft("aac.gain-control-not-allowed", $"gain control data, which only AAC SSR defines and which decoders reject in {AacTables.ObjectTypeName(_setup.ObjectType)}", flagStart, flagStart + 1, "HasGainControlData");
                GainControl(ref bits, n, ics);
            }

            if (_setup.HasSpectralResilience)
            {
                HcrHeader(ref bits, n, ics);
            }

            if (isRvlc)
            {
                RvlcData(ref bits, n, ics, gain);
            }

            int filters = 0;
            if (tns)
            {
                filters = TnsData(ref bits, n, ics);
            }

            if (_setup.HasSpectralResilience)
            {
                HcrSpectral(ref bits, n, ics);
            }
            else
            {
                Spectral(ref bits, n, ics);
            }

            if (_tally is not null && _lastChannelElement != 2)
            {
                TallyStream(ics, gain, pulse, tns, filters, gainControl, channel);
            }

            if (parent is not null)
            {
                Close(parent, n!, name, start, bits.Original, $"global gain {gain}", Explain.ChannelStream, Topics.ErrorResilience, NodeKind.SideInfo);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, name, start, bits, $"global gain {gain}", Explain.ChannelStream, NodeKind.SideInfo);
        }
    }

    // section_data with the virtual codebooks (Table 4.54): with aacSectionDataResilienceFlag the codebook has five bits, and the sections of codebook 11 and of the virtual codebooks
    // 16 to 31 are one band long and carry no length.
    private void ErSectionData(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int sections = 0;
        bool resilient = _setup.HasSectionResilience;
        try
        {
            int width = ics.WindowSequence == 2 ? 3 : 5;
            int escape = (1 << width) - 1;
            for (int g = 0; g < ics.Groups; g++)
            {
                int k = 0;
                while (k < ics.MaxSfb)
                {
                    int sectionStart = bits.Original;
                    int book = (int)bits.Read(resilient ? 5 : 4);
                    int length = 0;
                    if (!resilient || book < 11 || (book > 11 && book < 16))
                    {
                        int increment;
                        do
                        {
                            increment = (int)bits.Read(width);
                            length += increment;
                        }
                        while (increment == escape);
                    }
                    else
                    {
                        length = 1;
                    }

                    sections++;
                    Node? section = null;
                    if (n is not null)
                    {
                        string bands = length == 0 ? "no bands" : length == 1 ? $"band {k}" : $"bands {k}-{k + length - 1}";
                        section = _where.Bits("Section", sectionStart, bits.Original,
                            (ics.Groups > 1 ? $"group {g}: " : string.Empty) + $"codebook {book} ({CodebookName(book)}), {bands}", Explain.Section, Topics.Codebooks);
                        n.Add(section);
                    }

                    if (book == 12)
                    {
                        throw new BlockError("aac.codebook-reserved", "names codebook 12, which the specification reserves", section);
                    }

                    if (k + length > ics.MaxSfb)
                    {
                        throw new BlockError("aac.section-overrun", $"has a section that ends at band {k + length}, past max_sfb {ics.MaxSfb}", section);
                    }

                    Array.Fill(ics.Codebooks, (byte)book, (g * MaxBands) + k, length);
                    k += length;
                }
            }

            if (parent is not null)
            {
                Close(parent, n!, "Section Data", start, bits.Original, NodeValue.Integer(sections, "sections", "section"), Explain.SectionData, Topics.Codebooks, NodeKind.SideInfo);
            }

            ics.SectionStart = start;
            ics.SectionEnd = bits.Original;
            StoreCodebooks(ics);
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "Section Data", start, bits, null, Explain.SectionData, NodeKind.SideInfo);
        }
    }

    // The side information of the RVLC scalefactors (Table 4.55, category 1): sf_concealment, rev_global_gain, length_of_rvlc_sf, the first noise energy where a band codes noise,
    // sf_escapes_present with length_of_rvlc_escapes and the last noise energy; the codes themselves follow later (RvlcData).
    private Node? RvlcHeader(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        ics.RvlcConcealment = bits.ReadBit();
        Field(n, "SF Concealment", start, start + 1, NodeValue.Boolean(ics.RvlcConcealment), Explain.SfConcealment);
        ics.RevGlobalGain = (int)bits.Read(8);
        Int(n, "Reverse Global Gain", start + 1, start + 9, ics.RevGlobalGain, Explain.ReverseGlobalGain);
        int widthBits = ics.WindowSequence == 2 ? 11 : 9;
        int lengthAt = bits.Original;
        ics.RvlcLength = (int)bits.Read(widthBits);
        Int(n, "RVLC Length", lengthAt, bits.Original, ics.RvlcLength, Explain.RvlcLength, "bits");
        ics.HasNoise = HasBand(ics, b => b == 13);
        ics.DpcmNoise = 0;
        if (ics.HasNoise)
        {
            int at = bits.Original;
            ics.DpcmNoise = (int)bits.Read(9);
            Int(n, "First Noise Energy", at, at + 9, ics.DpcmNoise, Explain.RvlcFirstNoise);
        }

        int escapeAt = bits.Original;
        ics.RvlcEscapesPresent = bits.ReadBit();
        Field(n, "HasRvlcEscapes", escapeAt, escapeAt + 1, NodeValue.Boolean(ics.RvlcEscapesPresent), Explain.HasRvlcEscapes);
        ics.RvlcEscapeLength = 0;
        if (ics.RvlcEscapesPresent)
        {
            int at = bits.Original;
            ics.RvlcEscapeLength = (int)bits.Read(8);
            Int(n, "RVLC Escapes Length", at, at + 8, ics.RvlcEscapeLength, Explain.RvlcEscapeLength, "bits");
        }

        ics.NoiseLast = 0;
        if (ics.HasNoise)
        {
            int at = bits.Original;
            ics.NoiseLast = (int)bits.Read(9);
            Int(n, "Last Noise Energy", at, at + 9, ics.NoiseLast, Explain.RvlcLastNoise);
        }

        if (parent is null)
        {
            return null;
        }

        return Close(parent, n!, "RVLC Header", start, bits.Original, $"reverse global gain {ics.RevGlobalGain}, {Counts.Of(ics.RvlcLength, "bit", "bits")} of codes", Explain.RvlcHeader, Topics.ErrorResilience, NodeKind.SideInfo);
    }

    // The codes of the RVLC scalefactors (category 2) and their escapes, read forward: each band's difference, the escape word where the difference is +7 or -7, and after the bands the last
    // intensity position. Where the block is read to its end, the lengths the header states, the codewords and the values at the end of the data that backward decoding would start from
    // are checked (4.6.16.2.2); a failed check breaks the block (docs/design/aac-main-ltp-er.md, decision 5).
    private void RvlcData(ref AacBits bits, Node? parent, Ics ics, int gain)
    {
        int codeBits = ics.RvlcLength - (ics.HasNoise ? 9 : 0);
        int escapeBits = ics.RvlcEscapesPresent ? ics.RvlcEscapeLength : 0;
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.ScaleFactors);
        }
        else
        {
            if (codeBits < 0)
            {
                throw new BlockError("aac.rvlc-length-mismatch", "states fewer bits of scalefactor codes than the first noise energy takes", null);
            }

            bits.Skip(codeBits + escapeBits);
            length = codeBits + escapeBits;
            AacBits codes = bits.Window(start, start + codeBits);
            AacBits escapes = bits.Window(start + codeBits, start + length);
            try
            {
                RvlcDecode(ref codes, ref escapes, ics, gain);
            }
            catch (BlockOverrun)
            {
                throw new BlockError("aac.rvlc-length-mismatch", "states a length of its RVLC scalefactors, or of their escapes, shorter than the codes take", null);
            }
            _cuts.Add(new BlockCut(CutKind.ScaleFactors, start, length, -1));
        }

        if (parent is not null)
        {
            if (codeBits > 0)
            {
                parent.Add(_where.Bits("RVLC Scale Factor Data", start, start + codeBits, NodeValue.Integer(codeBits, "bits"), Explain.RvlcScaleFactorData, Topics.ErrorResilience, NodeKind.SideInfo));
            }

            if (escapeBits > 0)
            {
                parent.Add(_where.Bits("RVLC Escape Data", start + codeBits, start + codeBits + escapeBits, NodeValue.Integer(escapeBits, "bits"), Explain.RvlcEscapeData, Topics.ErrorResilience, NodeKind.SideInfo));
            }
        }
    }

    private void RvlcDecode(ref AacBits codes, ref AacBits escapes, Ics ics, int gain)
    {
        Span<int> stored = _store is not null && ics.Slot >= 0 ? _store.At(ics.Slot).Slice(BlockRecord.ScaleFactors, 512) : default;
        int factor = gain;
        int position = 0;
        int noise = gain - 90 - 256;
        bool noiseSeen = false;
        ics.NoiseEnergySum = 0;
        bool intensity = false;
        bool factorSeen = false;
        bool outOfRange = false;
        for (int g = 0; g < ics.Groups; g++)
        {
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                int index = (g * MaxBands) + sfb;
                int book = ics.Codebooks[index];
                if (book == 0)
                {
                    continue;
                }

                if (book == 13 && !noiseSeen)
                {
                    noiseSeen = true;
                    noise += ics.DpcmNoise;
                    AddNoiseEnergy(ics, noise);
                    if (!stored.IsEmpty)
                    {
                        stored[index] = noise;
                    }

                    continue;
                }

                int difference = RvlcValue(ref codes, ref escapes, ics.RvlcEscapesPresent);
                if (book is 14 or 15)
                {
                    intensity = true;
                    position += difference;
                    if (!stored.IsEmpty)
                    {
                        stored[index] = position;
                    }
                }
                else if (book == 13)
                {
                    noise += difference;
                    AddNoiseEnergy(ics, noise);
                    if (!stored.IsEmpty)
                    {
                        stored[index] = noise;
                    }
                }
                else
                {
                    factor += difference;
                    factorSeen = true;
                    outOfRange |= factor is < 0 or > 255;
                    if (!stored.IsEmpty)
                    {
                        stored[index] = factor;
                    }
                }
            }
        }

        if (intensity)
        {
            int last = RvlcValue(ref codes, ref escapes, ics.RvlcEscapesPresent);
            if (last != position)
            {
                throw new BlockError("aac.rvlc-end-value-mismatch", "has an intensity position at the end of its RVLC data that is not the one its forward decoding reaches", null);
            }
        }

        if (codes.Remaining != 0 || escapes.Remaining != 0)
        {
            throw new BlockError("aac.rvlc-length-mismatch", "states a length of its RVLC scalefactors, or of their escapes, other than the codes take", null);
        }

        if (factorSeen && factor != ics.RevGlobalGain)
        {
            throw new BlockError("aac.rvlc-end-value-mismatch", "has a reverse global gain that is not the last scalefactor its forward decoding reaches", null);
        }

        if (ics.HasNoise && noise != ics.RevGlobalGain + ics.NoiseLast - 90 - 256)
        {
            // dpcm_noise_last_position starts the backward decoding of the noise energies at the value rev_global_gain gives the scalefactors.
            throw new BlockError("aac.rvlc-end-value-mismatch", "has a last noise energy that is not the one its forward decoding reaches", null);
        }

        if (outOfRange)
        {
            Soft("aac.scalefactor-out-of-range", "a scalefactor outside 0 to 255 (4.6.2.3.2), for which ffmpeg's decoder rejects the access unit", ics.SectionEnd, ics.SectionEnd, "Section Data");
        }
    }

    // One RVLC value: the dpcm value of the codeword (Table 4.185), and with sf_escapes_present the escape of Table 4.187 added to a +7 or subtracted from a -7.
    private static int RvlcValue(ref AacBits codes, ref AacBits escapes, bool hasEscapes)
    {
        int code = 0;
        int value = ErTables.NoMatch;
        for (int length = 1; length <= ErTables.MaxRvlcLength; length++)
        {
            code = (code << 1) | (int)codes.Read(1);
            value = ErTables.LookUpRvlc(length, code);
            if (value == ErTables.Forbidden)
            {
                throw new BlockError("aac.rvlc-forbidden-codeword", "holds an asymmetric RVLC codeword, which the code leaves unused", null);
            }

            if (value != ErTables.NoMatch)
            {
                break;
            }
        }

        if (value == ErTables.NoMatch)
        {
            // The RVLC codewords and the forbidden ones fill the code tree (AacErTablesTests), so a codeword always ends within its longest.
            throw new System.Diagnostics.UnreachableException("The RVLC codeword tree is incomplete.");
        }

        if (hasEscapes && Math.Abs(value) == 7)
        {
            int escapeCode = 0;
            int escape = ErTables.NoMatch;
            for (int length = 1; length <= ErTables.MaxEscapeLength; length++)
            {
                escapeCode = (escapeCode << 1) | (int)escapes.Read(1);
                escape = ErTables.LookUpEscape(length, escapeCode);
                if (escape != ErTables.NoMatch)
                {
                    break;
                }
            }

            if (escape == ErTables.NoMatch)
            {
                throw new System.Diagnostics.UnreachableException("The RVLC escape codeword tree is incomplete.");
            }

            value += value < 0 ? -escape : escape;
        }

        return value;
    }

    // length_of_reordered_spectral_data and length_of_longest_codeword (Table 4.52), with the clamps 4.6.16.3.2 gives: 6,144 and 12,288 bits at most for a single channel and for a pair,
    // and 49 for the longest codeword.
    private void HcrHeader(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int length = (int)bits.Read(14);
        int longest = (int)bits.Read(6);
        Int(n, "Reordered Spectral Data Length", start, start + 14, length, Explain.HcrLength, "bits");
        Int(n, "Longest Codeword Length", start + 14, start + 20, longest, Explain.HcrLongest, "bits");
        int maximum = _lastChannelElement == 1 ? 12288 : 6144;
        ics.HcrLength = Math.Min(length, maximum);
        ics.HcrLongest = Math.Min(longest, 49);
        const string Reserved = "a length of reordered spectral data or of the longest codeword in the range the specification reserves, which decoders replace by the largest valid value (4.6.16.3.2)";
        if (ics.HcrLength != length)
        {
            Soft("aac.hcr-lengths-reserved", Reserved, start, start + 14, "Reordered Spectral Data Length");
        }

        if (ics.HcrLongest != longest)
        {
            Soft("aac.hcr-lengths-reserved", Reserved, start + 14, start + 20, "Longest Codeword Length");
        }

        if (parent is not null)
        {
            Close(parent, n!, "Reordered Spectral Data Header", start, bits.Original, $"{Counts.Of(length, "bit", "bits")}, longest codeword {Counts.Of(longest, "bit", "bits")}", Explain.HcrHeader, Topics.ErrorResilience, NodeKind.SideInfo);
        }
    }

    // reordered_spectral_data (Table 4.53): the codewords of the sections in the order of the pre-sorting, divided into segments (4.6.16.3). A skeleton cuts it; the values go into the
    // record in the order the bitstream codes them without the tool, so the decoder takes them as it takes any spectral data.
    private void HcrSpectral(ref AacBits bits, Node? parent, Ics ics)
    {
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.Spectral);
        }
        else
        {
            length = ics.HcrLength;
            bits.Skip(length);
            if (_hcrBits.Length < length)
            {
                _hcrBits = new byte[length];
            }

            AacBits region = bits.Window(start, start + length);
            for (int i = 0; i < length;)
            {
                int take = Math.Min(16, length - i);
                uint chunk = region.Read(take);
                for (int k = take - 1; k >= 0; k--)
                {
                    _hcrBits[i++] = (byte)((chunk >> k) & 1);
                }
            }

            _hcrWords ??= new HcrWord[MaxHcrWords];
            _hcr ??= new Hcr();
            int count = HcrCodewords(ics);
            bool isShort = ics.WindowSequence == 2;
            _hcr.Sort(_hcrWords, count, isShort);
            Span<int> spectrum = _store is not null && ics.Slot >= 0 ? _store.At(ics.Slot).Slice(BlockRecord.Spectrum, 1024) : (_scratchSpectrum ??= new int[1024]);
            spectrum.Clear();
            long escapes = _hcr.Decode(_hcrBits, length, ics.HcrLongest, _hcrWords.AsSpan(0, count), spectrum, out long nonZero, out int last);
            CheckVirtualLimits(ics, spectrum);
            ics.LastLine = last;
            ics.NonZero = nonZero;
            ics.Escapes = escapes;
            _cuts.Add(new BlockCut(CutKind.Spectral, start, length, -1));
        }

        parent?.Add(_where.Bits("Spectral Data", start, start + length, NodeValue.Integer(length, "bits"), Explain.ReorderedSpectralData, Topics.ErrorResilience));
    }

    // The codewords of the block's sections as the reordering sees them, in the order the bitstream codes them without it (the order of SpectralValues), into _hcrWords.
    private int HcrCodewords(Ics ics)
    {
        bool isShort = ics.WindowSequence == 2;
        int count = 0;
        int position = 0;
        int window = 0;
        for (int g = 0; g < ics.Groups; g++)
        {
            int windows = isShort ? ics.GroupLengths[g] : 1;
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                int book = ics.Codebooks[(g * MaxBands) + sfb];
                int width = ics.Offsets[sfb + 1] - ics.Offsets[sfb];
                if (!ErTables.IsSpectral(book))
                {
                    position += width * windows;
                    continue;
                }

                int dimension = Codebooks.Dimension(ErTables.Physical(book));
                for (int w = 0; w < windows; w++)
                {
                    for (int line = 0; line < width; line += dimension)
                    {
                        if (count >= MaxHcrWords)
                        {
                            throw new System.Diagnostics.UnreachableException("A block holds more spectral codewords than its lines allow.");
                        }

                        _hcrWords![count++] = new HcrWord(position + (w * width) + line, ics.Offsets[sfb] + line, window + w, (byte)book, (byte)dimension);
                    }
                }

                position += width * windows;
            }

            window += windows;
        }

        return count;
    }

    // A value beyond the largest its virtual codebook allows (4.6.16.1) breaks the block (docs/design/aac-main-ltp-er.md, decision 5).
    private static void CheckVirtualLimits(Ics ics, ReadOnlySpan<int> spectrum)
    {
        int position = 0;
        bool isShort = ics.WindowSequence == 2;
        for (int g = 0; g < ics.Groups; g++)
        {
            int windows = isShort ? ics.GroupLengths[g] : 1;
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                int book = ics.Codebooks[(g * MaxBands) + sfb];
                int lines = (ics.Offsets[sfb + 1] - ics.Offsets[sfb]) * windows;
                if (book >= 16)
                {
                    int limit = ErTables.LargestValue[book];
                    for (int k = 0; k < lines; k++)
                    {
                        if (Math.Abs(spectrum[position + k]) > limit)
                        {
                            throw new BlockError("aac.value-beyond-virtual-codebook", $"holds a spectral value above the {limit} that its virtual codebook {book} allows", null);
                        }
                    }
                }

                position += lines;
            }
        }
    }
}
