using Encspect.Core;

namespace Encspect.Formats.Aac;

// Reads a stream's raw data blocks in order, for MP4 access units and ADTS frames alike: counts
// their coding, keeps what their nodes are rebuilt from (UnitStore), and reports what they break,
// once per kind with a count. A block whose reading stops is read again with nodes, which places
// the finding at the node it stopped in.
internal sealed class BlockLog
{
    // Longer access units cannot be valid: the 6144 bits per channel of the decoder's input buffer
    // that ISO/IEC 14496-3 allows, for the 48 channels a program can have, stay below it. Only this
    // much of a longer one is read.
    public const int MaxBlockBytes = 1 << 16;

    private readonly BlockReader _reader;
    private readonly FindingCollector findings;
    private readonly StreamSetup setup;

    public BlockLog(StreamSetup setup, FindingCollector findings)
    {
        this.setup = setup;
        this.findings = findings;
        Recorder = new CodingRecorder(setup);
        _reader = new BlockReader(setup, Tally, Recorder);
    }

    public StreamSetup Setup => setup;

    // The decoding of the stream, or null where its coding is not decoded: the walk then stores values for the blocks it is given the feed for.
    public DecodeFeed? Feed { get; set; }

    // Whether a stream of this configuration is decoded: AAC Main with frames of 1,024 samples, LC and LTP with 1,024 or 960, with SBR and PS where the stream has them (downsampled SBR included), and the error
    // resilient ER AAC LC and LTP (1,024 or 960 samples) and LD (512 or 480) at epConfig 0 without SBR (docs/design/aac-main-ltp-er.md, "What waits"), ER AAC ELD at epConfig 0 with its own low delay SBR, and Extended HE-AAC (UsacRefusal).
    public static bool CanDecode(AacConfig config) => Refusal(config) is null;

    // Why a stream is not decoded, or null where it is.
    public static string? Refusal(AacConfig config)
    {
        switch (config.ObjectType)
        {
            case 1:
                return config.CoreFrameLength == 1024 ? null : "AAC Main with frames of 960 samples is not decoded (its predictor bands are defined for 1,024)";
            case 2 or 4:
                return config.CoreFrameLength is 1024 or 960 ? null : "Only AAC LC and LTP with frames of 1,024 or 960 samples are decoded";
            case 17 or 19:
                return config.EpConfig != 0 ? $"ER AAC with epConfig {config.EpConfig} (the error protection tool) is not decoded"
                    : config.Sbr == true ? "SBR over ER AAC is not decoded"
                    : StreamSetup.CanRead(config) ? null : "The channel configuration of the ER AAC stream names no elements of er_raw_data_block (ISO/IEC 14496-3 Table 4.21)";
            case 23:
                return config.EpConfig != 0 ? $"ER AAC with epConfig {config.EpConfig} (the error protection tool) is not decoded"
                    : config.Sbr == true ? "SBR over ER AAC is not decoded"
                    : StreamSetup.CanRead(config) ? null : "The channel configuration of the ER AAC stream names no elements of er_raw_data_block (ISO/IEC 14496-3 Table 4.21)";
            case 39:
                return config.EpConfig != 0 ? $"ER AAC with epConfig {config.EpConfig} (the error protection tool) is not decoded"
                    : StreamSetup.CanRead(config) ? null : "The channel configuration of the ER AAC stream names no elements of er_raw_data_block_eld (ISO/IEC 14496-3 Table 4.80)";
            case 42:
                return UsacRefusal(config);
            default:
                return "Only AAC Main, LC and LTP, ER AAC LC, LTP, LD and ELD, and Extended HE-AAC are decoded";
        }
    }

    // What Extended HE-AAC the decoder takes: the frequency domain core (docs/design/usac.md, pull request 2) and eSBR at the ratios 2:1, 8:3 and 4:1 with copy-up patching or the QMF-based harmonic transposer, inter-TES, bs_sbr_preprocessing and PVC, with or without a low frequency element, MPEG Surround 2-1-2 and the linear prediction domain core; time-warped MDCT waits.
    private static string? UsacRefusal(AacConfig config)
    {
        if (!UsacSetup.CanRead(config))
        {
            return "The configuration of the Extended HE-AAC stream gives no core frame length, sample rate or element list that its access units can be decoded with";
        }

        if (!config.UsacLayout!.Elements.Any(x => x.Kind is "SCE" or "CPE" or "LFE"))
        {
            return "The configuration of the Extended HE-AAC stream lists no single channel, channel pair or LFE element, so it has no audio channel to decode";
        }

        foreach (UsacElementLayout element in config.UsacLayout!.Elements)
        {
            if (element is { Kind: "CPE", StereoConfigIndex: > 0 })
            {
                if (element.StereoConfigIndex == 3 && config.UsacLayout!.Elements.Any(x => x.HarmonicSbr))
                {
                    return "harmonic SBR after the MPEG Surround upmix (stereoConfigIndex 3) is not defined by ISO/IEC 23003-3";
                }

                UsacSetup usac = new(config, config.UsacLayout!);
                if (element.Mps is not { ParameterBands: > 0, DecorrelationConfig: <= 2 } || usac.SbrRatioIndex == 0 || usac.OutputFrameLength / 64 is not (32 or 64))
                {
                    return "Extended HE-AAC with MPEG Surround 2-1-2 of a configuration without parameter bands, with a reserved decorrelator or without SBR, or with a frame of other than 32 or 64 time slots, is not decoded";
                }

                if (element.Mps.PhaseBands(element.StereoConfigIndex > 1) > 28)
                {
                    return "Extended HE-AAC with MPEG Surround 2-1-2 of a configuration with more than 28 bands that carry residual or phase data is not decoded (libxaac refuses it at creation)";
                }
            }

            if (element.TimeWarpedMdct)
            {
                return "Extended HE-AAC with time-warped MDCT is not decoded (libxaac refuses it and no conformance stream codes it)";
            }
        }

        return null;
    }

    // SBR that works at the core's rate (the extension rate equals the core's, so SBR fills the band up to half of it).
    private static bool IsDownsampled(AacConfig config) => config.Sbr == true && config.ExtensionSampleRate is { } extension && extension == config.CoreSampleRate;

    // The decoding of a stream: every AAC stream has a session, where a decoder is registered, and the decoder takes the configurations CanDecode names and refuses the others.
    public static DecodeFeed CreateFeed(AnalysisContext context, Node stream, AacConfig config, IReadOnlyList<Speaker>? layout = null, string? refusal = null)
    {
        string? reason = refusal ?? Refusal(config);
        UsacSetup? usac = config.IsUsac && UsacSetup.CanRead(config) ? new UsacSetup(config, config.UsacLayout!) : null;
        if (usac is not null)
        {
            return new(context, stream, new DecodeConfig(config.ObjectType, usac.CoreSampleRate, usac.RateIndex, usac.OutputFrameLength, false, false, layout ?? config.OutputLayout, reason, true, false, true, usac),
                reason is null, usac.ChannelStreams);
        }

        return new(context, stream, new DecodeConfig(config.ObjectType, config.CoreSampleRate, StreamSetup.SampleRateIndex(config.CoreSampleRate), config.CoreFrameLength,
            config.Sbr == true, config.Ps == true, layout ?? config.OutputLayout, reason, config.Ps == false, IsDownsampled(config), config.Sbr == false, LdMps: config.ObjectType == 39 ? config.LdMps : null,
            IsLdMpsApplied: config.HasLdMpsUpmix, LdMpsNotApplied: config.LdMpsNotApplied, Elements: config.Elements), reason is null, config.HasLdMpsUpmix ? 2 : config.Channels ?? 1);
    }

    // The delay SBR adds to the decoded output against the core's, in samples per channel at the output rate, and what the figure says (the "SBR Delay" node); null for a stream
    // without SBR, for USAC, whose timing ISO/IEC 23003-3 sets, and for SBR over an error resilient type that has no low delay SBR, which no clause covers. The values of the standard
    // SBR are those of ISO/IEC 14496-3 1.6.7.2 Table 1.34, those of the low delay SBR are measured on the decoder's own filter banks (SbrDelayTests).
    public (NodeValue Value, string Description)? SbrDelay(AacConfig config)
    {
        if (!config.HasSbr || config.IsUsac)
        {
            return null;
        }

        if (config.ObjectType == 39)
        {
            // With low delay MPEG Surround applied, SBR runs in that tool's filter bank (ISO/IEC 14496-3 4.6.20.4), which delays more than low delay SBR's own.
            return !config.HasLowDelaySbr ? null
                : config.HasLdMpsUpmix ? config.IsLowDelaySbrDualRate
                    ? (NodeValue.Decimal(256.5, 1, "samples"), Explain.LowDelaySbrDelayWithSurround)
                    : (NodeValue.Integer(128, "samples"), Explain.LowDelaySbrDelayWithSurroundDownsampled)
                : config.IsLowDelaySbrDualRate ? (NodeValue.Decimal(64.5, 1, "samples"), Explain.LowDelaySbrDelay)
                : (NodeValue.Integer(32, "samples"), Explain.LowDelaySbrDelayDownsampled);
        }

        // The object types SBR combines with (Table 1.2), without the error resilient ones.
        return config.ObjectType is not (1 or 2 or 3 or 4 or 6) ? null
            : IsDownsampled(config) ? (NodeValue.Integer(481, "samples"), Explain.SbrDelayDownsampled)
            : Tally.HasSbrEnhancements ? (NodeValue.Integer(3010, "samples"), Explain.SbrDelayEnhanced)
            : (NodeValue.Integer(962, "samples"), Explain.SbrDelayDualRate);
    }

    // The delay of low delay MPEG Surround's filter bank on a stream without SBR, in samples per channel at the output rate (the "MPEG Surround Delay" node; with SBR, the delay is part of
    // "SBR Delay"): ISO/IEC 23003-2 5.4.3.1 states 256 for the bank of 64 bands, and that of 32 bands takes half. Null where the upmix is not applied.
    public static (NodeValue Value, string Description)? LdMpsDelay(AacConfig config) =>
        !config.HasSbr && config.HasLdMpsUpmix
            ? (NodeValue.Integer(config.LdMps!.FilterBankBands == 64 ? 256 : 128, "samples"), Explain.LowDelayMpsDelay)
            : null;

    public CodingTally Tally { get; } = new();

    // The samples of the blocks whose SBR payload the decoder loses, for a stream it decodes with SBR (DecodeFeed.HasLostSbr; implicit SBR over ER AAC is refused there). They count as lost
    // in the report as the blocks the reading refuses do, because the parser's finding decides them.
    public long SbrLostSamples(AacConfig config) =>
        Tally.SbrLostBlocks > 0 && config.HasSbr && !config.IsUsac && Refusal(config) is null && !(config.IsSbrImplicit && config.ObjectType is 17 or 19 or 23)
            ? Tally.SbrLostBlocks * (IsDownsampled(config) ? 1L : 2L) * config.CoreFrameLength
            : 0;

    public UnitStore Store { get; } = new();

    // The coding series of the stream, recorded as the tally is counted.
    public CodingRecorder Recorder { get; }

    // Ends the unit (access unit, ADTS frame or ADIF block) whose blocks were read since the last one.
    public void EndUnit()
    {
        Tally.EndUnit();
        Recorder.EndUnit();
    }

    // The blocks read next follow bytes that were not read, so no window sequence follows one before.
    public void Gap() => _reader.ForgetWindows();

    public int Count { get; private set; }

    // Blocks the decoder is offered as lost that were not read: those a frame declares and does not hold, and a packet the container cut.
    public int Skipped { get; private set; }

    public void Skip() => Skipped++;

    // Whether the unit read last has a finding of its own syntax that did not end its reading.
    public bool HasSoftFindings => _reader.SoftFindings.Count > 0;

    // Whether the container's checksum over the unit read next fails.
    public bool IsFailedUnit { set => _reader.IsFailedUnit = value; }

    // The elements of the block read last, for its CRC.

    public IReadOnlyList<ElementSpan> LastElements => _reader.Elements;

    // Reads the block at bits [start, limit) of data, which where places; unitNode makes the node of
    // its access unit or frame for findings that have no node of their own. Returns where the store
    // keeps it and what reading it came to.
    public (long Position, BlockResult Result) Read(ReadOnlySpan<byte> data, int start, int limit, UnitBytes where, Func<Node> unitNode, bool report = true, bool decode = true)
    {
        limit = Math.Min(limit, start + (MaxBlockBytes * 8));
        BlockReader reader = _reader;
        BlockResult result = reader.Read(data, start, limit, Count, where, decode ? Feed?.Store : null);
        if (!result.Ok || !report)
        {
            reader.ForgetWindows();
        }

        long position;
        List<Node>? located = null;
        if (result.Ok)
        {
            position = Store.AddSkeleton(data, start, result.End, reader.Cuts, reader.IsRebuilt, reader.IsUnreadable);
        }
        else if (!report)
        {
            position = Store.AddWhole(data, start, limit, reader.IsRebuilt, reader.IsUnreadable);
        }
        else
        {
            position = Store.AddWhole(data, start, limit, reader.IsRebuilt, reader.IsUnreadable);
            var locator = new BlockReader(reader.Setup, null);
            locator.RestoreSbrState(reader.SbrHeadersBefore, reader.PsStatesBefore);
            locator.RestoreAuthLevels(reader.AuthLevelsBefore);
            located = locator.Nodes(data, start, limit, where, out BlockError? locatedError, reader.IsRebuilt, reader.IsUnreadable);
            // The pass that locates the error starts without the state the unit follows (a dependent unit has none): where it finds another error than the reading did, the reading's stands.
            BlockError error = locatedError is not null && result.Error is { } read && locatedError.Code != read.Code ? read : locatedError ?? result.Error!;
            Node node = error.Node ?? unitNode();
            string element = error.Element ?? "access unit";
            long offset = node.Offset;
            string message = error.Message;
            string unitName = setup.IsUsac ? "access unit" : "raw data block";
            string rest = element == unitName ? "" : $"; the rest of its {unitName} is not read";
            findings.Add(Severity.Warning, error.Code, node, count => count == 1
                ? $"The {element} at 0x{offset:X} {message}{rest}."
                : $"{Counts.Number(count)} {unitName}s are not read to their end; in the first, the {element} at 0x{offset:X} {message}.");
        }

        if (position >= 0)
        {
            if (!result.Ok)
            {
                Store.NoteSbrState(position, reader.SbrHeadersBefore, reader.PsStatesBefore);
            }

            Store.NoteSetup(position, reader.Setup, setup);
            Store.NoteAuthLevels(position, reader.AuthLevelsBefore);
            if (reader.BlockUniDrcConfig is { } uniDrcConfig)
            {
                Store.NoteUniDrcConfig(position, uniDrcConfig);
            }
        }

        foreach (SoftFinding soft in report ? reader.SoftFindings : [])
        {
            // The tree reads a block that stops as the locating pass does, without the state the unit follows,
            // so it may end before the finding's node; the finding then points to the unit.
            Node node = soft.Node is { } own && (located is null || Holds(located, own)) ? own : unitNode();
            long offset = node.Offset;
            string what = soft.Message;
            string alone = soft.Alone ?? what;
            string ofFirst = soft.OfFirst is null ? $"; the first at 0x{offset:X}" : $"; the first, at 0x{offset:X}, {soft.OfFirst}";
            findings.Add(soft.Level ?? SeverityOf(soft.Code), soft.Code, node, count => count == 1
                ? $"The {(setup.IsUsac ? "access unit" : "raw data block")} at 0x{offset:X} holds {alone}."
                : $"{Counts.Number(count)} {(setup.IsUsac ? "access units hold" : "raw data blocks hold")} {what}{ofFirst}.");
        }

        Count++;
        return (position, result);
    }

    private static bool Holds(IReadOnlyList<Node> nodes, Node sought) =>
        nodes.Any(node => (node.Name == sought.Name && node.Offset == sought.Offset && node.Length == sought.Length) || Holds(node.Children, sought));

    // Counts a block as evidence for implicit SBR and PS (CodingTally.IsSbrEvident): one read to its end
    // whose frame is intact; its SBR payload counts where it follows a channel element, readable or not
    // (BlockReader.TallySbr). index is the block's number in the log. The callers leave out the blocks of
    // frames they flag as damaged.
    public void AddEvidence(BlockResult result, int index, int skipped = -1)
    {
        // The block's place among the blocks the decoder is offered: those read, and those a frame declares and does not hold (Skip).
        int place = index + (skipped < 0 ? Skipped : skipped);
        // The decoder decides at the first evidence block among the first blocks too (DecodeFeed.MaxUndecided), else as the configuration says.
        if (!result.Ok || (Tally.EvidenceBlocks == 0 && place >= DecodeFeed.MaxUndecided))
        {
            return;
        }

        if (Tally.EvidenceBlocks == 0)
        {
            Tally.FirstBlockHasSbr = result.HasSbrEvidence;
        }
        else if (Tally.FirstDisagreeingBlock < 0 && result.HasSbrEvidence != Tally.FirstBlockHasSbr)
        {
            Tally.FirstDisagreeingBlock = index;
        }

        Tally.EvidenceBlocks++;
        if (result.HasSbrEvidence)
        {
            Tally.SbrEvidenceBlocks++;
            if (Tally.FirstSbrEvidenceBlock < 0)
            {
                Tally.FirstSbrEvidenceBlock = index;
            }
        }

        if (result.HasPs)
        {
            Tally.PsEvidenceBlocks++;
        }
    }

    internal const string SbrCrc = "SBR CRC-10";

    // The checksums the stream's SBR payloads store (EXT_SBR_DATA_CRC), with the ones a frame or unit stores: those the reading compared.
    public static IReadOnlyList<ChecksumTally> StoredChecksums(CodingTally? tally, ChecksumTally? frames = null)
    {
        var list = new List<ChecksumTally>(2);
        if (frames is not null)
        {
            list.Add(frames);
        }

        if (tally is { SbrCrcChecked: > 0 })
        {
            list.Add(new ChecksumTally { Name = SbrCrc, Covers = ChecksumCoverage.CodedData, Stored = tally.SbrCrcChecked, Checked = tally.SbrCrcChecked, Failed = tally.SbrCrcFailed });
        }

        return list;
    }

    private static Severity SeverityOf(string code) => code switch
    {
        "aac.sbr-before-header" => Severity.Info,
        // Reference decoders upsample such a block from the core, so the finding states what Encspect's decoder does (as aac.sbr-before-header does), as information.
        "aac.sbr-payload-missing" => Severity.Info,
        "aac.layout-changed" => Severity.Info,
        "aac.sbr-patches-over-limit" => Severity.Info,

        // FDK AAC's encoder writes such transitions in several of the fixtures, and the records of tests/fixtures/*/official-decoders.json list no unit of them that a decoder refuses
        // or conceals: the finding states what the stream does, as information.
        "aac.window-slopes-differ" => Severity.Info,
        _ => Severity.Warning,
    };

    // The nodes of the block the store keeps at position, read again; where places them.
    public static List<Node> Nodes(UnitStore store, StreamSetup setup, long position, UnitBytes where)
    {
        var reader = new BlockReader(store.SetupAt(position) ?? setup, null);
        UnitStore.Entry entry = store.Read(position);
        if (entry.IsWhole)
        {
            (IReadOnlyList<KeyValuePair<int, SbrHeader>> headers, IReadOnlyList<KeyValuePair<int, int>> psStates) = store.SbrStateAt(position);
            reader.RestoreSbrState(headers, psStates);
        }

        reader.RestoreAuthLevels(store.AuthLevelsAt(position));
        return reader.Nodes(entry, where, store.UniDrcConfigBefore(position));
    }

    // The access unit's or frame's figures for its node's summary: its elements, by the packed IDs
    // of BlockResult.Elements.
    public static string ElementList(int packed, bool usac = false)
    {
        int count = (packed >> 24) & 0xF;
        if (count == 0)
        {
            return "END";
        }

        var names = new List<string>(Math.Min(count, 8));
        for (int i = 0; i < Math.Min(count, 8); i++)
        {
            int id = (packed >> (3 * i)) & 7;
            names.Add(usac && id == 4 ? "EXT" : AacTables.ElementName(id));
        }

        return string.Join(", ", names) + (count > 8 ? ", ..." : string.Empty);
    }

    // The ID of the block's first element, or -1 where it holds none but END.
    public static int FirstElement(int packed) => ((packed >> 24) & 0xF) == 0 ? 7 : packed & 7;

    // The findings of what the stream's blocks hold as a whole: SBR and PS that the configuration
    // does not signal, or signals absent. node is the configuration's node, or the stream's; where
    // names the configuration ("The AudioSpecificConfig", "ADTS"). Implicit SBR and PS rest on the
    // evidence of AddEvidence, the signaled-absent findings on every block that holds a payload. isRateContradicted leaves out what would name the rate or explain the codec from blocks read
    // at a rate they contradict.
    public void ReportSignaling(AacConfig config, Node node, string where, bool isRateContradicted = false)
    {
        CodingTally tally = Tally;
        if (tally.PresentationModeOne is { } modeOne && (tally.DynamicRangeBlocks == 0 || !tally.CompressionValueSeen))
        {
            string lacks = tally.DynamicRangeBlocks == 0 ? (tally.CompressionValueSeen ? "dynamic_range_info" : "neither dynamic_range_info nor a compression_value") : "a compression_value";
            findings.AddNow(Severity.Warning, "aac.ancillary-presentation-mode-incomplete",
                $"The stream uses drc_presentation_mode 1 but no raw data block holds {lacks}, where ETSI TS 101 154 C.5.4 asks for both with it; a value sent once stays in force until it is sent again (C.5.2.8).", modeOne);
        }

        if (config.ObjectType == 39 && config.LdMps is null && tally.LdMpsPayloadBlocks > 0)
        {
            findings.AddNow(Severity.Warning, "aac.ld-mps-missing", $"{Counts.Number(tally.LdMpsPayloadBlocks)} of {Counts.Number(tally.Blocks)} raw data blocks carry low-delay MPEG Surround data, but {where} holds no LDSpatialSpecificConfig to read it with.", node);
        }
        else if (config.ObjectType == 39 && config.LdMps is not null && tally.LdMpsPayloadBlocks == 0 && tally.Blocks > tally.DamagedBlocks)
        {
            findings.AddNow(Severity.Warning, "aac.ld-mps-missing", $"{where} configures low-delay MPEG Surround, but none of the {Counts.Number(tally.Blocks)} raw data blocks carries its data.", node);
        }

        if (config.Ps != false && config.Channels is > 1 && (config.Ps == true || tally.PsEvidenceBlocks > 0))
        {
            string signaled = config.Ps == true ? $"{where} signals PS" : string.Empty;
            string found = tally.PsEvidenceBlocks > 0
                ? $"{(signaled.Length > 0 ? ", and " : string.Empty)}{Counts.Number(tally.PsEvidenceBlocks)} of {Counts.Number(tally.EvidenceBlocks)} raw data blocks carry the parametric stereo extension's ID"
                : string.Empty;
            findings.AddNow(Severity.Warning, "aac.ps-without-mono-core",
                $"{signaled}{found}, but the core has {config.Channels} channels; parametric stereo applies only to a core of one channel (ISO/IEC 14496-3 1.5.2.3), so the report shows the stream without it.", node);
        }

        if (tally.SbrBlocks == 0)
        {
            if (config.Sbr == true && !config.IsUsac && !AacTables.IsErrorResilient(config.ObjectType) && tally.Elements[0] + tally.Elements[1] > 0)
            {
                findings.AddNow(Severity.Info, "aac.sbr-signaled-without-payload",
                    $"{where} signals SBR, but none of the {Counts.Number(tally.Blocks)} raw data blocks holds an SBR payload, which 4.5.2.8.2.2 puts after each single channel and channel pair element; the decoder writes the core upsampled, and the measurements leave it out.", node);
            }

            return;
        }

        if (config.Sbr == false && config.IsSbrRefused)
        {
            findings.AddNow(Severity.Warning, "aac.sbr-data-unused",
                $"{Counts.Number(tally.SbrBlocks)} of {Counts.Number(tally.Blocks)} raw data blocks hold SBR data, which is not used: the configuration signals SBR with an extension rate below the core's, and the stream is read as AAC at the core rate.", node);
            return;
        }

        if (config.Sbr == false)
        {
            findings.AddNow(Severity.Warning, "aac.sbr-signaled-absent",
                $"{where} signals SBR absent, but {Counts.Number(tally.SbrBlocks)} of {Counts.Number(tally.Blocks)} raw data blocks hold SBR data; ffmpeg's decoder ignores it, other decoders may apply it.", node);
            return;
        }

        if (config.Ps == false && config.Sbr == true && tally.PsBlocks > 0)
        {
            findings.AddNow(Severity.Warning, "aac.ps-signaled-absent",
                $"{where} signals PS absent, but {Counts.Number(tally.PsBlocks)} of {Counts.Number(tally.Blocks)} raw data blocks carry the parametric stereo extension; ffmpeg's decoder warns and ignores it, as the report does.", node);
        }

        // Where the header's rate contradicts the blocks (aac.header-rate-not-core) the figures these rest on are not the audio's.
        if (isRateContradicted)
        {
            return;
        }

        string units = $"{Counts.Number(tally.SbrEvidenceBlocks)} of {Counts.Number(tally.EvidenceBlocks)} raw data blocks";
        if (config.Sbr is null && tally.IsSbrInconsistent)
        {
            findings.AddNow(Severity.Warning, "aac.sbr-inconsistent",
                $"The first raw data block that is read to its end {(tally.FirstBlockHasSbr ? "holds SBR data" : "holds none")}, which decides the stream as {(tally.FirstBlockHasSbr ? "HE-AAC" : "plain")} as FFmpeg 6.1.1 does, but {units} hold SBR data; the first block that disagrees is raw data block {Counts.Number(tally.FirstDisagreeingBlock + 1)}.", node);
        }

        if (config.IsSbrImplicit)
        {
            string codec = config.HasPs ? "HE-AAC v2" : "HE-AAC";
            string ps = config.HasPs ? $", and {Counts.Number(tally.PsEvidenceBlocks)} carry the parametric stereo extension" : string.Empty;
            findings.AddNow(Severity.Info, "aac.implicit-sbr",
                $"{(where == "ADTS" ? "ADTS cannot signal SBR or PS explicitly" : $"{where} signals no SBR")}, but {units} hold SBR data{ps}: the stream is {codec}, signaled only implicitly, with an output rate of {Counts.Number(config.OutputSampleRate)} Hz. "
                + (config.CoreSampleRate > 24000 ? $"the faad CLI doubles only a core rate of up to 24 kHz, so it plays this one at {Counts.Number(config.CoreSampleRate)} Hz. " : string.Empty)
                + $"Decoders without SBR play the {AacTables.ObjectTypeName(config.ObjectType)} core at {Counts.Number(config.CoreSampleRate)} Hz.", node);
        }
        else if (config.IsPsImplicit)
        {
            findings.AddNow(Severity.Info, "aac.implicit-ps",
                $"{where} signals SBR but nothing about PS, and {Counts.Number(tally.PsEvidenceBlocks)} of {Counts.Number(tally.EvidenceBlocks)} raw data blocks carry the parametric stereo extension: the stream is HE-AAC v2, "
                + "with PS signaled only implicitly. Decoders without PS play the mono downmix.", node);
        }
        else if (config.Sbr is null && tally.SbrEvidenceBlocks > 0)
        {
            findings.AddNow(Severity.Info, "aac.sbr-data-sparse",
                $"{where} signals no SBR, and the first raw data block that is read to its end and not in a damaged frame holds none, which decides the stream as plain {AacTables.ObjectTypeName(config.ObjectType)} as FFmpeg 6.1.1 does, so the report shows the core alone; {units} hold SBR data after a channel element.", node);
        }
    }
}
