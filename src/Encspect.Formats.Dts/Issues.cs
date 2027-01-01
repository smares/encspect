namespace Encspect.Formats.Dts;

// What the syntax finds wrong or notable in a unit's fields, by kind; the analysis turns each
// into a finding of one code, reported once with a count (Findings).
internal enum Issue
{
    ReservedValue,
    XchWithoutEsFlag,
    UserDefinedArrangement,
    RateCode,
    RateLossless,
    RevisionIncompatible,
    CrcPresent,
    FrameTypeInconsistent,
    BlockCount,
    SubframeCount,
    RateExceeded,
    ChannelCount,
    SubbandCount,
    JointSource,
    HeaderOverrun,
    ExtensionMissing,
    ExtensionSizeLegacy,
    CrcMismatch,
    SubstreamOverrun,
    Rev2Overrun,
    AssetDescriptorOverrun,
    ComponentSync,
    CodingModeAuxiliary,
    SubstreamMisaligned,
    LosslessInconsistent,
    LosslessDataInvalid,
    SubframeSync,
    SubframeOverrun,
    SubframeInvalid,
    SubframePartial,
}

// isGroup: the node the finding points to is a group of fields (Tree.Close, Locator.Group), not a single field (Locator.Field); in the
// little endian and 14-bit forms the two cover different bytes.
internal delegate void IssueSink(Issue issue, string field, int startBit, int endBit, string detail, bool isGroup);

// The verdicts a unit's checks gave (CRCs, sync words at the places the sizes lead to), in the order
// the syntax reached them: 0 failed, 1 held, 2 not checked. The analysis writes them, the node pass reads them back.
internal sealed class Verdicts
{
    private readonly List<byte> _values = [];
    private readonly List<StaticState?> _carries = [];
    private int _next;
    private int _nextCarry;

    public Verdicts()
    {
    }

    public Verdicts(ReadOnlySpan<byte> values, IEnumerable<StaticState?>? carries = null)
    {
        _values.AddRange(values.ToArray());
        if (carries is not null)
        {
            _carries.AddRange(carries);
        }
    }

    // The static fields in force for each extension substream header that omitted them, in the order the syntax reached them.
    public IReadOnlyList<StaticState?> Carries => _carries;

    public void AddCarry(StaticState? state) => _carries.Add(state);

    public StaticState? NextCarry() => _nextCarry < _carries.Count ? _carries[_nextCarry++] : null;

    public int Count => _values.Count;

    public ReadOnlySpan<byte> Values => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_values);

    public void Add(int verdict)
    {
        // A unit of many assets could list more than a record keeps; the rest read as not checked.
        if (_values.Count < 255)
        {
            _values.Add((byte)verdict);
        }
    }

    public int Next() => _next < _values.Count ? _values[_next++] : 2;
}
