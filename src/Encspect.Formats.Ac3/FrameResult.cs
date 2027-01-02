namespace Encspect.Formats.Ac3;

// Why the reading of a frame's audio blocks stopped before its auxiliary data.
internal enum StopReason : byte
{
    None,

    // The file ends inside the frame.
    DataEnds,

    // A field reaches past the end of the frame (A/52 7.10.2, check 21).
    Overrun,

    // bsid 9 or 10, which A/52 does not define.
    UndefinedBsid,

    // E-AC-3 at a reduced sample rate (fscod2), whose bit allocation A/52 does not specify.
    ReducedRate,

    // A value that makes the rest of the frame unreadable: chbwcod above 60, a coupling or spectral
    // extension range that is empty, exponents outside 0 to 24, a reserved delta bit allocation or
    // SNR offset strategy.
    Invalid,
}

// The loudness values of a frame's EMDF payload 1 (ETSI TS 102 366 H.3.1) in tenths (LUFS, dBTP, LU), those of the stated levels and those of the moment for the series; null where the
// payload states none.
internal readonly record struct EmdfLoudness(int? RelativeGated, bool IsRelativeGatedExtended, int? SpeechGated, bool IsSpeechGatedExtended, int? MaxShortTerm, int? MaxMomentary, int? MaxTruePeak, int? Range, int? ShortTerm, int? Momentary, int? TruePeak);

// What reading a frame found, for the frame's record, the findings and the statistics.
internal sealed class FrameResult
{
    public StopReason Stop { get; set; }

    // The bit where reading stopped, and the field it stopped at.
    public int StopBit { get; set; }

    public int BlocksRead { get; set; }

    public int Blocks { get; set; }

    // Statistics of the blocks read.
    public int BlockSwitchBlocks { get; set; }

    // What each block read chose, for the coding series: the flags below, and the end bin of the block's coded bandwidth
    // (255 where it has none). A frame has at most 6 blocks.
    public const byte BlockSwitched = 1;
    public const byte BlockCoupled = 2;
    public const byte BlockRematrixed = 4;
    public const byte BlockSpectralExtension = 8;

    public byte[] BlockFlags { get; } = new byte[6];

    public byte[] BlockEnds { get; } = new byte[6];

    // The copy start, begin and end sub-bands of spectral extension in each block read that has it in use (spxstrtf, the begin and the end sub-band, A/52 Annex E 2.3.3); 0 for a block without.
    public byte[] SpxCopyStarts { get; } = new byte[6];

    public byte[] SpxBegins { get; } = new byte[6];

    public byte[] SpxEnds { get; } = new byte[6];

    public int DynamicRangeBlocks { get; set; }

    // What a frame states for "DRC Gain" and "Compression Gain", the lowest gain in hundredths of a dB (None where it states none): dynrng
    // (and dynrng2) over the blocks read, a block without one taking the previous block's and block 0 0 dB (A/52 7.7.1.2), and compr
    // (and compr2) of the bit stream information.
    public const int None = int.MaxValue;

    public int DynamicRangeLowest { get; set; } = None;

    public int CompressionLowest { get; set; } = None;

    // portdrc of the frame's EMDF payload 4, in hundredths of a dB.
    public int PortableDrc { get; set; } = None;

    // The compre flag of the bit stream information (where it lies, -1 where the frame has none), for the same check.
    public int CompreStart { get; set; } = -1;

    public int CompreEnd { get; set; }

    // The first of the flags compre, compr2e, dynrnge and dynrng2e that is 1 (name and bits; null where none is), for the check of
    // Annex E 3.8.5 on the dependent substreams of a program.
    public string? GainFlagName { get; set; }

    public int GainFlagStart { get; set; }

    public int GainFlagEnd { get; set; }

    public int CouplingBlocks { get; set; }

    public int RematrixingBlocks { get; set; }

    public int RematrixedBands { get; set; }

    public int RematrixingBands { get; set; }

    public int SpectralExtensionBlocks { get; set; }

    public int DeltaBitAllocationBlocks { get; set; }

    public int SkipBytes { get; set; }

    // Exponent sets by strategy (D15, D25, D45, reuse) over the channels and blocks read.
    public int[] ExponentStrategies { get; } = new int[4];

    public long MantissaBits { get; set; }

    public int AuxiliaryBits { get; set; } = -1;

    public bool HasAuxiliaryLength { get; set; }

    // Fields of the bit stream information the statistics count.
    public int Dialnorm { get; set; } = -1;

    // dialnorm2, the second program of a 1+1 stream.
    public int Dialnorm2 { get; set; } = -1;

    public int Bsmod { get; set; } = -1;

    public bool HasCompression { get; set; }

    public int DolbySurroundMode { get; set; } = -1;

    public ushort ChannelMap { get; set; }

    public bool HasChannelMap { get; set; }

    // Object audio (ETSI TS 103 420): the addbsi extension of the bit stream information (8.3), with
    // flag_ec3_extension_type_a as 0 or 1, or -1 where the frame has no such addbsi, and
    // complexity_index_type_a or -1; the EMDF containers found in the frame, whether they hold a
    // JOC and an OAMD payload, and the object counts those give (-1 where not read).
    public int ExtensionFlag { get; set; } = -1;

    public int ComplexityIndex { get; set; } = -1;

    public int EmdfContainers { get; set; }

    public bool HasJoc { get; set; }

    public bool HasOamd { get; set; }

    public int JocObjects { get; set; } = -1;

    public int OamdObjects { get; set; } = -1;

    // The bits of the extension flag and of the JOC payload in the frame, for the findings that compare them.
    public int ExtensionStart { get; set; }

    public int ExtensionEnd { get; set; }

    public int JocStart { get; set; }

    public int JocEnd { get; set; }

    // One for each loudness payload of the frame: a second one (H.2 allows repeats) states further values, as a later frame does.
    public List<EmdfLoudness> Loudness { get; } = [];

    public FrameResult Clone()
    {
        var c = new FrameResult
        {
            Stop = Stop,
            StopBit = StopBit,
            BlocksRead = BlocksRead,
            Blocks = Blocks,
            BlockSwitchBlocks = BlockSwitchBlocks,
            DynamicRangeBlocks = DynamicRangeBlocks,
            DynamicRangeLowest = DynamicRangeLowest,
            PortableDrc = PortableDrc,
            CompreStart = CompreStart,
            CompreEnd = CompreEnd,
            CompressionLowest = CompressionLowest,
            GainFlagName = GainFlagName,
            GainFlagStart = GainFlagStart,
            GainFlagEnd = GainFlagEnd,
            CouplingBlocks = CouplingBlocks,
            RematrixingBlocks = RematrixingBlocks,
            RematrixedBands = RematrixedBands,
            RematrixingBands = RematrixingBands,
            SpectralExtensionBlocks = SpectralExtensionBlocks,
            DeltaBitAllocationBlocks = DeltaBitAllocationBlocks,
            SkipBytes = SkipBytes,
            MantissaBits = MantissaBits,
            AuxiliaryBits = AuxiliaryBits,
            HasAuxiliaryLength = HasAuxiliaryLength,
            Dialnorm = Dialnorm,
            Dialnorm2 = Dialnorm2,
            Bsmod = Bsmod,
            HasCompression = HasCompression,
            DolbySurroundMode = DolbySurroundMode,
            ChannelMap = ChannelMap,
            HasChannelMap = HasChannelMap,
            ExtensionFlag = ExtensionFlag,
            ComplexityIndex = ComplexityIndex,
            EmdfContainers = EmdfContainers,
            HasJoc = HasJoc,
            HasOamd = HasOamd,
            JocObjects = JocObjects,
            OamdObjects = OamdObjects,
            ExtensionStart = ExtensionStart,
            ExtensionEnd = ExtensionEnd,
            JocStart = JocStart,
            JocEnd = JocEnd,
        };
        c.Loudness.AddRange(Loudness);
        BlockFlags.CopyTo(c.BlockFlags, 0);
        BlockEnds.CopyTo(c.BlockEnds, 0);
        SpxCopyStarts.CopyTo(c.SpxCopyStarts, 0);
        SpxBegins.CopyTo(c.SpxBegins, 0);
        SpxEnds.CopyTo(c.SpxEnds, 0);
        ExponentStrategies.CopyTo(c.ExponentStrategies, 0);
        return c;
    }

    public void Reset(int blocks)
    {
        Stop = StopReason.None;
        StopBit = 0;
        BlocksRead = 0;
        Blocks = blocks;
        BlockSwitchBlocks = 0;
        Array.Clear(BlockFlags);
        Array.Fill(BlockEnds, (byte)255);
        Array.Clear(SpxCopyStarts);
        Array.Clear(SpxBegins);
        Array.Clear(SpxEnds);
        DynamicRangeBlocks = 0;
        DynamicRangeLowest = None;
        PortableDrc = None;
        CompreStart = -1;
        CompreEnd = 0;
        CompressionLowest = None;
        GainFlagName = null;
        GainFlagStart = 0;
        GainFlagEnd = 0;
        CouplingBlocks = 0;
        RematrixingBlocks = 0;
        RematrixedBands = 0;
        RematrixingBands = 0;
        SpectralExtensionBlocks = 0;
        DeltaBitAllocationBlocks = 0;
        SkipBytes = 0;
        Array.Clear(ExponentStrategies);
        MantissaBits = 0;
        AuxiliaryBits = -1;
        HasAuxiliaryLength = false;
        Dialnorm = -1;
        Dialnorm2 = -1;
        Bsmod = -1;
        HasCompression = false;
        DolbySurroundMode = -1;
        ChannelMap = 0;
        HasChannelMap = false;
        ExtensionFlag = -1;
        ComplexityIndex = -1;
        EmdfContainers = 0;
        HasJoc = false;
        HasOamd = false;
        JocObjects = -1;
        OamdObjects = -1;
        ExtensionStart = 0;
        ExtensionEnd = 0;
        JocStart = 0;
        JocEnd = 0;
        Loudness.Clear();
    }
}
