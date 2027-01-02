using Encspect.Core;

namespace Encspect.Formats.Aac;

// AudioSpecificConfig (ISO/IEC 14496-3 1.6.2.1, Table 1.19) with GASpecificConfig (4.4.1, Table
// 4.1), the program config element (4.4.1.1, Table 4.2), ELDSpecificConfig (4.6.20.3, Table 4.199)
// and, at its top level, UsacConfig (ISO/IEC 23003-3 5.2, Table 7). Each field becomes a node at
// the file bits it came from.
internal static class AudioSpecificConfig
{
    private const int SyncSbr = 0x2B7;
    private const int SyncPs = 0x548;

    // The configuration, or null where it is too damaged to say what the stream is; findings say
    // what is wrong either way.
    public static AacConfig? Parse(MappedBytes data, Node node, Action<Severity, string, string, Node> report) => Parse(data, node, report, hasStatedLength: true, data.Length * 8, out _);

    // A configuration of statedBits bits, which need not be a whole number of bytes, as ascLen of StreamMuxConfig version 1 states them.
    public static AacConfig? Parse(MappedBytes data, int statedBits, Node node, Action<Severity, string, string, Node> report) => Parse(data, node, report, hasStatedLength: true, statedBits, out _);

    // A configuration whose length nothing states, as StreamMuxConfig of version 0 carries it: data begins with it and goes on with other things. bits_to_decode() is
    // then 0 (ISO/IEC 14496-3 1.6.3.10), so no backward compatible signal is looked for. bitLength is how many bits the configuration took, or null where its end
    // is unknown, as it was cut or holds a structure that is not analyzed.
    public static AacConfig? ParseUnsized(MappedBytes data, Node node, Action<Severity, string, string, Node> report, out int? bitLength) =>
        Parse(data, node, report, hasStatedLength: false, data.Length * 8, out bitLength);

    private static AacConfig? Parse(MappedBytes data, Node node, Action<Severity, string, string, Node> report, bool hasStatedLength, int statedBits, out int? bitLength)
    {
        var fields = new BitFields(data);
        var state = new State { HasStatedLength = hasStatedLength };
        try
        {
            Read(fields, node, state, report);
        }
        catch (EndOfStreamException)
        {
            report(Severity.Warning, "aac.config-truncated", $"The AudioSpecificConfig ends inside a field, after {fields.Position} of its {Counts.Of(fields.Length, "bit", "bits")}.", node);
            state.IsCut = true;
        }

        // UsacConfig is read to its end, though nothing after it is looked for.
        bitLength = state.IsCut || (state.StoppedEarly && !state.IsUsacRead) ? null : fields.Position;
        if (state.ObjectType is not { } type || state.SampleRate is not { } rate || state.ChannelConfiguration is not { } configuration)
        {
            return null;
        }

        int remaining = statedBits - fields.Position;
        if (hasStatedLength && !state.IsCut && !state.StoppedEarly && remaining >= 8)
        {
            node.Add(Node.FromBits("Unread Bits", data, fields.Position, statedBits, NodeValue.Integer(remaining, "bits"), description: Explain.UnreadBits));
            report(Severity.Info, "aac.config-trailing-bits", $"The AudioSpecificConfig holds {Counts.Of(remaining, "bit", "bits")} after its last field.", node);
        }

        return new AacConfig
        {
            ObjectType = type,
            CoreSampleRate = rate,
            ChannelConfiguration = configuration,
            Channels = state.Channels ?? (configuration == 0 ? null : AacTables.Channels(configuration)),
            Layout = state.Layout,
            Elements = state.Elements,
            Sbr = state.Sbr,
            IsSbrRefused = state.SbrRefused,
            Ps = state.Ps,
            Signaling = state.Signaling,
            ExtensionSampleRate = state.ExtensionSampleRate,
            CoreFrameLength = state.FrameLength,
            EpConfig = state.EpConfig,
            HasSectionResilience = state.SectionResilience,
            HasScalefactorResilience = state.ScalefactorResilience,
            HasSpectralResilience = state.SpectralResilience,
            LdMps = state.LdMps,
            LowDelaySbrHeaders = state.LowDelaySbrHeaders,
            HasLowDelaySbr = state.LowDelaySbr,
            HasLowDelaySbrCrc = state.LowDelaySbrCrc,
            IsLowDelaySbrDualRate = state.LowDelaySbrDualRate,
            UsacSampleRate = state.UsacSampleRate,
            UsacOutputFrameLength = state.UsacOutputFrameLength,
            UsacSbrRatio = state.UsacSbrRatio,
            UsacLayout = state.UsacLayout,
        };
    }

    private static void Read(BitFields f, Node node, State state, Action<Severity, string, string, Node> report)
    {
        int type = ObjectType(f, node, "Audio Object Type", Explain.ObjectType);
        long rateIndex = f.Remaining >= 4 ? f.Look(4) : 0;
        int rate = SampleRate(f, node, "Sample Rate", Explain.SampleRate, report);
        // AAC IIF has no program config element: at 0 its own configuration states the signals.
        int configuration = (int)f.Read(node, "Channel Configuration", 4, Explain.ChannelConfiguration,
            v => v == 0 && type == 47 ? "0 (defined in the iif_specific_config)" : $"{v} ({AacTables.ChannelLayout((int)v)})", Topics.ChannelLayouts);
        state.SampleRate = rate;
        state.ChannelConfiguration = configuration;
        if (AacTables.Channels(configuration) is null && configuration != 0)
        {
            report(Severity.Warning, "aac.reserved-channel-configuration", $"The channel configuration {configuration} is reserved.", node);
        }

        // Hierarchical signaling: SBR (5) or PS (29) first, then the core's object type.
        if (type is 5 or 29)
        {
            state.Sbr = true;
            state.Ps = type == 29 ? true : null;
            state.Signaling = "hierarchical";
            state.ExtensionSampleRate = SampleRate(f, node, "Extension Sample Rate", Explain.ExtensionSampleRate, report, Topics.Sbr);
            type = ObjectType(f, node, "Core Audio Object Type", Explain.CoreObjectType);
            if (type == 22)
            {
                f.Read(node, "Extension Channel Configuration", 4, Explain.ExtensionChannelConfiguration);
            }
        }

        state.ObjectType = type;
        state.FrameLength = type is 23 or 39 ? 512 : 1024;
        switch (type)
        {
            case 1 or 2 or 3 or 4 or 6 or 7 or 17 or 19 or 20 or 21 or 22 or 23:
                GaSpecificConfig(f, node, state, type, configuration, report);
                break;
            case 39:
                EldSpecificConfig(f, node, state, configuration, report);
                break;
            case 47:
                state.FrameLength = IifSpecificConfig.Read(f, node, (int)rateIndex, report, out bool isStopped);
                state.StoppedEarly = isStopped;
                report(Severity.Info, "aac.object-type-not-analyzed", "The audio data of AAC IIF (iif_access_unit) is not read; its configuration is.", node);
                break;
            case 42:
                UsacConfig(f, node, state, report);
                state.StoppedEarly = true;
                state.IsUsacRead = true;
                return;
            default:
                report(Severity.Info, "aac.object-type-not-analyzed",
                    $"The audio object type {type} ({AacTables.ObjectTypeName(type)}) is not analyzed; its configuration is shown up to its object type.", node);
                state.StoppedEarly = true;
                return;
        }

        if (type is 17 or 19 or 20 or 21 or 22 or 23 or 24 or 25 or 26 or 27 or 39)
        {
            long epConfig = f.Read(node, "Error Protection Config", 2, Explain.ErrorProtectionConfig);
            state.EpConfig = (int)epConfig;
            if (epConfig is 2 or 3)
            {
                report(Severity.Info, "aac.error-protection-not-analyzed", "The ErrorProtectionSpecificConfig is not analyzed.", node);
                state.StoppedEarly = true;
                return;
            }
        }

        // 1.6.2.1: backward-compatible explicit signaling, after the core's configuration, where at
        // least 16 bits remain.
        if (state.HasStatedLength && state.Signaling is null && f.Remaining >= 16)
        {
            BackwardCompatibleSignaling(f, node, state, report);
        }

        // ER AAC ELD has SBR only as low delay SBR (4.6.20.3): a backward compatible signal beside ldSbrPresentFlag 0 has no SBR data to go with it, so it is reported and not taken as SBR.
        if (type == 39 && !state.LowDelaySbr && (state.Sbr == true || state.Ps == true))
        {
            report(Severity.Warning, "aac.eld-sbr-signal-without-low-delay-sbr", "An ER AAC ELD configuration signals SBR with a backward compatible extension while its ldSbrPresentFlag is 0, and the stream has no SBR data; the signal is not taken as SBR.", node);
            state.Sbr = false;
            state.Ps = false;
            state.ExtensionSampleRate = null;
        }

        // 1.6.5 defines SBR at the core's rate (downsampled) or twice it; an extension rate below the core's has no decoding, so the stream is read as plain AAC at the core's rate.
        if (state.Sbr == true && type != 39 && state.ExtensionSampleRate is { } extensionRate && extensionRate > 0 && state.SampleRate > 0 && extensionRate < state.SampleRate)
        {
            report(Severity.Warning, "aac.sbr-extension-rate-below-core",
                $"The extension sample rate of {Counts.Number(extensionRate)} Hz is below the core's {Counts.Number(state.SampleRate.GetValueOrDefault())} Hz, which SBR does not define (ISO/IEC 14496-3 1.6.5 gives the core rate or twice it); the stream is read as AAC at the core rate with no band replication.", node);
            state.Sbr = false;
            state.Ps = false;
            state.ExtensionSampleRate = null;
            state.SbrRefused = true;
        }
    }

    private static void BackwardCompatibleSignaling(BitFields f, Node node, State state, Action<Severity, string, string, Node> report)
    {
        if (f.Look(11) != SyncSbr)
        {
            return;
        }

        int start = f.Position;
        var extension = new Node("Sync Extension", 0, 0);
        f.Read(extension, "Sync Extension Type", 11, Explain.SyncExtensionType, v => NodeValue.Hex(v, 3));
        int extensionType = ObjectType(f, extension, "Extension Audio Object Type", Explain.ExtensionObjectType);
        state.Signaling = "backward compatible";
        if (extensionType == 5)
        {
            state.Sbr = f.Flag(extension, "HasSbr", Explain.HasSbr, Topics.Sbr);
            if (state.Sbr == true)
            {
                state.ExtensionSampleRate = SampleRate(f, extension, "Extension Sample Rate", Explain.ExtensionSampleRate, report, Topics.Sbr);
                if (f.Remaining >= 12 && f.Look(11) == SyncPs)
                {
                    f.Read(extension, "Sync Extension Type", 11, Explain.SyncExtensionType, v => NodeValue.Hex(v, 3));
                    state.Ps = f.Flag(extension, "HasPs", Explain.HasPs, Topics.ParametricStereo);
                }
            }
            else
            {
                state.Ps = false;
            }
        }
        else if (extensionType == 22)
        {
            if (f.Flag(extension, "HasSbr", Explain.HasSbr, Topics.Sbr))
            {
                SampleRate(f, extension, "Extension Sample Rate", Explain.ExtensionSampleRate, report, Topics.Sbr);
            }

            f.Read(extension, "Extension Channel Configuration", 4, Explain.ExtensionChannelConfiguration);
        }
        else
        {
            report(Severity.Warning, "aac.unknown-sync-extension",
                $"The sync extension names the audio object type {extensionType} ({AacTables.ObjectTypeName(extensionType)}), which it does not define.", node);
        }

        string summary = state.Sbr == true ? (state.Ps == true ? "SBR and PS present" : "SBR present") : "SBR absent";
        node.Add(f.Span("Sync Extension", start, summary, Explain.SyncExtension, extension, Topics.Sbr));
    }

    private static int ObjectType(BitFields f, Node node, string name, string description)
    {
        int start = f.Position;
        int type = (int)f.Take(5);
        if (type == 31)
        {
            type = 32 + (int)f.Take(6);
        }

        node.Add(f.Span(name, start, $"{type} ({AacTables.ObjectTypeName(type)})", description, topic: Topics.ObjectTypes));
        return type;
    }

    private static int SampleRate(BitFields f, Node node, string name, string description, Action<Severity, string, string, Node> report, string? topic = null)
    {
        int start = f.Position;
        int index = (int)f.Take(4);
        if (index == 15)
        {
            int rate = (int)f.Take(24);
            Node explicitField = node.Add(f.Span(name, start, NodeValue.Integer(rate, "Hz"), description, topic: topic));
            ReportImplausibleRate(rate, explicitField, report);
            return rate;
        }

        Node field = f.Span(name, start, AacTables.SampleRate(index) is { } known ? NodeValue.Integer(known, "Hz") : $"{index} (reserved)", description, topic: topic);
        node.Add(field);
        if (AacTables.SampleRate(index) is not { } value)
        {
            report(Severity.Warning, "aac.reserved-sample-rate", $"The sampling frequency index {index} is reserved.", field);
            return 0;
        }

        return value;
    }

    // An explicit sampling frequency far below any rate AAC defines (the lowest is 7,350 Hz) makes
    // every access unit last many seconds; it is shown as stated and reported.
    private const int ImplausibleRate = 1000;

    private static void ReportImplausibleRate(int rate, Node field, Action<Severity, string, string, Node> report)
    {
        if (rate == 0)
        {
            report(Severity.Warning, "aac.reserved-sample-rate", "The explicit sampling frequency is 0 Hz.", field);
        }
        else if (rate < ImplausibleRate)
        {
            report(Severity.Warning, "aac.implausible-sample-rate",
                $"The explicit sampling frequency is {Counts.Number(rate)} Hz, far below the lowest rate AAC defines (7,350 Hz).", field);
        }
    }

    // 4.4.1, Table 4.1.
    private static void GaSpecificConfig(BitFields f, Node node, State state, int type, int configuration, Action<Severity, string, string, Node> report)
    {
        int full = type == 23 ? 512 : 1024;
        int shortened = type == 23 ? 480 : 960;
        bool isShort = f.Read(node, "Frame Length", 1, Explain.FrameLength, v => NodeValue.Integer(v == 0 ? full : shortened, "samples"), type == 23 ? null : Topics.FrameLength960) != 0;
        state.FrameLength = isShort ? shortened : full;
        if (f.Flag(node, "DependsOnCoreCoder", Explain.DependsOnCoreCoder))
        {
            f.Read(node, "Core Coder Delay", 14, Explain.CoreCoderDelay, v => NodeValue.Integer(v, "samples"));
        }

        bool hasExtension = f.Flag(node, "HasExtension", Explain.HasExtension);
        if (configuration == 0)
        {
            var pce = new Node("Program Config Element", 0, 0);
            int start = f.Position;

            // The element's findings wait for its node, which exists only once it is read: the
            // scratch node it is read into is not in the tree.
            var findings = new List<(Severity Severity, string Code, string Message)>();
            int channels = ProgramConfigElement.Read(f, pce, 0, (severity, code, message, _) => findings.Add((severity, code, message)), out PceChannels channelMap);
            Node element = node.Add(f.Span("Program Config Element", start, NodeValue.Integer(channels, "channels"), Explain.ProgramConfigElement, pce, Topics.ChannelLayouts));
            foreach ((Severity severity, string code, string message) in findings)
            {
                report(severity, code, message, element);
            }

            state.Channels = channels;
            state.Layout = channelMap.Speakers;
            state.Elements = channelMap.Elements;
        }

        if (type is 6 or 20)
        {
            f.Read(node, "Layer Number", 3, Explain.LayerNumber);
        }

        if (hasExtension)
        {
            if (type == 22)
            {
                f.Read(node, "Number of Subframes", 5, Explain.SubframeCount);
                f.Read(node, "Layer Length", 11, Explain.LayerLength);
            }

            if (type is 17 or 19 or 20 or 23)
            {
                state.SectionResilience = f.Flag(node, "HasSectionDataResilience", Explain.SectionResilience);
                state.ScalefactorResilience = f.Flag(node, "HasScalefactorDataResilience", Explain.ScalefactorResilience);
                state.SpectralResilience = f.Flag(node, "HasSpectralDataResilience", Explain.SpectralResilience);
            }

            if (f.Flag(node, "HasExtension3", Explain.HasExtension3))
            {
                report(Severity.Info, "aac.extension3", "The GASpecificConfig sets extensionFlag3, whose contents the specification leaves to a later version.", node);
                state.StoppedEarly = true;
            }
        }
    }

    // 4.6.20.3, Table 4.199, with ld_sbr_header (Table 4.200) and sbr_header (Table 4.68).
    private static void EldSpecificConfig(BitFields f, Node node, State state, int configuration, Action<Severity, string, string, Node> report)
    {
        bool isShort = f.Read(node, "Frame Length", 1, Explain.FrameLength, v => NodeValue.Integer(v == 0 ? 512 : 480, "samples")) != 0;
        state.FrameLength = isShort ? 480 : 512;
        state.SectionResilience = f.Flag(node, "HasSectionDataResilience", Explain.SectionResilience);
        state.ScalefactorResilience = f.Flag(node, "HasScalefactorDataResilience", Explain.ScalefactorResilience);
        state.SpectralResilience = f.Flag(node, "HasSpectralDataResilience", Explain.SpectralResilience);
        if (f.Flag(node, "HasLowDelaySbr", Explain.HasLowDelaySbr, Topics.Sbr))
        {
            state.LowDelaySbr = true;
            bool dualRate = f.Read(node, "Low Delay SBR Sampling Rate", 1, Explain.LowDelaySbrRate, v => v == 0 ? "downsampled SBR (core rate)" : "dual-rate SBR") != 0;
            state.LowDelaySbrCrc = f.Flag(node, "HasLowDelaySbrCrc", Explain.HasLowDelaySbrCrc);
            state.LowDelaySbrDualRate = dualRate;
            var parsed = new List<SbrHeader>();
            // One sbr_header() per single channel and channel pair element of the configuration (Table 4.200 gives configuration 7 four headers and none for the others in the 2009 edition;
            // 11, 12 and 14 are a later amendment's); the low
            // frequency elements carry none. The counts are the single channel and channel pair elements of the channel configurations
            // (ISO/IEC 14496-3 Table 1.19); no other configuration has a header, 13 included (MediaInfoLib's ld_sbr_header reads none for it either).
            int headers = configuration switch
            {
                1 or 2 => 1,
                3 => 2,
                4 or 5 or 6 => 3,
                7 or 11 or 12 or 14 => 4,
                _ => 0,
            };
            for (int i = 0; i < headers; i++)
            {
                int start = f.Position;
                var header = new Node("SBR Header", 0, 0);
                parsed.Add(SbrHeader(f, header));
                node.Add(f.Span("SBR Header", start, null, Explain.SbrHeader, header, Topics.Sbr));
            }

            state.LowDelaySbrHeaders = parsed;

            state.Sbr = true;
            state.Ps = false;
            state.Signaling = "low delay SBR";
            state.ExtensionSampleRate = dualRate ? state.SampleRate * 2 : state.SampleRate;
        }
        else
        {
            state.Sbr = false;
        }

        Node? ldMpsNode = null;
        while (true)
        {
            int start = f.Position;
            var extension = new Node("Extension", 0, 0);
            long kind = f.Read(extension, "Type", 4, Explain.EldExtensionType, v => $"{v} ({EldExtensionName(v)})");
            if (kind == 0)
            {
                node.Add(f.Span("ELD Extension Terminator", start, null, Explain.EldTerminator));
                break;
            }

            long length = f.Read(extension, "Length", 4, Explain.EldExtensionLength);
            if (length == 15)
            {
                long more = f.Read(extension, "Additional Length", 8, Explain.EldExtensionLength);
                length += more;
                if (more == 255)
                {
                    length += f.Read(extension, "Further Length", 16, Explain.EldExtensionLength);
                }
            }

            int contentStart = f.Position;
            if (length * 8 > f.Remaining)
            {
                f.Skip(length * 8);
            }

            int contentEnd = contentStart + (int)(length * 8);
            if (kind == 2)
            {
                (LdMpsConfig config, Node child) = LdSpatialSpecificConfig(f, contentEnd);
                extension.Add(child);
                if (state.LdMps is null)
                {
                    state.LdMps = config;
                    ldMpsNode = child;
                }
            }
            else if (kind == 3 && f.Position + 4 <= contentEnd)
            {
                DownscaleInfo(f, extension, contentEnd);
            }

            f.Skip(contentEnd - f.Position);
            node.Add(f.Span("ELD Extension", start, $"{EldExtensionName(kind)}, {Counts.Bytes(length)}", Explain.EldExtension, extension, kind == 2 ? Topics.Mps212 : null));
        }

        if (state.LdMps is { } mps && ldMpsNode is not null)
        {
            if (mps.Invalid(configuration) is { } invalid)
            {
                report(Severity.Warning, "aac.ld-mps-config-invalid", $"The LDSpatialSpecificConfig of low-delay MPEG Surround holds {invalid}.", ldMpsNode);
            }
            else if (mps.FrameLengthProblem(state.FrameLength * (state.LowDelaySbr && state.LowDelaySbrDualRate ? 2 : 1), state.LowDelaySbr && !state.LowDelaySbrDualRate, state.LowDelaySbr && state.LowDelaySbrDualRate) is { } problem)
            {
                report(Severity.Warning, "aac.ld-mps-frame-length", $"The LDSpatialSpecificConfig of low-delay MPEG Surround does not fit the stream's filter bank: it gives {problem}.", ldMpsNode);
            }
        }
    }

    private static string EldExtensionName(long kind) => kind switch
    {
        1 => "ELDEXT_SAOC",
        2 => "ELDEXT_LDSAC",
        3 => "ELDEXT_DOWNSCALEINFO",
        _ => "reserved",
    };

    // ELDEXT_DOWNSCALEINFO (Table 4.199): the sampling rate of a downscaled ELD stream (4.6.20.5).
    private static void DownscaleInfo(BitFields f, Node extension, int contentEnd)
    {
        int start = f.Position;
        int index = (int)f.Take(4);
        int? rate = AacTables.SampleRate(index);
        if (index == 15 && f.Position + 24 <= contentEnd)
        {
            rate = (int)f.Take(24);
        }

        extension.Add(f.Span("Downscaled Sampling Rate", start, rate is { } known ? NodeValue.Integer(known, "Hz") : $"{index} (reserved)", Explain.EldDownscaledRate));
    }

    // LDSpatialSpecificConfig (ISO/IEC 23003-2 Table B.1; libxaac ixheaacd_ld_spatial_specific_config, Apache License 2.0), in the bits up to contentEnd. The 2-1-2 tree's fields are read; other trees
    // have more of them, which are not.
    private static (LdMpsConfig Config, Node Node) LdSpatialSpecificConfig(BitFields f, int contentEnd)
    {
        int start = f.Position;
        var node = new Node("LDSpatialSpecificConfig", 0, 0);
        var config = new LdMpsConfig(0, 0, 0, 0, 0, false, 0, 0, 0, 0, IsCut: true);
        bool Fits(int width) => f.Position + width <= contentEnd;

        if (Fits(16))
        {
            int rate = 0;
            long index = f.Read(node, "Sampling Frequency Index", 4, Explain.LdMpsSamplingIndex, v => AacTables.SampleRate((int)v) is { } r ? $"{v} ({Counts.Number(r)} Hz)" : v == 15 ? "15 (explicit)" : $"{v} (reserved)");
            if (index == 15)
            {
                rate = Fits(24) ? (int)f.Read(node, "Sampling Frequency", 24, Explain.LdMpsSamplingFrequency, v => NodeValue.Integer(v, "Hz")) : 0;
            }
            else
            {
                rate = AacTables.SampleRate((int)index) ?? 0;
            }

            if (Fits(12))
            {
                int slots = (int)f.Read(node, "Frame Length", 5, Explain.LdMpsFrameLength, v => NodeValue.Integer(v + 1, "time slots")) + 1;
                int resolution = (int)f.Read(node, "Frequency Resolution", 3, Explain.LdMpsFreqRes, v => v == 0 ? "0 (reserved)" : $"{v} ({LdMpsConfig.ParameterBandsOf((int)v)} parameter bands)");
                int tree = (int)f.Read(node, "Tree Configuration", 4, Explain.LdMpsTreeConfig, v => v == LdMpsConfig.Tree212 ? "7 (2-1-2)" : $"{v}");
                config = new LdMpsConfig(rate, slots, resolution, tree, 0, false, 0, 0, 0, 0, tree == LdMpsConfig.Tree212);
                if (tree == LdMpsConfig.Tree212 && Fits(10))
                {
                    int quant = (int)f.Read(node, "Quantization Mode", 2, Explain.LdMpsQuantMode);
                    bool arbitrary = f.Flag(node, "HasArbitraryDownmix", Explain.LdMpsArbitraryDownmix);
                    int gain = (int)f.Read(node, "Fixed Downmix Gain", 3, Explain.LdMpsFixedGainDmx);
                    int shaping = (int)f.Read(node, "Temporal Shaping Config", 2, Explain.LdMpsTempShapeConfig);
                    int decorrelation = (int)f.Read(node, "Decorrelation Config", 2, Explain.LdMpsDecorrConfig);
                    int envelope = 0;
                    bool complete = true;
                    if (shaping == 2)
                    {
                        complete = Fits(1);
                        envelope = complete ? (int)f.Read(node, "Envelope Quantization Mode", 1, Explain.LdMpsEnvQuantMode) : 0;
                    }

                    config = new LdMpsConfig(rate, slots, resolution, tree, quant, arbitrary, gain, shaping, decorrelation, envelope, IsCut: !complete);
                }
            }
        }

        // The configuration ends on a byte counted from its own start; SpatialExtensionConfig follows (none in the 2-1-2 tree of the Low Delay AAC v2 profile, ISO/IEC 14496-26 7.26.1.2.2),
        // or for the other trees their further fields.
        if (config.TreeConfig == LdMpsConfig.Tree212 && !config.IsCut)
        {
            int padding = (8 - ((f.Position - start) & 7)) & 7;
            if (Fits(padding))
            {
                f.Skip(padding);
            }
        }

        if (contentEnd - f.Position >= 8 || (!config.IsCut && config.TreeConfig != LdMpsConfig.Tree212))
        {
            int rest = f.Position;
            f.Skip(contentEnd - f.Position);
            node.Add(f.Span(config.TreeConfig == LdMpsConfig.Tree212 && !config.IsCut ? "Spatial Extension Config" : "Other Bits", rest, NodeValue.Integer(f.Position - rest, "bits"),
                config.TreeConfig == LdMpsConfig.Tree212 && !config.IsCut ? Explain.LdMpsExtensionConfig : Explain.OtherBits));
        }

        return (config, f.Span("LDSpatialSpecificConfig", start, null, Explain.LdSpatialSpecificConfig, node, Topics.Mps212));
    }

    private static SbrHeader SbrHeader(BitFields f, Node node)
    {
        int ampRes = (int)f.Read(node, "bs_amp_res", 1, Explain.SbrAmpRes);
        int start = (int)f.Read(node, "bs_start_freq", 4, Explain.SbrStartFreq);
        int stop = (int)f.Read(node, "bs_stop_freq", 4, Explain.SbrStopFreq);
        int xover = (int)f.Read(node, "bs_xover_band", 3, Explain.SbrXoverBand);
        f.Read(node, "bs_reserved", 2, Explain.SbrReserved);
        bool extra1 = f.Flag(node, "HasHeaderExtra1", Explain.SbrHeaderExtra1);
        bool extra2 = f.Flag(node, "HasHeaderExtra2", Explain.SbrHeaderExtra2);
        var header = new SbrHeader { AmpRes = ampRes, StartFrequency = start, StopFrequency = stop, XoverBand = xover, HasHeaderExtra1 = extra1, HasHeaderExtra2 = extra2 };
        if (extra1)
        {
            header = header with { FrequencyScale = (int)f.Read(node, "bs_freq_scale", 2, Explain.SbrFreqScale), AlterScale = (int)f.Read(node, "bs_alter_scale", 1, Explain.SbrAlterScale), NoiseBands = (int)f.Read(node, "bs_noise_bands", 2, Explain.SbrNoiseBands) };
        }

        if (extra2)
        {
            header = header with
            {
                LimiterBands = (int)f.Read(node, "bs_limiter_bands", 2, Explain.SbrLimiterBands),
                LimiterGains = (int)f.Read(node, "bs_limiter_gains", 2, Explain.SbrLimiterGains),
                InterpolatedFrequency = (int)f.Read(node, "bs_interpol_freq", 1, Explain.SbrInterpolFreq),
                SmoothingMode = (int)f.Read(node, "bs_smoothing_mode", 1, Explain.SbrSmoothingMode),
            };
        }

        return header;
    }

    // ISO/IEC 23003-3 5.2, Tables 7 to 16 and 22: the output rate, the frame lengths and SBR ratio
    // (Table 75, coreSbrFrameLengthIndex), the channel configuration and the elements' types and
    // core settings. A channel pair element with an MPEG Surround 2-1-2 configuration and anything
    // after it is shown as unread.
    // A UsacConfig (ISO/IEC 23003-3 5.2) on its own, as the audio pre-roll extension carries one: what it states, or null where it is cut short or breaks the syntax.
    internal static UsacLayout? ParseUsacConfig(MappedBytes data, Action<Severity, string, string, Node> report)
    {
        var fields = new BitFields(data);
        var state = new State();
        try
        {
            UsacConfig(fields, new Node("Scratch", 0, 0), state, report);
        }
        catch (EndOfStreamException)
        {
            return null;
        }

        return state.UsacLayout;
    }

    private static void UsacConfig(BitFields f, Node node, State state, Action<Severity, string, string, Node> report)
    {
        int usacStart = f.Position;
        var usac = new Node("UsacConfig", 0, 0);
        // The DRC findings point into nodes that join the tree only when the whole configuration is read; a configuration that is cut short reports its truncation instead.
        var deferred = new List<(Severity, string, string, Node)>();
        void defer(Severity severity, string code, string message, Node at) => deferred.Add((severity, code, message, at));
        try
        {
            int start = f.Position;
            int index = (int)f.Take(5);
            int rate;
            Node rateNode;
            if (index == 31)
            {
                rate = (int)f.Take(24);
                rateNode = usac.Add(f.Span("Sample Rate", start, NodeValue.Integer(rate, "Hz"), Explain.UsacSampleRate));
            }
            else
            {
                rate = AacTables.UsacSampleRate(index) ?? 0;
                rateNode = usac.Add(f.Span("Sample Rate", start, rate > 0 ? NodeValue.Integer(rate, "Hz") : $"{index} (reserved)", Explain.UsacSampleRate));
            }

            state.UsacSampleRate = rate;
            long frameIndex = f.Read(usac, "Core SBR Frame Length Index", 3, Explain.CoreSbrFrameLengthIndex, topic: Topics.Sbr, describe: v => v switch
            {
                0 => "0 (768 samples, no SBR)",
                1 => "1 (1,024 samples, no SBR)",
                2 => "2 (768 core samples, 8:3 SBR, 2,048 output samples)",
                3 => "3 (1,024 core samples, 2:1 SBR, 2,048 output samples)",
                4 => "4 (1,024 core samples, 4:1 SBR, 4,096 output samples)",
                _ => $"{v} (reserved)",
            });
            (int core, int output, int sbrRatio) = frameIndex switch
            {
                0 => (768, 768, 0),
                1 => (1024, 1024, 0),
                2 => (768, 2048, 2),
                3 => (1024, 2048, 3),
                4 => (1024, 4096, 1),
                _ => (1024, 1024, 0),
            };
            state.FrameLength = core;
            state.UsacOutputFrameLength = output;
            state.UsacSbrRatio = sbrRatio;
            state.Sbr = sbrRatio > 0;
            if (frameIndex > 4)
            {
                report(Severity.Warning, "aac.usac-reserved-frame-length", $"The coreSbrFrameLengthIndex {frameIndex} is reserved.", node);
            }

            int channelIndex = (int)f.Read(usac, "Channel Configuration", 5, Explain.UsacChannelConfiguration, v => $"{v} ({AacTables.ChannelLayout((int)v)})", Topics.ChannelLayouts);
            state.Layout = AacTables.UsacLayout(channelIndex);
            state.Channels = state.Layout?.Count;
            if (channelIndex == 0)
            {
                int channelStart = f.Position;
                var channels = new Node("UsacChannelConfig", 0, 0);
                long count = f.Escaped(channels, "Output Channels", Explain.OutputChannels, 5, 8, 16);
                var positions = new List<int>();
                for (long i = 0; i < count; i++)
                {
                    positions.Add((int)f.Read(channels, "Output Channel Position", 5, Explain.OutputChannelPosition));
                }

                state.Channels = (int)count;
                state.Layout = AacTables.UsacPositions(positions);
                usac.Add(f.Span("UsacChannelConfig", channelStart, NodeValue.Integer(count, "channels"), Explain.UsacChannelConfig, channels));
            }

            int decoderStart = f.Position;
            var decoder = new Node("UsacDecoderConfig", 0, 0);
            long elements = f.Escaped(decoder, "Elements", Explain.UsacElements, 4, 8, 16, add: 1);
            var layouts = new List<UsacElementLayout>();
            for (long i = 0; i < elements; i++)
            {
                int elementStart = f.Position;
                var element = new Node("Element", 0, 0);
                long kind = f.Read(element, "Element Type", 2, Explain.UsacElementType, v => v switch { 0 => "SCE", 1 => "CPE", 2 => "LFE", _ => "EXT" });
                string name = kind switch { 0 => "SCE", 1 => "CPE", 2 => "LFE", _ => "EXT" };
                var layout = new UsacElementLayout { Kind = name };
                if (kind is 0 or 1)
                {
                    layout = layout with
                    {
                        TimeWarpedMdct = f.Flag(element, "HasTimeWarpedMdct", Explain.TimeWarpedMdct),
                        NoiseFilling = f.Flag(element, "HasNoiseFilling", Explain.NoiseFilling),
                    };
                    if (sbrRatio > 0)
                    {
                        layout = layout with
                        {
                            HarmonicSbr = f.Flag(element, "HasHarmonicSbr", Explain.HarmonicSbr, Topics.Sbr),
                            InterTes = f.Flag(element, "HasInterTes", Explain.InterTes, Topics.Sbr),
                            Pvc = f.Flag(element, "HasPvc", Explain.Pvc, Topics.Pvc),
                            StartFrequency = f.Read(element, "Default Start Frequency", 4, Explain.DefaultStartFreq, topic: Topics.Sbr),
                            StopFrequency = f.Read(element, "Default Stop Frequency", 4, Explain.DefaultStopFreq, topic: Topics.Sbr),
                        };
                        bool extra1 = f.Flag(element, "HasDefaultHeaderExtra1", Explain.DefaultHeaderExtra1);
                        bool extra2 = f.Flag(element, "HasDefaultHeaderExtra2", Explain.DefaultHeaderExtra2);
                        var header = new SbrHeader { StartFrequency = (int)(layout.StartFrequency ?? 0), StopFrequency = (int)(layout.StopFrequency ?? 0), HasHeaderExtra1 = extra1, HasHeaderExtra2 = extra2 };
                        if (extra1)
                        {
                            header = header with
                            {
                                FrequencyScale = (int)f.Read(element, "Default Frequency Scale", 2, Explain.DefaultFreqScale),
                                AlterScale = (int)f.Read(element, "Default Alter Scale", 1, Explain.DefaultAlterScale),
                                NoiseBands = (int)f.Read(element, "Default Noise Bands", 2, Explain.DefaultNoiseBands),
                            };
                        }

                        if (extra2)
                        {
                            header = header with
                            {
                                LimiterBands = (int)f.Read(element, "Default Limiter Bands", 2, Explain.DefaultLimiterBands),
                                LimiterGains = (int)f.Read(element, "Default Limiter Gains", 2, Explain.DefaultLimiterGains),
                                InterpolatedFrequency = (int)f.Read(element, "Default Interpolated Frequency", 1, Explain.DefaultInterpolFreq),
                                SmoothingMode = (int)f.Read(element, "Default Smoothing Mode", 1, Explain.DefaultSmoothingMode),
                            };
                        }

                        layout = layout with { DefaultHeaderExtra2 = extra2, DefaultHeader = header };

                        if (kind == 1)
                        {
                            long stereo = f.Read(element, "Stereo Config Index", 2, Explain.StereoConfigIndex);
                            layout = layout with { StereoConfigIndex = stereo };
                            if (stereo > 0)
                            {
                                layout = layout with { Mps = Mps212Config(f, element, stereo) };
                            }
                        }
                    }
                }
                else if (kind == 3)
                {
                    long extensionType = f.Escaped(element, "Extension Element Type", Explain.ExtElementType, 4, 8, 16);
                    element.Children[^1].Value = $"{extensionType} ({BlockReader.UsacExtensionName(extensionType)})";
                    long length = f.Escaped(element, "Configuration Length", Explain.ExtConfigLength, 4, 8, 16);
                    bool hasDefaultLength = f.Flag(element, "HasDefaultLength", Explain.HasDefaultLength);
                    long defaultLength = 0;
                    MpegDrcConfig? drc = null;
                    int fdkDrc = 0;
                    if (hasDefaultLength)
                    {
                        defaultLength = f.Escaped(element, "Default Length", Explain.DefaultLength, 8, 16, 0, add: 1);
                    }

                    bool fragmented = f.Flag(element, "HasPayloadFragmentation", Explain.PayloadFragmentation);
                    // UsacExtElementConfig() (ISO/IEC 23003-3 5.2) reads no configuration for a fill or
                    // audio pre-roll element, whatever usacExtElementConfigLength says, as libxaac
                    // decodes it.
                    if (extensionType is 0 or 3)
                    {
                        if (length > 0)
                        {
                            report(Severity.Warning, "aac.usac-extension-config-length",
                                $"An extension element of type {extensionType} declares {Counts.Number(length)} configuration bytes, but ISO/IEC 23003-3 reads no configuration for this type; the next fields are read where the element ends, as ffmpeg and libxaac read them, while fdk-aac skips the bytes.", node);
                        }
                    }
                    else if (extensionType == 4 && length > 0)
                    {
                        // The UsacExtElementConfig of ID_EXT_ELE_UNI_DRC is a uniDrcConfig() (ISO/IEC 23003-4:2025 Annex C.5.1, Table C.3).
                        int configStart = f.Position;
                        if (length * 8 <= f.Remaining)
                        {
                            fdkDrc = FdkEncoder.DrcChannels(f.Copy(configStart, configStart + (int)(length * 8)).AsSpan(4));
                        }

                        drc = MpegDrcReader.ReadConfig(f, (int)Math.Min(configStart + (length * 8), f.Length), element, defer);
                        f.Skip(configStart + (length * 8) - f.Position);
                    }
                    else
                    {
                        f.Skip(length * 8);
                    }

                    layout = layout with { ExtensionType = extensionType, ConfigLength = length, HasDefaultLength = hasDefaultLength, DefaultLength = defaultLength, Fragmented = fragmented, Drc = drc, FdkDrcChannels = fdkDrc };
                }

                layouts.Add(layout);
                decoder.Add(f.Span("Element", elementStart, name, Explain.UsacElement, element));
            }

            usac.Add(f.Span("UsacDecoderConfig", decoderStart, NodeValue.Integer(elements, "elements"), Explain.UsacDecoderConfig, decoder));
            var extensionLayouts = new List<UsacExtensionLayout>();
            long? streamId = null;
            int streamIds = 0;
            int? streamIdEnd = null;
            int streamIdBit = -1;
            if (f.Flag(usac, "HasConfigExtension", Explain.HasConfigExtension))
            {
                int extensionStart = f.Position;
                var extensions = new Node("UsacConfigExtension", 0, 0);
                long count = f.Escaped(extensions, "Extensions", Explain.ConfigExtensionCount, 2, 4, 8, add: 1);
                for (long i = 0; i < count; i++)
                {
                    long extensionType = f.Escaped(extensions, "Extension Type", Explain.ConfigExtensionType, 4, 8, 16);
                    extensions.Children[^1].Value = $"{extensionType} ({extensionType switch { 0 => "fill", 2 => "loudness info", 7 => "stream ID", _ => "reserved" }})";
                    long length = f.Escaped(extensions, "Extension Length", Explain.ConfigExtensionLength, 4, 8, 16);
                    LoudnessInfoSet? loudness = null;
                    int bodyStart = f.Position;
                    Node lengthNode = extensions.Children[^1];
                    if (extensionType == 7 && length >= 2)
                    {
                        // streamId() of ID_CONFIG_EXT_STREAM_ID (ISO/IEC 23003-3 5.2): streamIdentifier.
                        int identifierAt = f.Position;
                        long identifier = f.Read(extensions, "Stream ID", 16, Explain.StreamId);
                        if (streamId is null)
                        {
                            (streamId, streamIdBit) = (identifier, identifierAt - usacStart);
                        }
                    }

                    if (extensionType == 2 && length > 0)
                    {
                        // The loudnessInfoSet() of ID_CONFIG_EXT_LOUDNESS_INFO (ISO/IEC 23003-4:2025 Tables 58 and 59, carried as in Annex C.5.1, Table C.4).
                        loudness = MpegDrcReader.ReadLoudness(f, (int)Math.Min(bodyStart + (length * 8), f.Length), extensions, defer);
                    }

                    f.Skip(bodyStart + (length * 8) - f.Position);
                    if (extensionType == 7)
                    {
                        streamIdEnd ??= f.Position;

                        if (length < 2)
                        {
                            extensions.Add(f.Span("Stream ID", bodyStart, "too short to hold an identifier", Explain.StreamId, null));
                        }

                        // ISO/IEC 23003-3 6.1.15.2: usacConfigExtLength of a stream ID extension shall be 2, and a stream shall not have more than one.
                        if (length != 2)
                        {
                            defer(Severity.Warning, "aac.usac-stream-id-length",
                                $"A stream ID extension declares a length of {Counts.Number(length)} {(length == 1 ? "byte" : "bytes")}, where ISO/IEC 23003-3 6.1.15.2 sets 2; {(length < 2 ? "it holds no identifier" : "the identifier is read from the first 2")}.", lengthNode);
                        }

                        if (++streamIds == 2)
                        {
                            defer(Severity.Warning, "aac.usac-stream-id-repeated",
                                "The configuration holds more than one stream ID extension, where ISO/IEC 23003-3 6.1.15.2 allows one; the statistic shows the first identifier.", lengthNode);
                        }
                    }

                    extensionLayouts.Add(new UsacExtensionLayout(extensionType, length, loudness?.IsSingleMeasurement ?? false) { Loudness = loudness });
                }

                usac.Add(f.Span("UsacConfigExtension", extensionStart, NodeValue.Integer(count, "extensions"), Explain.UsacConfigExtension, extensions));
            }

            Node config = node.Add(f.Span("UsacConfig", usacStart, $"{Counts.Number(rate)} Hz, {Counts.Of(output, "sample", "samples")} per frame", Explain.UsacConfig, usac, Topics.Usac));
            foreach ((Severity severity, string code, string message, Node at) in deferred)
            {
                report(severity, code, message, at);
            }

            if (layouts.Any(l => l.Drc is not null) && extensionLayouts.All(e => e.Loudness is null))
            {
                report(Severity.Info, "aac.drc-without-loudness", "The configuration holds a uniDrcConfig but no loudnessInfoSet in its configuration extensions, which ISO/IEC 23003-4:2025 6.11.1 expects with it.", config);
            }

            state.UsacLayout = new UsacLayout(config, (int)frameIndex, layouts, extensionLayouts)
            {
                SampleRate = rate,
                StreamId = streamId,
                StreamIdBit = streamIdBit,
                ComparedBits = f.Copy(usacStart, streamIdEnd ?? f.Position),
                AllBits = f.Copy(usacStart, f.Position),
            };
            if (index == 31)
            {
                ReportImplausibleRate(rate, rateNode, report);
            }
            else if (rate <= 0)
            {
                report(Severity.Warning, "aac.reserved-sample-rate", $"The usacSamplingFrequencyIndex {index} is reserved.", rateNode);
            }
        }
        catch (EndOfStreamException)
        {
            if (f.Position > usacStart)
            {
                node.Add(f.Span("UsacConfig", usacStart, "cut short", Explain.UsacConfig, usac, Topics.Usac));
            }

            throw;
        }
    }

    // Mps212Config() (ISO/IEC 23003-3 5.2), the MPEG Surround 2-1-2 settings of a channel pair
    // element whose stereoConfigIndex is 1 to 3, read as libxaac's ixheaacd_mps212_config does (decoder/ixheaacd_init_config.c).
    private static UsacMpsConfig Mps212Config(BitFields f, Node element, long stereoConfigIndex)
    {
        int start = f.Position;
        var mps = new Node("Mps212Config", 0, 0);
        long resolution = f.Read(mps, "Frequency Resolution", 3, Explain.MpsFreqRes, v => v switch
        {
            0 => "0 (reserved)",
            _ => $"{v} ({new[] { 0, 28, 20, 14, 10, 7, 5, 4 }[v]} parameter bands)",
        });
        long fixedGain = f.Read(mps, "Fixed Downmix Gain", 3, Explain.MpsFixedGainDmx);
        long shaping = f.Read(mps, "Temporal Shaping Config", 2, Explain.MpsTempShapeConfig);
        long decorrelation = f.Read(mps, "Decorrelation Config", 2, Explain.MpsDecorrConfig);
        bool highRate = f.Flag(mps, "HasHighRateMode", Explain.MpsHighRateMode);
        bool phase = f.Flag(mps, "HasPhaseCoding", Explain.MpsPhaseCoding);
        int? ottBands = null;
        if (f.Flag(mps, "HasOttBandsPhase", Explain.MpsOttBandsPhasePresent))
        {
            ottBands = (int)f.Read(mps, "OTT Bands Phase", 5, Explain.MpsOttBandsPhase);
        }

        int residual = 0;
        bool pseudoLr = false;
        if (stereoConfigIndex > 1)
        {
            residual = (int)f.Read(mps, "Residual Bands", 5, Explain.MpsResidualBands);
            pseudoLr = f.Flag(mps, "HasPseudoLr", Explain.MpsPseudoLr);
        }

        int envelopeQuantization = 0;
        if (shaping == 2)
        {
            envelopeQuantization = (int)f.Read(mps, "Envelope Quantization Mode", 1, Explain.MpsEnvQuantMode);
        }

        element.Add(f.Span("Mps212Config", start, null, Explain.Mps212Config, mps));
        return new UsacMpsConfig((int)resolution, highRate, phase, ottBands, residual, (int)shaping, (int)fixedGain, (int)decorrelation, envelopeQuantization, pseudoLr);
    }

    private sealed class State
    {
        public int? ObjectType { get; set; }

        public int? SampleRate { get; set; }

        public int? ChannelConfiguration { get; set; }

        public int? Channels { get; set; }

        public IReadOnlyList<Speaker>? Layout { get; set; }

        public int[]? Elements { get; set; }

        public bool? Sbr { get; set; }

        public bool? Ps { get; set; }

        public string? Signaling { get; set; }

        public int? ExtensionSampleRate { get; set; }

        public bool SbrRefused { get; set; }

        public int FrameLength { get; set; } = 1024;

        public int EpConfig { get; set; }

        public bool SectionResilience { get; set; }

        public bool ScalefactorResilience { get; set; }

        public bool SpectralResilience { get; set; }

        // ELDSpecificConfig's low delay SBR: the header of each single channel and channel pair element (Table 4.200), whether low_delay_sbr_data carries a CRC, and whether SBR is dual rate.
        public IReadOnlyList<SbrHeader> LowDelaySbrHeaders { get; set; } = [];

        public bool LowDelaySbr { get; set; }

        public bool LowDelaySbrCrc { get; set; }

        public bool LowDelaySbrDualRate { get; set; }

        // ELDEXT_LDSAC: low-delay MPEG Surround's configuration, the first where the list names it twice.
        public LdMpsConfig? LdMps { get; set; }

        public int? UsacSampleRate { get; set; }

        public int? UsacOutputFrameLength { get; set; }

        public int? UsacSbrRatio { get; set; }

        public UsacLayout? UsacLayout { get; set; }

        public bool IsCut { get; set; }

        // Whether reading stopped at a structure that is not analyzed, so the bits after it are not
        // reported as unread.
        public bool StoppedEarly { get; set; }

        public bool IsUsacRead { get; set; }

        public bool HasStatedLength { get; init; }
    }
}
