using System.Text;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// iif_specific_config (ISO/IEC 14496-3:2019/Amd 1:2026 4.6.21.10, Tables 4.260 to 4.276, and 4.4.2.10, Table 4.96 for its config updates), the AudioSpecificConfig case of the object type
// AAC IIF. Each field becomes a node; the decoding process and the access units (iif_access_unit) are not read.
internal sealed class IifSpecificConfig
{
    // Table 4.277: the base frame length in samples of frame_length_idx 0 to 10 and 16 to 23; null where the value is reserved.
    private static readonly string?[] FrameLengths =
    [
        "120", "240", "480", "960", "128", "256", "512", "1024", "192", "384", "768", null, null, null, null, null,
        "200", "200.2", "250", "250.25", "400", "400.4", "500", "500.5", null, null, null, null, null, null, null, null,
    ];

    // Table 4.278.
    private static readonly int[] ConsideredChannels = [0, 1, 2, 4, 6, 8, 12, 16, 24, 32, 48, 96, 192, 384, 768, 3072];

    // Table 4.276: the channel masks of the channel modes 0 to 31 (ISO/IEC 23091-3 Table 3), 0 where the mode has none.
    private static readonly UInt128[] ModeMasks =
    [
        0, 0x4, 0x3, 0x7, 0x407, 0x37, 0x3F, 0xFF, 0, 0x403, 0x33, 0x43F, 0x33F, 0x3FFE67CF, 0x6003F, 0x446603F,
        0xC006003F, 0xC20E003F, 0x600C20E003F, 0x36630F, 0x60C006630F, 0x180000000000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    private static readonly int[] MaskBits = [15, 32, 43, 128];

    // Table 4.284.
    private static readonly string[] UpmixGains = ["0 dB", "-1.5 dB", "-3 dB", "-4.5 dB", "-6 dB", "-9 dB", "-12 dB", "reserved"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Amd 1:2026 Table 1.17: the levels allow 32 block streams; more than this is damage.
    private const int MaxBlocks = 256;

    private readonly BitFields _f;
    private readonly Action<Severity, string, string, Node> _report;
    private readonly List<string> _reserved = [];
    private readonly List<Block> _blocks = [];
    private readonly List<Presentation> _presentations = [];
    private int _busWidth;
    private int _presentationSignals;
    private int _devices;
    private ulong[] _addressMasks = [];
    private int[,] _defaultRoles = new int[0, 0];
    private bool _tagsEnabled;

    private IifSpecificConfig(BitFields f, Action<Severity, string, string, Node> report)
    {
        _f = f;
        _report = report;
    }

    private sealed class Block
    {
        public int Signals;
        public bool Lossless;
        public bool TagsPresent;
        public List<int> TagIds = [];
    }

    private sealed class Presentation
    {
        public int Type;
        public int Subsets;
    }

    private int RoutedSignals => _busWidth - _presentationSignals;

    // The frame length in samples of frame_length_idx, 0 where it is no whole number or reserved.
    public static int Read(BitFields f, Node node, int samplingFrequencyIndex, Action<Severity, string, string, Node> report, out bool isStopped)
    {
        var config = new IifSpecificConfig(f, report);
        int length = 0;
        isStopped = false;
        try
        {
            config.Group(node, "IIF Specific Config", Explain.IifConfig, group => length = config.Config(group, samplingFrequencyIndex == 4 ? 44100 : 48000));
        }
        catch (InvalidDataException)
        {
            isStopped = true;
            report(Severity.Warning, "aac.iif-too-many-block-streams",
                $"The iif_specific_config has more than {MaxBlocks} block streams, more than any level allows (ISO/IEC 14496-3, Table 1.17 as amended by Amd 1), so it is not read further.", node);
        }

        if (config._reserved.Count > 0)
        {
            report(Severity.Warning, "aac.iif-reserved-value", $"The iif_specific_config has values the specification reserves or does not allow: {string.Join(", ", config._reserved.Distinct())}.", node);
        }

        return length;
    }

    private void Group(Node parent, string name, string description, Action<Node> read)
    {
        var group = new Node(name, 0, 0);
        int start = _f.Position;
        try
        {
            read(group);
        }
        finally
        {
            // A part the configuration has none of reads no bits and gets no node.
            if (_f.Position > start)
            {
                parent.Add(_f.Span(name, start, null, description, group, Topics.Iif));
            }
        }
    }

    private long Field(Node node, string name, int width, string description, Func<long, NodeValue?>? describe = null) => _f.Read(node, name, width, description, describe);

    private bool Flag(Node node, string name, string description) => _f.Flag(node, name, description);

    private int Config(Node node, int baseRate)
    {
        int length = 0;
        Group(node, "Frame Properties", Explain.IifFrameProperties, group => length = FrameProperties(group, baseRate));
        Group(node, "Audio Bus Source", Explain.IifBusSource, group => BusSource(group, baseRate));
        Group(node, "Audio Presentations", Explain.IifPresentations, Presentations);
        Group(node, "Block Properties", Explain.IifBlockProperties, BlockProperties);
        Group(node, "Device Routing", Explain.IifDeviceRouting, DeviceRouting);
        Field(node, "Maximum Interleaving Depth", 3, Explain.IifInterleaving);
        int updates = (int)Field(node, "Config Update Count", 3, Explain.IifUpdateCount);
        for (int u = 0; u < updates; u++)
        {
            Group(node, "Config Update", Explain.IifConfigUpdate, group =>
            {
                int index = (int)Field(group, "Update Index", 3, Explain.IifUpdateIndex, v => NodeValue.Integer(v + 1)) + 1;
                ConfigUpdate(group, index);
            });
        }

        Group(node, "Block Stream Tags", Explain.IifTags, StreamTags);
        Group(node, "Block Stream Zones", Explain.IifZones, StreamZones);
        return length;
    }

    private int FrameProperties(Node node, int baseRate)
    {
        int index = (int)Field(node, "Frame Length", 5, Explain.IifFrameLength, v => FrameLengths[v] is not { } samples ? NodeValue.Text($"{v} (reserved)")
            : int.TryParse(samples, out int whole) ? NodeValue.Integer(whole, "samples") : NodeValue.Text($"{samples} samples"));
        if (FrameLengths[index] is null)
        {
            _reserved.Add("frame_length_idx");
        }

        Field(node, "Considered Channels Code", 4, Explain.IifNccCode, v => NodeValue.Text(v == 0 ? "0 (undetermined)" : $"{v} ({ConsideredChannels[v]} channels)"));
        if (!Flag(node, "HasWindowSwitching", Explain.IifWindowSwitching)
            && Field(node, "Window Shape", 2, Explain.IifWindowShape, v => NodeValue.Text(v switch { 0 => "0 (sine)", 1 => "1 (low overlap)", 2 => "2 (asymmetric)", _ => "3 (reserved)" })) == 3)
        {
            _reserved.Add("iif_window_shape");
        }

        if (Field(node, "Output Sample Rate", 2, Explain.IifOutputMultiplier, v => v == 3 ? NodeValue.Text("3 (reserved)") : NodeValue.Integer(baseRate << (int)v, "Hz")) == 3)
        {
            _reserved.Add("out_sampling_rate_multiplier_exponent");
        }

        return int.TryParse(FrameLengths[index], out int length) ? length : 0;
    }

    private void BusSource(Node node, int baseRate)
    {
        _busWidth = (int)Field(node, "Audio Bus Width", 8, Explain.IifBusWidth, v => NodeValue.Integer(v + 1, "signals")) + 1;
        var entries = new HashSet<(int Type, int Tag)>();
        int offset = 0;
        bool metadataBlock = false;
        bool lossless = false;
        while (offset < _busWidth || metadataBlock)
        {
            if (_blocks.Count >= MaxBlocks)
            {
                throw new InvalidDataException("too many block streams");
            }

            var block = new Block();
            _blocks.Add(block);
            bool extra = metadataBlock;
            metadataBlock = false;
            Group(node, "Block", Explain.IifBlock, group =>
            {
                if (!extra)
                {
                    block.Signals = (int)Field(group, "Audio Signals", 5, Explain.IifBlockSignals);
                    if (block.Signals > 0)
                    {
                        if (Field(group, "Sample Rate", 2, Explain.IifBlockMultiplier, v => v == 3 ? NodeValue.Text("3 (reserved)") : NodeValue.Integer(baseRate << (int)v, "Hz")) == 3)
                        {
                            _reserved.Add("block_sampling_rate_multiplier_exponent");
                        }

                        block.Lossless = Flag(group, "IsPriority0Lossless", Explain.IifLossless0);
                        lossless |= block.Lossless;
                        if (block.Lossless)
                        {
                            Flag(group, "IsPriority1Lossless", Explain.IifLossless1);
                        }
                    }
                }

                int configs = (int)Field(group, "Metadata Config Count", 4, Explain.IifMetadataCount);
                for (int m = 0; m < configs; m++)
                {
                    Group(group, "Metadata Config", Explain.IifMetadata, metadata => MetadataConfig(metadata, entries));
                }

                Flag(group, "HasExplicitMetadataSignaling", Explain.IifExplicitMetadata);
                offset += block.Signals;
                if (offset == _busWidth)
                {
                    metadataBlock = Flag(group, "HasMetadataBlock", Explain.IifMetadataBlock);
                }
            });
        }

        if (lossless)
        {
            Field(node, "PCM Word Length", 1, Explain.IifWordLength, v => NodeValue.Integer(v == 0 ? 16 : 24, "bits"));
        }
    }

    private void MetadataConfig(Node node, HashSet<(int Type, int Tag)> entries)
    {
        int type = (int)Field(node, "Metadata Type", 8, Explain.IifMetadataType, v => NodeValue.Text(v switch { 0 => "0 (METADATA_TYPE_AUTH)", < 128 => $"{v} (reserved)", _ => $"{v} (outside ISO scope)" }));
        int tag = Flag(node, "HasInstanceTag", Explain.IifInstanceTag) ? (int)Field(node, "Instance Tag", 4, Explain.IifInstanceTag, v => NodeValue.Integer(v + 1)) + 1 : 0;
        if (type is > 0 and < 128)
        {
            _reserved.Add("metadata_type");
        }

        // The settings of one type and instance tag are sent once (find_md_settings).
        if (!entries.Add((type, tag)))
        {
            return;
        }

        if (Flag(node, "HasFraming", Explain.IifFraming))
        {
            Field(node, "Maximum Chunks", 2, Explain.IifMaxChunks, v => NodeValue.Integer(2 << (int)v, "chunks"));
            Field(node, "Maximum Spreading", 2, Explain.IifMaxSpreading, v => NodeValue.Integer(v == 3 ? 256 : 16 << (int)v, "chunks"));
            Flag(node, "IsSynchronizedToVideo", Explain.IifVideoSync);
            if (Field(node, "Frame Rate Code", 4, Explain.IifFrameRate, v => NodeValue.Text($"{v} ({FrameRate((int)v)})")) == 15)
            {
                Field(node, "Frame Rate Numerator", 32, Explain.IifFrameRateNumerator, v => NodeValue.Integer(v + 1));
                Field(node, "Frame Rate Denominator", 32, Explain.IifFrameRateDenominator, v => NodeValue.Integer(v + 1));
            }
        }
        else
        {
            Flag(node, "IsByteAligned", Explain.IifByteAligned);
        }

        if (Flag(node, "HasExpiration", Explain.IifExpiration))
        {
            Field(node, "Expiration Period Code", 4, Explain.IifExpirationPeriod);
        }
    }

    // Table 4.280.
    private static string FrameRate(int code) => code switch
    {
        0 => "undefined",
        1 => "23.98",
        2 => "24",
        3 => "25",
        4 => "29.97 drop-frame",
        5 => "29.97 non-drop-frame",
        6 => "30",
        7 => "50",
        8 => "59.94 drop-frame",
        9 => "59.94 non-drop-frame",
        10 => "60",
        11 => "100",
        12 => "119.88 drop-frame",
        13 => "119.88 non-drop-frame",
        14 => "120",
        _ => "given by numerator and denominator",
    };

    // Table 4.265.
    private void Presentations(Node node)
    {
        for (int p = 0; p < 256; p++)
        {
            long type = Field(node, "Presentation Type", 2, Explain.IifPresentationType, v => NodeValue.Text(v switch { 0 => "0 (none)", 1 => "1 (channels)", 2 => "2 (higher order Ambisonics)", _ => "3 (objects)" }));
            if (type == 0)
            {
                break;
            }

            var presentation = new Presentation { Type = (int)type };
            _presentations.Add(presentation);
            Group(node, "Presentation", Explain.IifPresentation, group =>
            {
                if (presentation.Type == 1)
                {
                    ChannelPresentation(group, presentation);
                }
                else if (presentation.Type == 2)
                {
                    int order = (int)Field(group, "Ambisonic Order", 3, Explain.IifHoaOrder, v => NodeValue.Integer(v + 1));
                    // num_hoa_signals as Table 4.265 writes it: 1 << (hoa_order_minus1 + 2).
                    _presentationSignals += 1 << (order + 2);
                }
                else
                {
                    Field(group, "Object Metadata Type", 8, Explain.IifObjectMetadata);
                    if (Flag(group, "HasObjectInstanceTag", Explain.IifInstanceTag))
                    {
                        Field(group, "Object Instance Tag", 4, Explain.IifInstanceTag, v => NodeValue.Integer(v + 1));
                    }

                    _presentationSignals += (int)Field(group, "Audio Objects", 8, Explain.IifObjects, v => NodeValue.Integer(v + 1)) + 1;
                }
            });
        }
    }

    private UInt128 ChannelMask(Node node, string modeName, string maskName)
    {
        int mode = (int)Field(node, modeName, 5, Explain.IifChannelMode);
        if (mode != 0)
        {
            if (ModeMasks[mode] == 0)
            {
                _reserved.Add("channel mode");
            }

            return ModeMasks[mode];
        }

        int width = MaskBits[(int)Field(node, "Channel Mask Width", 2, Explain.IifMaskWidth, v => NodeValue.Integer(MaskBits[v], "bits"))];
        int start = _f.Position;
        UInt128 mask = 0;
        for (int left = width; left > 0; left -= Math.Min(left, 32))
        {
            int take = Math.Min(left, 32);
            mask = (mask << take) | (ulong)_f.Take(take);
        }

        node.Add(_f.Span(maskName, start, NodeValue.Text($"0x{mask:X}"), Explain.IifChannelMask));
        return mask;
    }

    private void ChannelPresentation(Node node, Presentation presentation)
    {
        UInt128 superset = ChannelMask(node, "Channel Mode", "Channel Mask");
        _presentationSignals += (int)UInt128.PopCount(superset);
        presentation.Subsets = (int)Field(node, "Channel Subsets", 3, Explain.IifSubsets);
        for (int i = 0; i < presentation.Subsets; i++)
        {
            Group(node, "Channel Subset", Explain.IifSubset, group =>
            {
                UInt128 outside = ChannelMask(group, "Subset Channel Mode", "Subset Channel Mask") & ~superset;
                if (outside != 0)
                {
                    Group(group, "Subset Mix", Explain.IifSubsetMix, mix => SubsetMix(mix, outside));
                }
            });
        }
    }

    // Table 4.273: what each channel of a subset that the superset lacks is mixed or mapped to.
    private void SubsetMix(Node node, UInt128 outside)
    {
        while (outside != 0)
        {
            if ((outside & 1) != 0)
            {
                int coefficients = (Flag(node, "IsMix", Explain.IifMapOrMix) ? 1 : 0) + 1;
                bool pair = Flag(node, "IsChannelPair", Explain.IifChannelPair);
                for (int m = 0; m < coefficients; m++)
                {
                    Field(node, "Upmix Target Channel", 7, Explain.IifUpmixTarget);
                    if (Field(node, "Upmix Gain", 3, Explain.IifUpmixGain, v => NodeValue.Text($"{v} ({UpmixGains[v]})")) == 7)
                    {
                        _reserved.Add("upmix_gain");
                    }
                }

                if (pair)
                {
                    outside >>= 1;
                }
            }

            outside >>= 1;
        }
    }

    // Table 4.266.
    private void BlockProperties(Node node)
    {
        _addressMasks = new ulong[_blocks.Count];
        if (RoutedSignals <= 0)
        {
            return;
        }

        _devices = (int)Field(node, "Target Devices", 4, Explain.IifDevices);
        if (_devices == 0)
        {
            return;
        }

        bool addressing = Flag(node, "HasDeviceAddressing", Explain.IifAddressing);
        ulong all = (1UL << _devices) - 1;
        for (int i = 0; i < _blocks.Count; i++)
        {
            _addressMasks[i] = all;
            if (addressing && !Flag(node, "IsAddressedToAllDevices", Explain.IifAllDevices))
            {
                _addressMasks[i] = (ulong)Field(node, "Device Address Mask", _devices, Explain.IifAddressMask, v => NodeValue.Hex(v, 4));
            }
        }
    }

    // Tables 4.267 and 4.268.
    private void DeviceRouting(Node node)
    {
        int signals = Math.Max(0, RoutedSignals);
        _defaultRoles = new int[_devices, signals];
        var blockOfSignal = new List<int>();
        for (int i = 0; i < _blocks.Count; i++)
        {
            for (int s = 0; s < _blocks[i].Signals; s++)
            {
                blockOfSignal.Add(i);
            }
        }

        for (int d = 0; d < _devices; d++)
        {
            for (int s = 0; s < signals; s++)
            {
                _defaultRoles[d, s] = -1;
                int block = blockOfSignal[_presentationSignals + s];
                if ((_addressMasks[block] & (1UL << d)) == 0)
                {
                    continue;
                }

                int device = d;
                int signal = s;
                Group(node, "Signal Default", Explain.IifSignalDefault, group =>
                {
                    if (Flag(group, "IsConnected", Explain.IifConnected))
                    {
                        _defaultRoles[device, signal] = (int)Field(group, "Signal Role", 3, Explain.IifRole, v => NodeValue.Text(Role((int)v)));
                    }

                    if (Flag(group, "HasCustomGain", Explain.IifCustomGain))
                    {
                        Field(group, "Gain", 5, Explain.IifGain, v => NodeValue.Integer(Gain(v), "dB"));
                    }

                    if (Flag(group, "HasCustomDelay", Explain.IifCustomDelay))
                    {
                        Field(group, "Delay", 12, Explain.IifDelay, v => NodeValue.Integer(4 * v, "samples"));
                    }
                });
            }
        }
    }

    // Table 4.179.
    private static string Role(int role) => role == 0 ? "0 (main audio)" : $"{role} (auxiliary audio {role})";

    private static long Gain(long code) => code < 24 ? code - 24 : code - 23;

    // Table 4.96 with _cfg above 0, as the iif_specific_config calls it: no change within the frame and no update of the block tags.
    private void ConfigUpdate(Node node, int index)
    {
        foreach (Presentation presentation in _presentations)
        {
            if (presentation.Type == 1 && !Flag(node, "IsActiveConfigSuperset", Explain.IifActiveSuper))
            {
                Field(node, "Active Channel Config Index", 3, Explain.IifActiveIndex, v => NodeValue.Integer(v + 1));
            }
        }

        if (_devices == 0 || !Flag(node, "IsOverridingDefaults", Explain.IifOverride))
        {
            return;
        }

        int signals = Math.Max(0, RoutedSignals);
        var roles = (int[,])_defaultRoles.Clone();
        for (int d = 0; d < _devices; d++)
        {
            int device = d;
            if (Flag(node, "IsOverridingRoles", Explain.IifOverrideRoles))
            {
                for (int s = 0; s < signals; s++)
                {
                    roles[device, s] = Flag(node, "IsConnected", Explain.IifConnected) ? (int)Field(node, "Signal Role", 3, Explain.IifRole, v => NodeValue.Text(Role((int)v))) : -1;
                }
            }

            if (!Flag(node, "IsOverridingParameters", Explain.IifOverrideParameters))
            {
                continue;
            }

            for (int s = 0; s < signals; s++)
            {
                if (roles[device, s] < 0)
                {
                    continue;
                }

                if (Flag(node, "IsOverridingGain", Explain.IifOverrideGain) && !Flag(node, "IsGainReset", Explain.IifResetGain))
                {
                    Field(node, "Gain", 5, Explain.IifGain, v => NodeValue.Integer(Gain(v), "dB"));
                }

                if (Flag(node, "IsOverridingDelay", Explain.IifOverrideDelay))
                {
                    if (Flag(node, "IsDelayRelative", Explain.IifRelativeDelay))
                    {
                        Field(node, "Relative Delay", 7, Explain.IifRelativeDelayCode, v => NodeValue.Integer(4 * (v < 64 ? v - 64 : v - 63), "samples"));
                    }
                    else
                    {
                        Field(node, "Delay", 12, Explain.IifDelay, v => NodeValue.Integer(4 * v, "samples"));
                    }
                }
            }
        }
    }

    // Tables 4.269 and 4.270.
    private void StreamTags(Node node)
    {
        _tagsEnabled = Flag(node, "HasBlockTags", Explain.IifHasTags);
        if (!_tagsEnabled)
        {
            return;
        }

        foreach (Block block in _blocks)
        {
            Group(node, "Block Tags", Explain.IifBlockTags, group =>
            {
                block.TagsPresent = Flag(group, "HasTags", Explain.IifTagsPresent);
                if (!block.TagsPresent)
                {
                    return;
                }

                int count = (int)Field(group, "Tag Count", 8, Explain.IifTagCount, v => NodeValue.Integer(v + 1)) + 1;
                for (int t = 0; t < count; t++)
                {
                    Group(group, "Tag", Explain.IifTag, tag => BlockTag(tag, block));
                }

                Flag(group, "IsSkippedByDefault", Explain.IifDefaultSkip);
            });
        }
    }

    // A language or text label is UTF-8 (Table 4.283); bytes that are none, or that hold control characters, stay as they are.
    private static string? Text(byte[] bytes)
    {
        try
        {
            string text = StrictUtf8.GetString(bytes);
            return text.Any(char.IsControl) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private void BlockTag(Node node, Block block)
    {
        int id = (int)Field(node, "Tag ID", 8, Explain.IifTagId, v => NodeValue.Text($"{v} ({TagName((int)v)})"));
        block.TagIds.Add(id);
        if (id is 0 or > 16)
        {
            _reserved.Add("tag_id");
        }
        int size = (int)Field(node, "Tag Size", 4, Explain.IifTagSize, v => NodeValue.Integer(v, "bytes", "byte"));
        if (size > 0)
        {
            int start = _f.Position;
            var bytes = new byte[size];
            for (int i = 0; i < size; i++)
            {
                bytes[i] = (byte)_f.Take(8);
            }

            node.Add(_f.Span("Tag Value", start, NodeValue.Text((id is 3 or 13 ? Text(bytes) : null) ?? Convert.ToHexStringLower(bytes)), Explain.IifTagValue));
        }

        if (Flag(node, "IsControllable", Explain.IifControl) && size > 0)
        {
            Flag(node, "IsMutuallyExclusive", Explain.IifExclusive);
        }
    }

    // Table 4.283.
    private static string TagName(int id) => id switch
    {
        1 => "clean audio description",
        2 => "audio description mix",
        3 => "language",
        4 => "binauralized",
        5 => "upmixed",
        6 => "original mix",
        7 => "dialog or commentary",
        8 => "voice message",
        9 => "informative sound",
        10 => "system sound",
        11 => "emergency sound, priority 1",
        12 => "emergency sound, priority 2",
        13 => "text label",
        14 => "zone of users",
        15 => "zone identifier",
        16 => "user identifier",
        _ => "reserved",
    };

    // Tables 4.271 and 4.272.
    private void StreamZones(Node node)
    {
        if (!_tagsEnabled)
        {
            return;
        }

        foreach (Block block in _blocks)
        {
            if (block.TagsPresent && block.TagIds.Any(id => id is 14 or 16) && Flag(node, "HasZoneExclusions", Explain.IifZoneExclusions))
            {
                int count = (int)Field(node, "Excluded Zones", 4, Explain.IifExcludedZones);
                for (int j = 0; j < count; j++)
                {
                    Field(node, "Excluded Zone", 8, Explain.IifExcludedZone);
                }
            }
        }
    }
}
