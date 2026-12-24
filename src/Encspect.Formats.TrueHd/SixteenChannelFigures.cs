using Encspect.Core;

namespace Encspect.Formats.TrueHd;

// What the major syncs state about the 16-channel presentation, lowest and highest.
internal sealed class SixteenChannelFigures
{
    private readonly (int Lowest, int Highest)?[] _ranges = new (int, int)?[4];
    private (ulong Bits, int Words)? _last;
    private SixteenChannelMeaning? _meaning;

    // The channel meaning of a sync that has one; the one before it is read again only where the extension differs.
    public SixteenChannelMeaning Add(in MajorSync sync)
    {
        if (_last != (sync.ExtensionBits, sync.ExtensionWords) || _meaning is null)
        {
            _last = (sync.ExtensionBits, sync.ExtensionWords);
            _meaning = SixteenChannelMeaning.Read(sync.ExtensionBits, 16 * (sync.ExtensionWords + 1));
        }

        Add(0, _meaning.Channels);
        Add(1, _meaning.SpeakerChannels);
        Add(2, _meaning.SpatialFormatChannels);
        Add(3, _meaning.DynamicObjects);
        return _meaning;
    }

    public void AddTo(Func<string, NodeValue, string, string, Node> cover)
    {
        Add(cover, 0, "16-Channel Presentation Channels", "channels", "channel", Explain.StatSixteenChannels);
        Add(cover, 1, "16-Channel Presentation Speaker Channels", "channels", "channel", Explain.StatSixteenSpeakers);
        if (_ranges[2] is { Highest: > 0 })
        {
            Add(cover, 2, "16-Channel Presentation Intermediate Spatial Format Channels", "channels", "channel", Explain.StatSixteenSpatial);
        }

        Add(cover, 3, "16-Channel Presentation Dynamic Objects", "objects", "object", Explain.StatSixteenObjects);
    }

    private void Add(Func<string, NodeValue, string, string, Node> cover, int index, string name, string unit, string single, string description)
    {
        if (_ranges[index] is { } range)
        {
            NodeValue value = range.Lowest == range.Highest ? NodeValue.Integer(range.Lowest, unit, single) : $"{range.Lowest} to {range.Highest} {unit}";
            cover(name, value, description, Topics.ObjectAudio);
        }
    }

    private void Add(int index, int? value)
    {
        if (value is { } v)
        {
            _ranges[index] = _ranges[index] is { } r ? (Math.Min(r.Lowest, v), Math.Max(r.Highest, v)) : (v, v);
        }
    }
}
