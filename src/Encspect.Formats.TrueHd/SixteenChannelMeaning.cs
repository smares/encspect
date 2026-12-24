namespace Encspect.Formats.TrueHd;

// The channel meaning of the 16-channel presentation in a major sync's extension: 16ch_channel_meaning (Dolby TrueHD (MLP), High-level bitstream description,
// 7 February 2018, sections 3.3 and 4.4). The extension's first nibble is its length, so the fields start at bit 4 of it.
internal sealed class SixteenChannelMeaning
{
    // The fields of 16ch_channel_meaning, in the order of the syntax; which of them a stream has depends on the ones before.
    public enum Field
    {
        DialogueNormalization,
        MixingLevel,
        ChannelCount,
        DynamicObjectOnly,
        LfePresent,
        ContentDescription,
        ChannelDistribute,
        Reserved,
        LfeOnly,
        ReservedSetToOne,
        ChannelAssignment,
        IntermediateSpatialFormat,
        DynamicObjectCount,
    }

    // The bit, from the start of the extension, where the first field begins: after the length nibble.
    private const int FirstBit = 4;

    // The bits of content description: loudspeaker feeds, Intermediate Spatial Format, dynamic objects.
    private const int Feeds = 1;
    private const int SpatialFormat = 2;
    private const int Objects = 4;

    // The speakers each bit of the channel assignment names and how many channels it has, from bit 0.
    private static readonly (string Name, int Channels)[] Assignments =
    [
        ("L/R", 2), ("C", 1), ("LFE", 1), ("Ls/Rs", 2), ("Lb/Rb", 2), ("Tfl/Tfr", 2), ("Tsl/Tsr", 2), ("Tbl/Tbr", 2), ("Lw/Rw", 2), ("LFE2", 1),
    ];

    private readonly List<(Field Field, int Bit, int Width, int Value)> _fields = [];

    // Each field read, with the bit of the extension it starts at.
    public IReadOnlyList<(Field Field, int Bit, int Width, int Value)> Fields => _fields;

    // A field does not fit in the extension's length.
    public bool IsCut { get; private set; }

    // The bits of the fields read.
    public int End { get; private set; } = FirstBit;

    // Values the document calls illegal (content description 0, a channel count above 16) and reserved.
    public string? Illegal { get; private set; }

    public string? Reserved { get; private set; }

    public int? Channels { get; private set; }

    public int? SpeakerChannels { get; private set; }

    public int? SpatialFormatChannels { get; private set; }

    public int? DynamicObjects { get; private set; }

    // The speaker, Intermediate Spatial Format and dynamic object channels the fields name, where all of them are read, do not add up to the channel count.
    public bool DoesNotAddUp =>
        Illegal is null && Reserved is null && !IsCut && Channels is { } channels
        && SpeakerChannels is { } speakers && SpatialFormatChannels is { } spatial && DynamicObjects is { } objects
        && speakers + spatial + objects != channels;

    public static int SpatialChannels(int format) => format switch { 2 => 10, 3 => 14, 4 => 15, _ => 0 };

    public static string SpatialFormatName(int format) => format switch
    {
        2 => "BH7.3.0.0",
        3 => "BH9.5.0.0",
        4 => "BH7.5.3.0",
        _ => "reserved",
    };

    public static string ContentName(int description) => description switch
    {
        0 => "illegal",
        1 => "loudspeaker feeds",
        2 => "Intermediate Spatial Format",
        3 => "loudspeaker feeds and Intermediate Spatial Format",
        5 => "loudspeaker feeds and dynamic objects",
        6 => "Intermediate Spatial Format and dynamic objects",
        7 => "loudspeaker feeds, Intermediate Spatial Format and dynamic objects",
        _ => "reserved",
    };

    public static string AssignmentNames(int assignment) =>
        assignment == 0 ? "none" : string.Join(", ", Assignments.Where((_, i) => (assignment & (1 << i)) != 0).Select(a => a.Name));

    // bits: the extension's first 8 bytes, or all of them, from the top; length: the extension's bits.
    public static SixteenChannelMeaning Read(ulong bits, int length)
    {
        var meaning = new SixteenChannelMeaning();
        meaning.ReadFields(bits, Math.Min(length, 64));
        return meaning;
    }

    private void ReadFields(ulong bits, int length)
    {
        int value;
        if (!Take(bits, length, Field.DialogueNormalization, 5, out _) || !Take(bits, length, Field.MixingLevel, 6, out _)
            || !Take(bits, length, Field.ChannelCount, 5, out value))
        {
            return;
        }

        Channels = value + 1;
        if (Channels > 16)
        {
            Illegal = $"a channel count of {Channels}, above 16";
        }

        if (!Take(bits, length, Field.DynamicObjectOnly, 1, out value))
        {
            return;
        }

        if (value != 0)
        {
            if (Take(bits, length, Field.LfePresent, 1, out value))
            {
                SpeakerChannels = value;
                SpatialFormatChannels = 0;
                DynamicObjects = Channels - value;
            }

            return;
        }

        if (!Take(bits, length, Field.ContentDescription, 4, out int content))
        {
            return;
        }

        if (content == 0)
        {
            Illegal ??= "content description 0";
            return;
        }

        if (content == 4 || content > 7)
        {
            Reserved = $"content description {content}";
            return;
        }

        int speakers = 0;
        if ((content & Feeds) != 0)
        {
            if (!Take(bits, length, Field.ChannelDistribute, 1, out _) || !Take(bits, length, Field.Reserved, 1, out _)
                || !Take(bits, length, Field.LfeOnly, 1, out value))
            {
                return;
            }

            if (value != 0)
            {
                speakers = 1;
            }
            else
            {
                if (!Take(bits, length, Field.ReservedSetToOne, 1, out value))
                {
                    return;
                }

                if (value == 0)
                {
                    Reserved = "a reserved bit that is 0 and should be 1";
                }

                if (!Take(bits, length, Field.ChannelAssignment, 10, out value))
                {
                    return;
                }

                for (int i = 0; i < Assignments.Length; i++)
                {
                    speakers += (value & (1 << i)) != 0 ? Assignments[i].Channels : 0;
                }
            }
        }

        SpeakerChannels = speakers;
        int spatial = 0;
        if ((content & SpatialFormat) != 0)
        {
            if (!Take(bits, length, Field.IntermediateSpatialFormat, 3, out value))
            {
                return;
            }

            spatial = SpatialChannels(value);
            if (spatial == 0)
            {
                Reserved ??= $"Intermediate Spatial Format {value}";
                return;
            }
        }

        SpatialFormatChannels = spatial;
        int objects = 0;
        if ((content & Objects) != 0)
        {
            if (!Take(bits, length, Field.DynamicObjectCount, 5, out value))
            {
                return;
            }

            objects = value + 1;
        }

        DynamicObjects = objects;
    }

    private bool Take(ulong bits, int length, Field field, int width, out int value)
    {
        value = 0;
        if (End + width > length)
        {
            IsCut = true;
            return false;
        }

        value = (int)(bits >> (64 - End - width)) & ((1 << width) - 1);
        _fields.Add((field, End, width, value));
        End += width;
        return true;
    }
}
