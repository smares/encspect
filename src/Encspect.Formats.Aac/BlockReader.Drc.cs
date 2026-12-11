using Encspect.Core;

namespace Encspect.Formats.Aac;

// The DRC and loudness carriers of an AAC raw data block that are not dynamic_range_info (which BlockReader.Elements reads with the fill element): MPEG4_ancillary_data in a data
// stream element (ISO/IEC 14496-3:2019 Table 4.12) and the MPEG-D DRC payload uniDrc() of EXT_UNI_DRC (Table 4.59). Both state gains and levels for a decoder that applies them; nothing
// here is applied.
internal sealed partial class BlockReader
{
    // The stream's last uniDrcConfig() and loudnessInfoSet() read in-band, which later payloads' gains are read with; the tally pass keeps them from block to block.
    private MpegDrcConfig? _uniDrcConfig;

    // The last uniDrcConfig() the tally pass read in the block it just read, null where the block read none; BlockLog notes it with the block's position.
    public MpegDrcConfig? BlockUniDrcConfig { get; private set; }

    // What the block's DRC payloads state, which the findings that compare them are made from: the first MPEG4_ancillary_data's instance tag, its position and the first audio
    // element's tag; whether the block has dynamic_range_info, a compression_value and drc_presentation_mode 1.
    private int _firstAudioTag;
    private int _ancillaryTag;
    private int _ancillaryTagAt;
    private bool _blockDynamicRange;
    private bool _blockCompressionValue;
    private bool _blockCompressionOn;
    private int _dolbyChannelsAt;
    private bool _blockGainCounted;
    private int _presentationAt;

    private void ResetDrcBlock()
    {
        BlockUniDrcConfig = null;
        _firstAudioTag = -1;
        _ancillaryTag = -1;
        _ancillaryTagAt = -1;
        _blockDynamicRange = false;
        _blockCompressionValue = false;
        _blockCompressionOn = false;
        _dolbyChannelsAt = -1;
        _blockGainCounted = false;
        _presentationAt = -1;
    }

    private void NoteAudioElement(int tag)
    {
        if (_firstAudioTag < 0)
        {
            _firstAudioTag = tag;
        }
    }

    // The checks that need the whole block: the data stream element's tag against the first audio element's (4.5.2.14.1.2), and drc_presentation_mode 1 against the block's
    // dynamic_range_info and compression_value (4.5.2.14.2.6).
    private void EndDrcBlock()
    {
        if (_tally is null)
        {
            return;
        }

        if (_ancillaryTag >= 0 && _firstAudioTag >= 0 && _ancillaryTag != _firstAudioTag)
        {
            Soft("aac.ancillary-tag-mismatch", $"MPEG4_ancillary_data in a data stream element of the instance tag {_ancillaryTag}, where 4.5.2.14.1.2 gives it the tag {_firstAudioTag} of the first audio element it applies to", _ancillaryTagAt, _ancillaryTagAt + 4, "Element Instance Tag");
        }

        if (_dolbyChannelsAt >= 0 && !(_setup.ChannelConfiguration == 1 && _hasPs))
        {
            Soft("aac.ancillary-dolby-surround-channels", "MPEG4_ancillary_data with a dolby_surround_mode other than 0 in a stream of other than two channels, where Table 4.133 requires 0", _dolbyChannelsAt, _dolbyChannelsAt + 2, "Dolby Surround Mode");
        }

        if (_presentationAt >= 0 && !(_blockDynamicRange && _blockCompressionValue))
        {
            Soft("aac.ancillary-presentation-mode-incomplete", "drc_presentation_mode 1 in a block that does not hold both dynamic_range_info and a compression_value, which 4.5.2.14.2.6 asks for", _presentationAt, _presentationAt + 2, "DRC Presentation Mode");
        }
    }

    // The bytes of a data stream element: MPEG4_ancillary_data where they are it, else bytes as ever. A payload of a size the structure can have is kept whole in a skeleton, so the
    // two passes see the same bytes; the others are cut as before.
    private void DataBytes(ref AacBits bits, Node? n, int count, int elementStart, int tag)
    {
        if (count is < AncillaryData.MinimumBytes or > AncillaryData.MaximumBytes)
        {
            Payload(ref bits, n, count * 8, "Data", Explain.DseData);
            return;
        }

        int start = bits.Original;
        AacBits probe = bits;
        if (probe.IsSkeleton)
        {
            probe.TakeCut();
        }

        if ((long)count * 8 > probe.Remaining)
        {
            Payload(ref bits, n, count * 8, "Data", Explain.DseData);
            return;
        }

        var data = new byte[count];
        for (int i = 0; i < count; i++)
        {
            data[i] = (byte)probe.Read(8);
        }

        AncillaryData? ancillary = AncillaryData.TryRead(data);
        if (ancillary is null)
        {
            Payload(ref bits, n, count * 8, "Data", Explain.DseData, whole: true);
            return;
        }

        if (bits.IsSkeleton)
        {
            bits.TakeCut();
        }
        else
        {
            _cuts.Add(new BlockCut(CutKind.Payload, start, 0, -1));
        }

        bits.Skip(count * 8);
        if (_tally is not null)
        {
            TallyAncillary(ancillary, start, elementStart, tag);
        }

        if (n is not null)
        {
            var node = _where.Bits("MPEG4 Ancillary Data", start, start + (count * 8), NodeValue.Integer(count, "bytes", "byte"), Explain.MpegAncillaryData, Topics.Mpeg4AncillaryData);
            foreach (AncillaryField field in ancillary.Fields)
            {
                node.Add(AncillaryNode(ancillary, field, start));
            }

            if (ancillary.Bits < count * 8)
            {
                node.Add(_where.Bits("Trailing Data", start + ancillary.Bits, start + (count * 8), NodeValue.Integer(count - (ancillary.Bits / 8), "bytes", "byte"), Explain.AncTrailing));
            }

            n.Add(node);
        }
    }

    // What the pass that counts takes from MPEG4_ancillary_data: the figures, the series values and the findings the syntax forbids, each at a node the tree holds.
    private void TallyAncillary(AncillaryData a, int start, int elementStart, int tag)
    {
        CodingTally tally = _tally!;
        tally.AncillaryDataElements++;
        tally.DrcPresentationModes[a.DrcPresentationMode]++;
        if (_ancillaryTag < 0)
        {
            _ancillaryTag = tag;
            _ancillaryTagAt = elementStart + 3;
        }

        AncillaryField At(string name) => a.Fields.First(f => f.Name == name);
        void Flag(string code, string what, string name)
        {
            AncillaryField f = At(name);
            Soft(code, what, start + f.Start, start + f.Start + f.Width, name);
        }

        AncillaryField mode = At("DRC Presentation Mode");
        if (a.DrcPresentationMode == 1)
        {
            _presentationAt = start + mode.Start;
        }

        if (a.DrcPresentationMode == 3)
        {
            Flag("aac.ancillary-reserved-presentation-mode", "MPEG4_ancillary_data with the reserved drc_presentation_mode 3 (Table 4.134)", "DRC Presentation Mode");
        }

        if (a.DolbySurroundMode == 3)
        {
            Flag("aac.ancillary-reserved-dolby-surround-mode", "MPEG4_ancillary_data with the reserved dolby_surround_mode 3 (Table 4.133)", "Dolby Surround Mode");
        }
        else if (a.DolbySurroundMode != 0 && _setup.ChannelConfiguration is not (0 or 2))
        {
            // A mono stream with parametric stereo has two output channels, which the block's SBR data tells only after this element: checked at the block's end.
            AncillaryField dolby = At("Dolby Surround Mode");
            _dolbyChannelsAt = start + dolby.Start;
        }

        if (a.CenterMixLevel >= 0 && a.IsCenterMixLevelOn)
        {
            tally.CenterMixLevels[a.CenterMixLevel]++;
        }

        if (a.SurroundMixLevel >= 0 && a.IsSurroundMixLevelOn)
        {
            tally.SurroundMixLevels[a.SurroundMixLevel]++;
        }

        if (a.CenterMixLevel > 0 && !a.IsCenterMixLevelOn)
        {
            Flag("aac.ancillary-mix-level-off", "MPEG4_ancillary_data with a mix level value other than 0 where its on bit is 0, which 4.5.2.14.1.1 does not allow", "Center Mix Level");
        }
        else if (a.SurroundMixLevel > 0 && !a.IsSurroundMixLevelOn)
        {
            Flag("aac.ancillary-mix-level-off", "MPEG4_ancillary_data with a mix level value other than 0 where its on bit is 0, which 4.5.2.14.1.1 does not allow", "Surround Mix Level");
        }

        if (a.HasCompression)
        {
            _blockCompressionValue = true;
            if (a.IsCompressionOn)
            {
                if (!_blockCompressionOn)
                {
                    tally.CompressionBlocks++;
                    _blockCompressionOn = true;
                }

                tally.CountCompressionValue(a.CompressionValue);
                _recorder?.CompressionGain(AncillaryData.CompressionTenThousandths(a.CompressionValue));
            }
            else if (a.CompressionValue != 0)
            {
                Flag("aac.ancillary-compression-off", "MPEG4_ancillary_data with a compression_value other than 0 where compression_on is 0, which 4.5.2.14.1.1 does not allow", "Compression Gain");
            }
        }

        if (a.SecondSync is >= 0 and not AncillaryData.Sync2)
        {
            Flag("aac.ancillary-sync2", $"MPEG4_ancillary_data whose ancillary_data_sync2 is 0x{a.SecondSync:X2}, where 4.5.2.14.1.1 sets 0xBD", "Ancillary Data Sync 2");
        }
    }

    private static readonly string[] DolbySurroundModes = ["0 (not indicated)", "1 (not Dolby surround encoded)", "2 (Dolby surround encoded)", "3 (reserved)"];
    private static readonly string[] PresentationModes = ["0 (not indicated)", "1 (mode 1)", "2 (mode 2)", "3 (reserved)"];

    // The node of one field of MPEG4_ancillary_data, at start bits into the block.
    private Node AncillaryNode(AncillaryData a, AncillaryField f, int start)
    {
        static (NodeValue, string, string?) T(NodeValue value, string description, string? topic = null) => (value, description, topic);
        (NodeValue value, string description, string? topic) = f.Name switch
        {
            "Ancillary Data Sync" => T(NodeValue.Hex(f.Value, 2), Explain.AncSync),
            "MPEG Audio Type" => T(NodeValue.Text("3 (MPEG-4 audio data)"), Explain.AncAudioType),
            "Dolby Surround Mode" => T(NodeValue.Text(DolbySurroundModes[(int)f.Value]), Explain.AncDolbySurround, null),
            "DRC Presentation Mode" => T(NodeValue.Text(PresentationModes[(int)f.Value]), Explain.AncDrcPresentation, Topics.DynamicRange),
            "Stereo Downmix Mode" => T(NodeValue.Text(f.Value == 0 ? "0 (Lo/Ro)" : "1 (Lo/Ro or Lt/Rt)"), Explain.AncStereoDownmix),
            "HasDownmixLevels" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasDownmixLevels),
            "HasExtension" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasExtension),
            "HasCompression" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasCompression),
            "HasCoarseGrainTimecode" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasCoarse),
            "HasFineGrainTimecode" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasFine),
            "HasCenterMixLevel" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasCenterMix),
            "Center Mix Level" => T(MixLevel(AncillaryData.MixLevelTenths((int)f.Value)), Explain.AncCenterMix),
            "HasSurroundMixLevel" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasSurroundMix),
            "Surround Mix Level" => T(MixLevel(AncillaryData.MixLevelTenths((int)f.Value)), Explain.AncSurroundMix),
            "IsCompressionOn" => T(NodeValue.Boolean(f.Value != 0), Explain.AncCompressionOn),
            "Compression Gain" => T(NodeValue.Decimal(AncillaryData.CompressionTenThousandths((int)f.Value) / 10000.0, 4, "dB", showsSign: true), Explain.AncCompression, Topics.Mpeg4AncillaryData),
            "Coarse Grain Timecode" => T(NodeValue.Text(CoarseTimecode((int)f.Value)), Explain.AncCoarseTimecode),
            "Fine Grain Timecode" => T(NodeValue.Text(FineTimecode((int)f.Value)), Explain.AncFineTimecode),
            "HasExtendedDownmixLevels" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasExtendedLevels),
            "HasDownmixGlobalGains" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasGlobalGains),
            "HasDownmixLfeLevel" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasLfeLevel),
            "Downmix A Level" => T(MixLevel(AncillaryData.MixLevelTenths((int)f.Value)), Explain.AncDownmixA),
            "Downmix B Level" => T(MixLevel(AncillaryData.MixLevelTenths((int)f.Value)), Explain.AncDownmixB),
            "Downmix Gain To 5 Channels" => T(NodeValue.Decimal(f.Value / 100.0, 2, "dB", showsSign: true), Explain.AncGain5),
            "Downmix Gain To 2 Channels" => T(NodeValue.Decimal(f.Value / 100.0, 2, "dB", showsSign: true), Explain.AncGain2),
            "LFE Mix Level" => T(MixLevel(AncillaryData.LfeLevelTenths((int)f.Value)), Explain.AncLfeLevel),
            "Ancillary Data Sync 2" => T(NodeValue.Hex(f.Value, 2), Explain.AncSync2),
            "HasExtendedDownmixLevels2" => T(NodeValue.Boolean(f.Value != 0), Explain.AncHasExtendedLevels2),
            "22.2 LFE Mix Level" => T(MixLevel(AncillaryData.LfeLevelTenths((int)f.Value)), Explain.AncLfe222),
            _ => T(MixLevel(AncillaryData.MixLevelTenths((int)f.Value)), Explain.AncDownmix222),
        };

        return _where.Bits(f.Name, start + f.Start, start + f.Start + f.Width, value, description, topic);
    }

    private static NodeValue MixLevel(int tenths) => tenths == int.MinValue ? NodeValue.Text("minus infinity dB") : NodeValue.Decimal(tenths / 10.0, 1, "dB");

    // coarse_grain_timecode (ETSI TS 101 154 V2.7.1 C.4.2.13): two flag bits, then five bits of hours, six of minutes and three of steps of eight seconds.
    private static string CoarseTimecode(int value) => (value >> 14) != 2
        ? "not set"
        : $"{(value >> 9) & 31:00}:{(value >> 3) & 63:00}:{(value & 7) * 8:00}";

    // fine_grain_timecode (C.4.2.14): two flag bits, then three bits of seconds, five of video frames and six of 1/64 of a frame.
    private static string FineTimecode(int value) => (value >> 14) != 2
        ? "not set"
        : $"+{(value >> 11) & 7} s, frame {(value >> 6) & 31}, {value & 63}/64";

    // extension_payload of EXT_UNI_DRC (Table 4.59): uniDrc() (ISO/IEC 23003-4:2025 Table 54). A configuration in it is the one later gains are read with. Where the unit's bytes are not
    // contiguous in the file the bytes are shown as they were.
    private void UniDrc(ref AacBits bits, Node? n, int start, int end)
    {
        int payloadStart = bits.Original;
        if (!_where.IsContiguous || end - payloadStart < 8)
        {
            Payload(ref bits, n, end - payloadStart, "Other Bits", Explain.OtherBits, inBytes: false);
            return;
        }

        var payload = new Node("UniDrc", 0, 0);
        bool hasLoudness = bits.ReadBit();
        Field(payload, "HasLoudnessInfoSet", payloadStart, payloadStart + 1, NodeValue.Boolean(hasLoudness), Explain.UniDrcLoudnessPresent, Topics.MpegDrc);
        bool hasConfig = false;
        if (hasLoudness)
        {
            hasConfig = bits.ReadBit();
            Field(payload, "HasUniDrcConfig", payloadStart + 1, payloadStart + 2, NodeValue.Boolean(hasConfig), Explain.UniDrcConfigPresent, Topics.MpegDrc);
        }

        bool readable = true;
        if (hasLoudness)
        {
            int baseBit = payloadStart & ~7;
            var fields = new BitFields(_where.Map(bits.CopyRaw(baseBit, end), baseBit / 8), bits.Original - baseBit);
            int fieldsEnd = end - baseBit;
            void Report(Severity severity, string code, string message, Node at)
            {
                if (_tally is not null)
                {
                    string what = $"an EXT_UNI_DRC payload in which {char.ToLowerInvariant(message[0])}{message[1..].TrimEnd('.')}";
                    _soft.Add(new SoftFinding(code, what, at, severity));
                }
            }

            if (hasConfig)
            {
                MpegDrcConfig config = MpegDrcReader.ReadConfig(fields, fieldsEnd, payload, Report);
                _uniDrcConfig = config;
                if (_tally is not null)
                {
                    BlockUniDrcConfig = config;
                }

                readable = config.IsComplete;
                if (_tally is not null)
                {
                    _tally.UniDrcConfig = config;
                }
            }

            if (readable)
            {
                LoudnessInfoSet loudness = MpegDrcReader.ReadLoudness(fields, fieldsEnd, payload, Report);
                if (_tally is not null)
                {
                    _tally.UniDrcLoudness = loudness;
                }
            }

            bits.MoveTo(baseBit + fields.Position);
        }

        if (readable)
        {
            readable = UniDrcGain(ref bits, payload, start, end);
        }

        int rest = end - bits.Original;
        if (!readable && n is not null && rest > 0)
        {
            payload.Add(_where.Bits("Payload", bits.Original, end, NodeValue.Integer(rest, "bits", "bit"), Explain.UniDrcUnread, Topics.MpegDrc));
        }

        if (n is not null)
        {
            Node node = _where.Bits("UniDrc", payloadStart, end, NodeValue.Integer((end - payloadStart + 7) / 8, "bytes", "byte"), Explain.UniDrcPayload, Topics.MpegDrc);
            foreach (Node child in payload.Children)
            {
                node.Add(child);
            }

            n.Add(node);
        }
    }

    // The DRC frame is the AAC frame at the rate the DRC gains are stated for (14496-3:2019 4.5.2.16, Table 4.142): where the configuration states a rate that is a multiple of the
    // core rate (SBR doubles it), the frame holds that multiple of the core frame's samples; any other rate leaves the core frame length.
    internal static int DrcFrameSize(int coreFrameLength, int coreRate, int? configRate) =>
        configRate is { } rate && coreRate > 0 && rate > coreRate && rate % coreRate == 0 && rate / coreRate <= 4 ? coreFrameLength * (rate / coreRate) : coreFrameLength;

    // The uniDrcGain() (Table 55) of an EXT_UNI_DRC payload, read with the stream's last configuration; false where it cannot be read.
    private bool UniDrcGain(ref AacBits bits, Node payload, int start, int end)
    {
        if (_uniDrcConfig is not { IsComplete: true, GainCoefficients: { } coefficients } config)
        {
            Soft("aac.drc-gain-without-config", "an EXT_UNI_DRC payload with a uniDrcGain() that no uniDrcConfig read before it lets be read", start, start + 4, "Extension Type");
            return false;
        }

        int gainStart = bits.Original;
        try
        {
            DrcGainRead read = MpegDrcGain.Read(ref bits, coefficients, config.SampleRate ?? _setup.SampleRate, DrcFrameSize(_setup.FrameLength, _setup.SampleRate, config.SampleRate));
            if (_tally is not null)
            {
                if (read.LowestEighths is { } lowest)
                {
                    if (!_blockGainCounted)
                    {
                        _tally.DrcGainUnits++;
                        _blockGainCounted = true;
                    }

                    _recorder?.UniDrcGain(lowest);
                }

                _tally.DrcGainSequences += read.Sequences.Count;
            }

            if (end - bits.Original >= 8)
            {
                Soft("aac.drc-gain-trailing", $"a DRC payload with {Counts.Bits(end - bits.Original)} after its last gain sequence", start, start + 4, "Extension Type");
            }

            var gain = _where.Bits("UniDrcGain", gainStart, bits.Original, read.LowestEighths is { } low ? NodeValue.Decimal(low / 8.0, 3, "dB") : $"{Counts.Of(read.Sequences.Count, "sequence", "sequences")}", Explain.UniDrcGain, Topics.MpegDrc);
            foreach (DrcGainSequenceRead sequence in read.Sequences)
            {
                NodeValue value = sequence.HasNodes
                    ? $"{Counts.Of(sequence.Nodes, "node", "nodes")}, lowest {sequence.LowestEighths / 8.0:0.###} dB"
                    : NodeValue.Decimal(sequence.LowestEighths / 8.0, 3, "dB");
                gain.Add(_where.Bits("DrcGainSequence", sequence.Start, sequence.End, value, sequence.HasNodes ? Explain.DrcGainSequenceNodes : Explain.DrcGainSequenceSingle, Topics.MpegDrc));
            }

            payload.Add(gain);
            return true;
        }
        catch (Exception e) when (e is BlockOverrun or InvalidDataException)
        {
            Soft("aac.drc-gain-unreadable", "a DRC payload whose gains cannot be read to their end", start, start + 4, "Extension Type");
            return false;
        }
    }
}
