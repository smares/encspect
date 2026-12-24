using Encspect.Core;

namespace Encspect.Formats.TrueHd;

// The dialogue levels the major syncs state for each presentation, lowest and highest, in LUFS.
internal sealed class DialogueLevels
{
    // 2, 6, 8 and 16 channels.
    private static readonly int[] Sizes = [2, 6, 8, 16];

    private readonly (int Lowest, int Highest)?[] _ranges = new (int, int)?[4];

    public void Add(in MajorSync sync)
    {
        Add(0, ChannelMeaning.TwoChannelDialogue(sync));
        Add(1, ChannelMeaning.SixChannelDialogue(sync));
        Add(2, ChannelMeaning.EightChannelDialogue(sync));
        if (sync.HasSixteenChannelMeaning)
        {
            Add(3, ChannelMeaning.SixteenChannelDialogue(sync));
        }
    }

    // A statistic per presentation the syncs state a level for, and its claim.
    public void AddTo(Node statistics, Func<string, NodeValue, string, string, Node> cover, StatedLevelList levels)
    {
        for (int i = 0; i < _ranges.Length; i++)
        {
            if (_ranges[i] is not { } range)
            {
                continue;
            }

            string name = $"{Sizes[i]}-Channel Dialogue Normalization";
            NodeValue value = range.Lowest == range.Highest ? NodeValue.Integer(range.Lowest, "LUFS") : $"{range.Lowest} to {range.Highest} LUFS";
            Node node = statistics.Add(cover(name, value, Explain.StatDialogue, Topics.DialogueNormalization));
            levels.Add(new StatedLevel
            {
                Quantity = StatedQuantity.DialogueLevel,
                Lowest = range.Lowest * 100,
                Highest = range.Highest * 100,
                Unit = "LUFS",
                Scope = (StatedScope)((int)StatedScope.TwoChannelPresentation + i),
                Field = $"{Sizes[i]}ch_dialogue_norm",
                Carrier = "Dolby TrueHD",
                Source = node,
                Description = Explain.StatedDialogue,
            });
        }
    }

    private void Add(int index, int code)
    {
        int level = ChannelMeaning.DialogueLevel(code);
        _ranges[index] = _ranges[index] is { } r ? (Math.Min(r.Lowest, level), Math.Max(r.Highest, level)) : (level, level);
    }
}
