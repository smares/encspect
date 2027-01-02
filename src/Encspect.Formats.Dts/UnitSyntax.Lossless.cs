using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// What the common header of the lossless extension (8.3.1) says that the rest of the frame needs.
internal readonly record struct XllCommon(int Sets, int FrameSize, int SegmentsLog, int SamplesLog, int SegmentBits, int BandCrc, bool IsScalable, int MaskBits, int FrameSizeStart, int FrameSizeEnd, bool IsHeaderSound, bool IsRefused = false, int FixedLsbWidth = 0);

internal sealed partial class UnitSyntax
{
    // The words MediaInfo's File_Dts.cpp (Extensions2) looks for after the band data of a lossless frame, for DTS:X and for DTS:X IMAX
    // (ffprobe's test ignores the lowest bit of the second).
    private const uint XSync = 0x02000850;
    private const uint XImaxSync = 0xF14000D0;

    // Whether a header value of the frame is one that the word after the band data is not read for: the analyzer follows the reference
    // decoder, which gives up on such a frame before it reaches the word (docs/design/dts-extension-checks.md). The common header's
    // part is XllCommon.IsRefused; the sets' part is collected here, as the sets are read.
    private bool _isXllRefused;

    private const int XllMaxFrameSize = 245760;
    private const int XllMaxSegmentsLog = 10;
    private const int XllMaxSamplesLog = 9;
    private const int XllMaxSamplesInFrameLog = 16;
    private const int XllMaxSets = 3;
    private const int XllMaxSetChannels = 8;
    private const int XllMaxSampleRate = 192000;
    private const int MaxNavigationEntries = 1024;

    internal static bool IsXllCommonRefused(int sets, int frameSize, int segmentsLog, int samplesLog) =>
        (uint)(frameSize - 1) >= XllMaxFrameSize || segmentsLog > XllMaxSegmentsLog || samplesLog is 0 or > XllMaxSamplesLog
        || segmentsLog + samplesLog > XllMaxSamplesInFrameLog || sets > XllMaxSets;

    // Table 8-8: the channels each downmix type mixes the primary channel set to, as 5.8.2 counts them.
    private static readonly int[] DownmixChannels = [1, 2, 2, 3, 3, 4, 4, 0];

    // 8.3.2 to 8.4.2: the channel set sub-headers, the navigation index and the band data of a lossless frame that starts at unit byte at.
    // The sub-headers are read field by field up to their CRC-16.
    private void ReadXllFrame(int at, int endBit, AssetFacts asset, int headerSize, XllCommon common)
    {
        int setAt = at + headerSize;
        var sets = new List<XllSetFacts>();
        _isXllRefused = common.IsRefused;
        int hierChannels = 0;
        bool complete = true;
        bool allFacts = true;
        var bandsOf = new List<int>();
        for (int index = 0; index < common.Sets; index++)
        {
            if (setAt * 8 >= _limit)
            {
                complete = false;
                break;
            }

            XllSetFacts? set = ReadXllSet(index, setAt, asset, common, hierChannels, out int size, out int bands, out int hierAdd, out bool isStructural);
            if (size <= 0)
            {
                complete = false;
                break;
            }

            bandsOf.Add(bands);
            if (!isStructural)
            {
                complete = false;
            }

            if (set is null)
            {
                allFacts = false;
            }
            else
            {
                sets.Add(set);
            }

            // 8.3.2 DownmixCoeffs: the channels of the hierarchical sets so far, whether or not this set's facts are kept.
            hierChannels += hierAdd;

            setAt += size;
        }

        for (int i = 1; i < sets.Count; i++)
        {
            XllSetFacts first = sets[0];
            XllSetFacts other = sets[i];
            if (other.FrequencyBands != first.FrequencyBands || other.SampleRate != first.SampleRate || other.Resolution != first.Resolution || other.StorageWidth != first.StorageWidth)
            {
                _isXllRefused = true;
            }
        }

        if (!complete || bandsOf.Count != common.Sets)
        {
            AddCoreData(setAt * 8, endBit, "Lossless Data", Explain.XllData);
            asset.XllSets.AddRange(sets);
            return;
        }

        asset.XllSets.AddRange(sets);
        asset.IsXllComplete = allFacts;
        asset.AreXllHeadersSound = common.IsHeaderSound && asset.XllCrcsFailed == 0;
        ReadXllNavigation(at, endBit, asset, setAt, common, bandsOf, allFacts && !_isXllRefused, allFacts ? sets : null);
    }

    // 8.3.2, Table 8-4: one channel set sub-header, with its frequency band parameters and its CRC-16.
    private XllSetFacts? ReadXllSet(int index, int setAt, AssetFacts asset, XllCommon common, int hierChannels, out int size, out int bands, out int hierAdd, out bool isStructural)
    {
        isStructural = false;
        size = 0;
        bands = 1;
        hierAdd = 0;
        int outerLimit = _limit;
        int depth = _tree?.Depth ?? 0;
        _pos = setAt * 8;
        EnsureBytes(setAt, 2);
        _tree?.Open($"Channel Set {index + 1}", _pos, Explain.XllChannelSet, Topics.Lossless);
        int groupStart = _pos;
        int headerEnd = _pos;
        int? fixedEnd = null;
        int GroupEnd() => fixedEnd ??= Math.Min(Math.Max(Math.Max(headerEnd, _pos), groupStart), outerLimit);
        XllSetFacts? facts = null;
        try
        {
            size = HeaderSize(10, Explain.XllSetHeaderSize, Topics.Lossless);
            headerEnd = (setAt + size) * 8;
            EnsureBytes(setAt, size);
            int verdict = size >= 6 ? CrcVerdict(setAt, size) : 2;
            int crcBit = headerEnd - 16;
            bool fits = size >= 6;
            _limit = Math.Min(outerLimit, Math.Max(crcBit, _pos));
            try
            {
                facts = ReadXllSetFields(common, asset, index, hierChannels, crcBit, out bands, out hierAdd);
            }
            catch (EndOfStreamException)
            {
                facts = null;
                if (crcBit <= outerLimit)
                {
                    ReportGroup(Issue.SubstreamOverrun, $"Channel Set {index + 1}", groupStart, GroupEnd(), $"the channel set {index + 1} sub-header's fields end past the {Counts.Bytes(size)} its size field gives");
                    fits = false;
                }
                else if (!IsIncomplete)
                {
                    ReportGroup(Issue.HeaderOverrun, $"Channel Set {index + 1}", groupStart, GroupEnd(), $"the data ends inside the channel set {index + 1} sub-header");
                }
            }

            _limit = outerLimit;
            if (fits && _pos <= crcBit)
            {
                if (_pos < crcBit)
                {
                    Skip("Reserved", crcBit - _pos, Explain.Reserved);
                }

                int crcStart = _pos;
                Crc("Header CRC", Explain.XllSetCrc, verdict, "not checked");
                asset.CountXllCrc(verdict);
                if (verdict == 0)
                {
                    Report(Issue.CrcMismatch, "Header CRC", crcStart, _pos, $"The lossless extension's channel set {index + 1} sub-header CRC-16 (8.3.2) fails");
                }
            }

            isStructural = verdict == 1 && fits && bands > 0 && _pos > groupStart;
            if (verdict != 1 || !fits)
            {
                facts = null;
            }
        }
        catch (EndOfStreamException)
        {
            facts = null;
            if (!IsIncomplete)
            {
                ReportGroup(Issue.HeaderOverrun, $"Channel Set {index + 1}", groupStart, GroupEnd(), $"the data ends inside the channel set {index + 1} sub-header");
            }
        }

        _limit = outerLimit;
        _tree?.CloseTo(depth + 1, Here);
        _tree?.Close(GroupEnd(), NodeValue.Integer(size, "bytes"));
        return facts;
    }

    private XllSetFacts? ReadXllSetFields(XllCommon common, AssetFacts asset, int index, int hierChannels, int crcBit, out int bands, out int hierAdd)
    {
        int channels = Num("Channels", 4, Explain.XllSetChannels, Topics.Lossless, "channels", 1) + 1;
        hierAdd = channels;
        if (channels > XllMaxSetChannels)
        {
            _isXllRefused = true;
        }

        int start = _pos;
        uint residual = Read(channels);
        _tree?.Field("Residual Channel Encoding", start, _pos, NodeValue.Hex(residual, (channels + 3) / 4), Explain.XllResidual, Topics.Lossless);
        start = _pos;
        int resolution = Num("Source PCM Resolution", 5, Explain.XllResolution, Topics.Lossless, "bits", 1) + 1;
        int resolutionEnd = _pos;
        int width = Num("Storage Bit Width", 5, Explain.XllStorageWidth, Topics.Lossless, "bits", 1) + 1;
        if (width is not (16 or 20 or 24))
        {
            _isXllRefused = true;
        }

        if (resolution > width)
        {
            Report(Issue.LosslessInconsistent, "Source PCM Resolution", start, resolutionEnd, $"a channel set's source resolution of {Counts.Of(resolution, "bit", "bits")} is more than its storage width of {Counts.Of(width, "bit", "bits")} (8.3.2: the samples are stored in the width)");
        }

        int rate = Tables.ExtensionSampleRate(Num("Sampling Frequency", 4, Explain.XllRate, v => NodeValue.Integer(Tables.ExtensionSampleRate(v), "Hz"), Topics.Lossless));
        if (rate > XllMaxSampleRate)
        {
            _isXllRefused = true;
        }

        int interpolation = Num("Sampling Frequency Interpolation", 2, Explain.XllInterpolation, v => NodeValue.Integer(1 << v), Topics.Lossless);
        if (interpolation != 0)
        {
            _isXllRefused = true;
        }

        int replacement = Num("Replacement Set", 2, Explain.XllReplacement, v => v == 0 ? "0 (not a member of a replacement set)" : $"{v} (member of replacement set {v})", Topics.Lossless);
        if (replacement > 0)
        {
            _isXllRefused = true;
            Flag("IsActiveReplacementSet", Explain.XllActiveReplacement, Topics.Lossless);
        }

        bool hasInterpolation = interpolation != 0;
        bool primary = true;
        bool isHierarchical = true;
        bool isEmbedded = false;
        bool isLoudspeaker = true;
        bool hasMapping = false;
        bool hasMask = false;
        uint mask = 0;
        ushort[] codes = [];
        bool read = true;
        if (asset.IsOneToOne)
        {
            primary = Flag("IsPrimaryChannelSet", Explain.XllPrimary, Topics.Lossless);
            if (primary != (index == 0))
            {
                _isXllRefused = true;
            }

            bool hasCoefficients = Flag("HasDownmixCoefficients", Explain.XllHasDownmix, Topics.Lossless);
            if (hasCoefficients)
            {
                isEmbedded = Flag("IsDownmixEmbedded", Explain.XllDownmixEmbedded, Topics.Lossless);
            }

            int type = -1;
            if (hasCoefficients && primary)
            {
                start = _pos;
                type = Num("Downmix Type", 3, Explain.XllDownmixType, v => v switch
                {
                    0 => "0 (1/0)",
                    1 => "1 (Lo/Ro)",
                    2 => "2 (Lt/Rt)",
                    3 => "3 (3/0)",
                    4 => "4 (2/1)",
                    5 => "5 (2/2)",
                    6 => "6 (3/1)",
                    _ => "7 (unused)",
                }, Topics.Lossless);
                if (type == 7)
                {
                    Report(Issue.ReservedValue, "Downmix Type", start, _pos, "nLLDownmixType 7 is unused (Table 8-8)");
                    _isXllRefused = true;
                }
            }

            isHierarchical = Flag("IsHierarchicalChannelSet", Explain.XllHierarchical, Topics.Lossless);
            hierAdd = isHierarchical ? channels : 0;
            if (!isHierarchical && common.Sets != 1)
            {
                _isXllRefused = true;
            }

            if (hasCoefficients)
            {
                // 8.3.2 DownmixCoeffs, C.9: a primary set mixes to the channels its downmix type names; any other set has a column for each
                // channel of the sets before it in the hierarchy, each with a scale and a coefficient for every channel of this set (9 bits each).
                int count = primary ? DownmixChannels[Math.Clamp(type, 0, 7)] * channels : hierChannels * (channels + 1);
                if (isEmbedded && !primary)
                {
                    codes = ReadXllDownmix(count, channels);
                }
                else
                {
                    Skip("Downmix Coefficients", count * 9, Explain.XllDownmixCoefficients, NodeValue.Integer(count, "coefficients", "coefficient"));
                }
            }

            hasMask = Flag("HasChannelMask", Explain.XllHasMask, Topics.Lossless);
            if (!hasMask)
            {
                _isXllRefused = true;
            }

            if (hasMask)
            {
                start = _pos;
                mask = Hex("Channel Mask", common.MaskBits, Explain.XllChannelMask, Topics.DtsChannelArrangements);
                if (_tree?.Last is { } node)
                {
                    node.Add(_tree.Locator.Field("Speakers", start, _pos, ChannelLayouts.Speakers(Layouts.Speakers(Layouts.SpeakerMask(mask))), Explain.XllSpeakers, Topics.DtsChannelArrangements));
                }

                if ((mask >> 28) != 0)
                {
                    Report(Issue.ReservedValue, "Channel Mask", start, _pos, "bits 28 to 31 of nChMask are reserved (Table 6-22)");
                }

                int named = BitOperations.PopCount(mask);
                if (named != channels)
                {
                    Report(Issue.LosslessInconsistent, "Channel Mask", start, _pos, $"a channel set of {Counts.Of(channels, "channel", "channels")} has a channel mask of {Counts.Of(named, "speaker", "speakers")}");
                }
            }
            else
            {
                Skip("Speaker Positions", 25 * channels, Explain.XllSpeakerPositions, NodeValue.Integer(channels, "speakers", "speaker"));
            }
        }
        else
        {
            hasMapping = Flag("HasMappingCoefficients", Explain.XllHasMapping, Topics.Lossless);
            isLoudspeaker = false;
            if (hasMapping || channels != 2 || common.Sets != 1)
            {
                _isXllRefused = true;
            }

            read = !hasMapping;
        }

        bands = 1;
        if (read && rate > 96000)
        {
            start = _pos;
            bool extra = Flag("HasExtraFrequencyBands", Explain.XllExtraBands, Topics.Lossless);
            if (extra)
            {
                _isXllRefused = true;
            }

            bands = extra ? 4 : 2;
            _tree?.Field("Frequency Bands", start, _pos, NodeValue.Integer(bands, "bands", "band"), Explain.XllBands, Topics.Lossless);
        }

        if (!read)
        {
            // The channel-to-speaker mapping coefficients of a set that is not a loudspeaker feed are not read, nor what follows them.
            bands = 0;
            if (_pos < crcBit)
            {
                Skip("Mapping Coefficients and Band Parameters", crcBit - _pos, Explain.XllMappingParameters, NodeValue.Integer((crcBit - _pos + 7) / 8, "bytes"));
            }

            return new XllSetFacts(channels, resolution, width, rate, bands, 0, false, true) { IsLoudspeaker = false, HasMappingCoefficients = true, Residual = residual, HasInterpolation = hasInterpolation, Replacement = replacement };
        }

        XllBandParameters parameters = ReadXllBandParameters(channels, common, bands, isEmbedded);

        // A set whose fields contradict each other says nothing about the layer.
        if (resolution > width || (hasMask && BitOperations.PopCount(mask) != channels))
        {
            return null;
        }

        return new XllSetFacts(channels, resolution, width, rate, bands, mask, hasMask, primary, parameters)
        {
            Residual = residual,
            HasRoleFlags = asset.IsOneToOne,
            IsHierarchical = isHierarchical,
            IsDownmixEmbedded = isEmbedded,
            DownmixCodes = codes,
            HasInterpolation = hasInterpolation,
            Replacement = replacement,
            IsLoudspeaker = isLoudspeaker,
            HasMappingCoefficients = hasMapping,
        };
    }

    // C.9: rows of a scale and channels coefficients; a scale's reciprocal is in D.11 only from index 40 on.
    private ushort[] ReadXllDownmix(int count, int channels)
    {
        int start = _pos;
        var codes = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            codes[i] = (ushort)Read(9);
        }

        _tree?.Field("Downmix Coefficients", start, _pos, NodeValue.Integer(count, "coefficients", "coefficient"), Explain.XllDownmixCoefficients);
        for (int i = 0; i < count; i++)
        {
            bool isScale = i % (channels + 1) == 0;
            int index = (codes[i] & 0xFF) - 1;
            if ((isScale && index >= 0 && index < XllDownmixCode.FirstScaleIndex) || index > XllDownmixCode.LastIndex)
            {
                Report(Issue.LosslessInconsistent, "Downmix Coefficients", start, _pos, $"a downmix {(isScale ? "scale" : "coefficient")} code names index {Counts.Number(index)}, which D.11 has no {(isScale ? "reciprocal" : "entry")} for");
                break;
            }
        }

        return codes;
    }

    // 8.3.2, Table 8-4: the parameters of each frequency band, of which those of band 0 are kept for the walk.
    private XllBandParameters ReadXllBandParameters(int channels, XllCommon common, int bands, bool isDownmixEmbedded)
    {
        XllBandParameters? baseBand = null;
        XllBandParameters? upper = null;
        for (int band = 0; band < bands; band++)
        {
            _tree?.Open(band == 0 ? "Band Parameters" : $"Extension Band {band} Parameters", _pos, Explain.XllBandParameters, Topics.Lossless);
            XllBandParameters prediction = ReadXllPrediction(channels);
            int lsbSize = 0;
            var widths = new byte[channels];
            var adjustments = new byte[channels];
            if (band == 0)
            {
                if (common.IsScalable)
                {
                    lsbSize = Num("LSB Part Size", common.SegmentBits, Explain.XllLsbSize, Topics.Lossless, "bytes");
                    ReadXllPerChannel("LSB Width", 4, Explain.XllLsbWidths, widths, "bits");
                    ReadXllPerChannel("Bit Width Adjustment", 4, Explain.XllAdjustment, adjustments, "bits");
                }

                baseBand = new XllBandParameters(prediction.AdaptiveOrders, lsbSize, widths)
                {
                    FixedOrders = prediction.FixedOrders,
                    Reflections = prediction.Reflections,
                    Pairs = prediction.Pairs,
                    Order = prediction.Order,
                    Adjustments = adjustments,
                    IsValid = prediction.IsValid,
                };
            }
            else
            {
                bool isInBand = !isDownmixEmbedded || Flag("IsDownmixEmbeddedInBand", Explain.XllBandDownmix, Topics.Lossless);

                int splitStart = _pos;
                bool isSplit = Flag("HasLsbSplit", Explain.XllBandSplit, Topics.Lossless);
                if (isSplit)
                {
                    // The part is read and decoded all the same, as FFmpeg does.
                    if (!common.IsScalable)
                    {
                        Report(Issue.LosslessInconsistent, "HasLsbSplit", splitStart, _pos, "a frequency band above the first splits off a least significant part although bScalableLSBs is 0 (8.3.2: only where both flags are set)");
                    }

                    lsbSize = Num("LSB Part Size", common.SegmentBits, Explain.XllLsbSize, Topics.Lossless, "bytes");
                    ReadXllPerChannel("LSB Width", 4, Explain.XllLsbWidths, widths, "bits");
                }

                bool isScaled = Flag("HasScalableResolution", Explain.XllBandScalable, Topics.Lossless);
                if (isScaled)
                {
                    ReadXllPerChannel("Bit Width Adjustment", 4, Explain.XllAdjustment, adjustments, "bits");
                }

                upper ??= new XllBandParameters(prediction.AdaptiveOrders, lsbSize, widths)
                {
                    FixedOrders = prediction.FixedOrders,
                    Reflections = prediction.Reflections,
                    Pairs = prediction.Pairs,
                    Order = prediction.Order,
                    Adjustments = adjustments,
                    IsValid = prediction.IsValid,
                    IsDownmixReversed = isInBand,
                };
            }

            _tree?.Close(Here);
        }

        return baseBand! with { Upper = upper, IsValid = baseBand.IsValid && upper?.IsValid != false };
    }

    // The pairwise channel decorrelation, the predictor orders and the reflection coefficient indexes of a band; the parameters returned hold
    // those and no least significant part.
    private XllBandParameters ReadXllPrediction(int channels)
    {
        var order = new byte[channels];
        for (int ch = 0; ch < channels; ch++)
        {
            order[ch] = (byte)ch;
        }

        var pairs = new int[channels / 2];
        bool isValid = true;
        if (Flag("HasPairwiseDecorrelation", Explain.XllPairwise, Topics.Lossless))
        {
            isValid = ReadXllOrder(channels, order);
            _tree?.Open("Pairwise Coefficients", _pos, Explain.XllPairs, Topics.Lossless);
            for (int pair = 0; pair < channels / 2; pair++)
            {
                int start = _pos;
                int coefficient = Read(1) != 0 ? Unfold(Read(7)) : 0;
                pairs[pair] = coefficient;
                _tree?.Field($"Pair {pair + 1}", start, _pos, NodeValue.Integer(coefficient), Explain.XllPairs, Topics.Lossless);
            }

            _tree?.Close(Here);
        }

        var adaptive = new byte[channels];
        var fixedOrders = new byte[channels];
        ReadXllPerChannel("Adaptive Predictor Order", 4, Explain.XllAdaptiveOrder, adaptive, null);
        if (adaptive.Contains((byte)0))
        {
            _tree?.Open("Fixed Predictor Order", _pos, Explain.XllFixedOrder, Topics.Lossless);
            for (int ch = 0; ch < channels; ch++)
            {
                if (adaptive[ch] == 0)
                {
                    fixedOrders[ch] = (byte)Num($"Channel {ch + 1}", 2, Explain.XllFixedOrder, Topics.Lossless);
                }
            }

            _tree?.Close(Here);
        }

        var reflections = new sbyte[channels * XllBandParameters.MaxOrder];
        if (adaptive.Any(taps => taps > 0))
        {
            _tree?.Open("Reflection Coefficient Indexes", _pos, Explain.XllReflection, Topics.Lossless);
            for (int ch = 0; ch < channels; ch++)
            {
                if (adaptive[ch] == 0)
                {
                    continue;
                }

                _tree?.Open($"Channel {ch + 1}", _pos, Explain.XllReflection, Topics.Lossless);
                for (int n = 0; n < adaptive[ch]; n++)
                {
                    int start = _pos;
                    int index = Unfold(Read(8));
                    reflections[(ch * XllBandParameters.MaxOrder) + n] = (sbyte)index;
                    _tree?.Field($"Index {n + 1}", start, _pos, NodeValue.Integer(index), Explain.XllReflection, Topics.Lossless);
                    if (index == -128)
                    {
                        isValid = false;
                        Report(Issue.LosslessInconsistent, $"Index {n + 1}", start, _pos, "a reflection coefficient index of -128 has no entry in the table of 8.5.4");
                    }
                }

                _tree?.Close(Here);
            }

            _tree?.Close(Here);
        }

        return new XllBandParameters(adaptive, 0, new byte[channels]) { FixedOrders = fixedOrders, Reflections = reflections, Pairs = pairs, Order = order, IsValid = isValid };
    }

    // The original position of each coded channel (nOrigChanOrder), in as many bits as the channel numbers need.
    private bool ReadXllOrder(int channels, byte[] order)
    {
        int width = channels > 1 ? BitOperations.Log2((uint)channels - 1) + 1 : 0;
        if (width == 0)
        {
            return true;
        }

        _tree?.Open("Original Channel Order", _pos, Explain.XllOriginalOrder, Topics.Lossless);
        int start = _pos;
        uint seen = 0;
        for (int ch = 0; ch < channels; ch++)
        {
            int at = _pos;
            int original = (int)Read(width);
            order[ch] = (byte)original;
            _tree?.Field($"Channel {ch + 1}", at, _pos, NodeValue.Integer(original + 1), Explain.XllOriginalOrder, Topics.Lossless);
            seen |= original < channels ? 1u << original : 0;
        }

        _tree?.Close(Here);
        if (seen != (1u << channels) - 1)
        {
            ReportGroup(Issue.LosslessInconsistent, "Original Channel Order", start, _pos, "the original channel order is no permutation of the set's channels");
            return false;
        }

        return true;
    }

    private void ReadXllPerChannel(string name, int width, string description, byte[] values, string? unit)
    {
        _tree?.Open(name, _pos, description, Topics.Lossless);
        for (int ch = 0; ch < values.Length; ch++)
        {
            values[ch] = (byte)Num($"Channel {ch + 1}", width, description, Topics.Lossless, unit);
        }

        _tree?.Close(Here);
    }

    // C.8: an unsigned code u is u / 2 where even and -(u / 2) - 1 where odd.
    private static int Unfold(uint code) => (int)(code >> 1) ^ -(int)(code & 1);

    // 8.4.2: the sizes of the band data of every frequency band, segment and channel set, its CRC-16, and the band data they add up to;
    // then the data after it, where the DTS:X word may be.
    private void ReadXllNavigation(int at, int endBit, AssetFacts asset, int naviAt, XllCommon common, List<int> bandsOf, bool areSetsAccepted, List<XllSetFacts>? walkable)
    {
        int maxBands = bandsOf.Max();
        int segments = 1 << common.SegmentsLog;
        long entries = 0;
        foreach (int bands in bandsOf)
        {
            entries += (long)bands * segments;
        }

        _pos = naviAt * 8;
        long bound = (long)maxBands * segments * common.Sets;
        if (bound > MaxNavigationEntries)
        {
            // The count the reference decoder bounds the index by (the most bands, times the segments, times the channel sets) can be larger
            // than the entries the sets' own bands give; it is the bound that decides whether the index is read.
            int endOfIndex = Math.Min(_limit, endBit);
            _tree?.Field("Navigation Index", _pos, endOfIndex, NodeValue.Integer(bound, "entries", "entry"), Explain.XllNavigation, Topics.Lossless);
            Report(Issue.LosslessInconsistent, "Navigation Index", _pos, endOfIndex, $"the navigation index would have {Counts.Number(bound)} entries (the most bands, times the segments, times the channel sets), more than the {Counts.Number(MaxNavigationEntries)} that FFmpeg reads");
            return;
        }

        int naviBytes = (int)((entries * common.SegmentBits + 7) / 8) + 2;
        EnsureBytes(naviAt, naviBytes);
        int verdict = CrcVerdict(naviAt, naviBytes);
        asset.CountXllCrc(verdict);
        _tree?.Open("Navigation Index", _pos, Explain.XllNavigation, Topics.Lossless);
        long total = 0;
        int depth = (_tree?.Depth ?? 1) - 1;
        int sizesStart = _pos;
        bool isWalked = !_isBuilding && walkable is not null && common.IsHeaderSound && !common.IsRefused && !IsIncomplete && verdict == 1 && bandsOf.All(b => b > 0);
        // The sizes of the bands that are walked, in the index's order.
        var walkedSizes = new List<int>();
        long walkedBytes = 0;
        try
        {
            for (int band = 0; band < maxBands; band++)
            {
                for (int segment = 0; segment < segments; segment++)
                {
                    foreach (int bands in bandsOf)
                    {
                        if (bands > band)
                        {
                            long size = (long)Read(common.SegmentBits);
                            total += size + 1;
                            if (band < XllWalkPlan.MaxBands && isWalked)
                            {
                                walkedSizes.Add((int)Math.Min(size + 1, int.MaxValue / 2));
                                walkedBytes += size + 1;
                            }
                        }
                    }
                }
            }

            _tree?.Field("Band Data Sizes", sizesStart, _pos, NodeValue.Integer(entries, "sizes", "size"), Explain.XllNaviSizes, Topics.Lossless);
            if (Aligned(_pos) > _pos)
            {
                Skip("Padding", Aligned(_pos) - _pos, Explain.Reserved);
            }

            int crcStart = _pos;
            Crc("CRC", Explain.XllNaviCrc, verdict, "not checked");
            if (verdict == 0)
            {
                Report(Issue.CrcMismatch, "CRC", crcStart, _pos, "The lossless extension's navigation index CRC-16 (8.4.2) fails");
            }
        }
        catch (EndOfStreamException)
        {
            if (!IsIncomplete)
            {
                ReportGroup(Issue.HeaderOverrun, "Navigation Index", naviAt * 8, Math.Min(_pos, _limit), "the data ends inside the navigation index");
            }

            _tree?.CloseTo(depth + 1, Here);
            _tree?.Close(Here, NodeValue.Integer(total, "bytes"));
            return;
        }

        _tree?.CloseTo(depth + 1, Here);
        _tree?.Close(Here, NodeValue.Integer(total, "bytes"));

        int dataAt = _pos / 8;
        long dataEnd = dataAt + total;
        long frameEnd = at + (long)common.FrameSize;
        if (dataEnd > frameEnd)
        {
            Report(Issue.LosslessInconsistent, "Frame Size", common.FrameSizeStart, common.FrameSizeEnd, $"the band data sizes of the navigation index end {Counts.Of(dataEnd - frameEnd, "byte", "bytes")} past the {Counts.Of(common.FrameSize, "byte", "bytes")} of the frame");
        }

        int available = _limit / 8;
        int dataLimit = (int)Math.Min(dataEnd, Math.Min(frameEnd, available));
        if (dataLimit > dataAt)
        {
            _tree?.Field("Band Data", dataAt * 8, dataLimit * 8, NodeValue.Integer(dataLimit - dataAt, "bytes"), Explain.XllBandData, Topics.Lossless);
        }

        if (isWalked && maxBands <= XllWalkPlan.MaxBands && bandsOf.All(b => b == maxBands) && dataAt + walkedBytes <= dataLimit)
        {
            asset.XllPlan = new XllWalkPlan(walkable!, common, dataAt, dataLimit, (int)walkedBytes, [.. walkedSizes], maxBands);
        }

        // The word is not looked for after a navigation index whose CRC-16 fails. A band data size of the frame's size or more puts the end
        // of the band data past the frame, where there is no room for the word.
        if (verdict == 1)
        {
            ReadXllExtensionData(at, endBit, asset, dataEnd, common, areSetsAccepted);
        }
    }

    // The words are MediaInfo's (Extensions2); the position is what ffprobe's reading of the DTS:X fixtures shows (MediaInfo skips one more
    // byte per segment and zero padding before it reads the word): when the frame is larger than its band data aligned to 32 bits (counted from the sync word), the word there is DTS:X's
    // (0x02000850) or DTS:X IMAX's (0xF14000D0 or 0xF14000D1). A word needs its 4 bytes here; ffprobe reads it with 1 to 3 left too.
    private void ReadXllExtensionData(int at, int endBit, AssetFacts asset, long dataEnd, XllCommon common, bool isWordRead)
    {
        long aligned = at + ((dataEnd - at + 3) & ~3L);
        long frameEnd = at + (long)common.FrameSize;
        int available = Math.Min(_limit / 8, (int)Math.Min(frameEnd, int.MaxValue));
        if (aligned >= frameEnd || aligned + 4 > available)
        {
            return;
        }

        int start = (int)aligned;
        EnsureBytes(start, available - start);
        _pos = start * 8;
        if (!isWordRead)
        {
            _limit = Math.Min(_limit, available * 8);
            _tree?.Field("Data After Band Data", start * 8, _limit, NodeValue.Integer(available - start, "bytes"), Explain.XllTrailing, Topics.Lossless);
            return;
        }

        uint word = Read(32);
        XllExtension kind = word == XSync ? XllExtension.X : (word >> 1) == (XImaxSync >> 1) ? XllExtension.XImax : XllExtension.None;
        asset.XllExtension = kind;
        _limit = Math.Min(_limit, available * 8);
        if (kind == XllExtension.None)
        {
            _tree?.Field("Data After Band Data", start * 8, _limit, NodeValue.Integer(available - start, "bytes"), Explain.XllTrailing, Topics.Lossless);
            return;
        }

        _pos = start * 8;
        _tree?.Open("Extension Data", _pos, Explain.XllExtensionData, Topics.Lossless);
        _tree?.Field("Sync Word", _pos, _pos + 32, NodeValue.Hex(word, 8), kind == XllExtension.X ? Explain.XllXSync : Explain.XllXImaxSync, Topics.Lossless);
        _pos += 32;
        if (_pos < _limit)
        {
            Skip("Data", _limit - _pos, Explain.XllExtensionPayload, NodeValue.Integer((_limit - _pos + 7) / 8, "bytes"));
        }

        _tree?.Close(Here, NodeValue.Integer(available - start, "bytes"));
    }
}
