using Encspect.Core;

namespace Encspect.Formats.Aac;

internal sealed partial class BlockReader
{
    private void UsacSbrData(ref AacBits bits, Node? n, UsacElementLayout layout, int elementIndex, int channels) =>
        throw new BlockError("aac.usac-tool-not-read", "holds SBR data, which is not read yet", null);

    private void UsacMps212Data(ref AacBits bits, Node? n, UsacElementLayout layout, int elementIndex) =>
        throw new BlockError("aac.usac-tool-not-read", "holds MPEG Surround data, which is not read yet", null);

    private void UsacLpdChannelStream(ref AacBits bits, Node? n, int channel) =>
        throw new BlockError("aac.usac-tool-not-read", "holds an LPD channel stream, which is not read yet", null);

    // AudioPreRoll (ISO/IEC 23003-3 Table 33; libxaac ixheaacd_audio_preroll_parsing): a UsacConfig, the crossfade flag, and access units that rebuild the decoder's state where playback
    // starts. Its access units are read after the configuration's own, each as an access unit of its own with a context of its own, and are not counted.
    private void UsacAudioPreRoll(ref AacBits bits, Node? parent, int length)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int end = start + (length * 8);
        UsacSetup usac = _setup.Usac!;
        int configLength = UsacEscaped(ref bits, n, "Configuration Length", Explain.UsacPreRollConfigLength, 4, 4, 8);
        if (bits.Original + (configLength * 8) > end)
        {
            throw new BlockError("aac.usac-preroll-invalid", "has a pre-roll configuration longer than its payload", null);
        }

        int configStart = bits.Original;
        UsacLayout? layout = null;
        if (configLength > 0)
        {
            byte[] config = new byte[configLength];
            for (int i = 0; i < configLength; i++)
            {
                config[i] = (byte)bits.Read(8);
            }

            layout = AudioSpecificConfig.ParseUsacConfig(new MappedBytes(config, 0), (_, _, _, _) => { });
            string text = layout is null ? "unreadable" : $"{layout.SampleRate} Hz, {Counts.Of(layout.Elements.Count, "element", "elements")}";
            Field(n, "Pre-Roll Configuration", configStart, bits.Original, text, Explain.UsacPreRollConfig, Topics.PreRoll);
            if (layout is not null && !layout.Equals(usac.Layout))
            {
                Soft("aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the stream's", configStart, bits.Original, "Pre-Roll Configuration");
            }
            else if (layout is null)
            {
                Soft("aac.usac-preroll-config-invalid", "an audio pre-roll element whose UsacConfig cannot be read", configStart, bits.Original, "Pre-Roll Configuration");
            }
        }

        UsacFlag(ref bits, n, "HasCrossfade", Explain.UsacPreRollCrossfade, Topics.PreRoll);
        UsacInt(ref bits, n, "Reserved", 1, Explain.UsacPreRollReserved);
        int units = UsacEscaped(ref bits, n, "Pre-Roll Access Units", Explain.UsacPreRollCount, 2, 4, 0);
        if (_tally is not null)
        {
            _tally.PreRollUnits++;
            _tally.PreRollFrames += units;
        }

        for (int i = 0; i < units; i++)
        {
            int lengthAt = bits.Original;
            int unitLength = UsacEscaped(ref bits, null, "Length", string.Empty, 16, 16, 0);
            int unitStart = bits.Original;
            int unitEnd = unitStart + (unitLength * 8);
            if (unitEnd > end)
            {
                throw new BlockError("aac.usac-preroll-invalid", "has a pre-roll access unit longer than its payload", null);
            }

            Node? u = Scratch();
            if (u is not null)
            {
                u.Add(_where.Bits("Length", lengthAt, unitStart, NodeValue.Integer(unitLength, "bytes", "byte"), Explain.UsacPreRollUnitLength));
            }

            UsacNestedUnit(ref bits, u, unitStart, unitEnd);
            if (parentOf(n) is { } holder)
            {
                Close(holder, u!, "Pre-Roll Access Unit", lengthAt, unitEnd, NodeValue.Integer(unitLength, "bytes", "byte"), Explain.UsacPreRollUnit, Topics.PreRoll);
            }
        }

        if (parent is not null)
        {
            Close(parent, n!, "Audio Pre-Roll", start, bits.Original, Counts.Of(units, "access unit", "access units"), Explain.UsacPreRoll, Topics.PreRoll);
        }

        static Node? parentOf(Node? scratch) => scratch;
    }

    // The access unit of a pre-roll element in [start, end) of the unit's bits, read with the state of a decoder that starts with it (nothing counted); a unit that breaks its
    // syntax is a finding and the walk goes on at its end.
    private void UsacNestedUnit(ref AacBits bits, Node? nodes, int start, int end)
    {
        CodingTally? tally = _tally;
        CodingRecorder? recorder = _recorder;
        UsacState? state = _usacState;
        bool independent = _usacIndependent;
        int pairMask = _usacPairMask;
        bool hasSbr = _hasSbr;
        bool hasPs = _hasPs;
        bool hasEvidence = _hasSbrEvidence;
        int elementCount = _elementCount;
        int elementIds = _elementIds;
        int saved = bits.Narrow(end);
        _tally = null;
        _recorder = null;
        _usacState = new UsacState(_setup.Usac!);
        try
        {
            UsacUnitBody(ref bits, nodes, start, true);
        }
        catch (Exception e) when (e is BlockError or BlockOverrun)
        {
            _tally = tally;
            Soft("aac.usac-preroll-unit-invalid", "an audio pre-roll element whose access unit breaks the syntax", start, Math.Min(end, bits.Original), null);
        }
        finally
        {
            _tally = tally;
            _recorder = recorder;
            _usacState = state;
            _usacIndependent = independent;
            _usacPairMask = pairMask;
            _hasSbr = hasSbr;
            _hasPs = hasPs;
            _hasSbrEvidence = hasEvidence;
            _elementCount = elementCount;
            _elementIds = elementIds;
            bits.Restore(saved);
        }

        bits.MoveTo(end);
    }

    // An escapedValue (ISO/IEC 23003-3 Table 2): bits1 bits, and bits2 more where they are all ones, and bits3 more where those are too.
    private int UsacEscaped(ref AacBits bits, Node? n, string name, string description, int bits1, int bits2, int bits3)
    {
        int at = bits.Original;
        int value = (int)bits.Read(bits1);
        if (value == (1 << bits1) - 1 && bits2 > 0)
        {
            int more = (int)bits.Read(bits2);
            value += more;
            if (more == (1 << bits2) - 1 && bits3 > 0)
            {
                value += (int)bits.Read(bits3);
            }
        }

        Field(n, name, at, bits.Original, NodeValue.Integer(value), description);
        return value;
    }
}
