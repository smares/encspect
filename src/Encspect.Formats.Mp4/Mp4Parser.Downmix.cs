using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Mp4;

// The downmix instructions of an audio sample entry (ISO/IEC 14496-12 12.2.5).
public sealed partial class Mp4Parser
{
    // A base layout can have no more channels than chnl can count; only a sample entry's channel count reaches further.
    private const int MaxListedGains = 255;

    // Tables 9, 10 and 11, in dB by code; minus infinity as double.NegativeInfinity.
    private static readonly double[] DownmixGains = [0, -0.5, -1, -1.5, -2, -2.5, -3, -3.5, -4, -4.5, -5, -5.5, -6, -7.5, -9, double.NegativeInfinity];
    private static readonly double[] DownmixLfeGains = [10, 6, 4.5, 3, 1.5, 0, -1.5, -3, -4.5, -6, -10, -15, -20, -30, -40, double.NegativeInfinity];
    private static readonly double[] DownmixGainsVersion1 =
        [10, 6, 4.5, 3, 1.5, 0, -0.5, -1, -1.5, -2, -2.5, -3, -3.5, -4, -4.5, -5, -5.5, -6, -6.5, -7, -7.5, -8, -9, -10, -11, -12, -15, -20, -25, -30, -40, double.NegativeInfinity];

    private static void DownmixInstructions(State state, Node node, BoxFields f)
    {
        int version = FullBox(node, f).Version;
        if (version > 1)
        {
            if (f.Remaining > 0)
            {
                node.Add(new Node("Data", f.Position, f.Remaining, NodeValue.Integer(f.Remaining, "bytes")) { Description = Explain.UnreadData });
            }

            state.Findings.AddNow(Severity.Info, "mp4.dmix-version-not-read", $"The dmix box at 0x{node.Offset:X} is of version {version}, which is not read; only versions 0 and 1 are.", node);
            return;
        }

        int count = 1;
        if (version == 1)
        {
            long at = f.Position;
            count = (int)f.Take(1) & 127;
            node.Add(Node.FromBits("Instructions", at, 1, 8, NodeValue.Integer(count, "instructions", "instruction"), description: Explain.DownmixCount));
        }

        // The coefficients have no count of their own: the base channel count comes from the chnl box, else from the sample entry.
        int baseChannels = state.CurrentEntry!.BaseChannels ?? state.CurrentEntry.Channels;
        IReadOnlyList<Speaker>? speakers = state.CurrentEntry.BaseLayout;
        var made = new List<string>();
        for (int i = 0; i < count; i++)
        {
            made.Add(Downmix(state, node, f, version, baseChannels, speakers));
        }

        node.Value = made.Count > 0 ? string.Join(", ", made.Take(8)) + (made.Count > 8 ? ", ..." : "") : "no downmix";
    }

    private static string Downmix(State state, Node box, BoxFields f, int version, int baseChannels, IReadOnlyList<Speaker>? speakers)
    {
        long start = f.Position;
        int layout = (int)f.Take(1);
        int channels = (int)f.Take(1) & 127;
        int flags = (int)f.Take(1);
        bool isInStream = (flags & 128) != 0;
        int id = flags & 127;
        var fields = new List<Node>
        {
            new("Target Layout", start, 1, DefinedText(layout)) { Description = Explain.DownmixTargetLayout },
            Node.FromBits("Target Channel Count", start + 1, 1, 8, NodeValue.Integer(channels, "channels", "channel"), description: Explain.DownmixTargetChannels),
            Node.FromBits("In Stream", start + 2, 0, 1, NodeValue.Boolean(isInStream), description: Explain.DownmixInStream),
            Node.FromBits("Downmix ID", start + 2, 1, 8, NodeValue.Integer(id), description: Explain.DownmixId),
        };
        if (!isInStream)
        {
            int size = version == 1 ? 5 : 4;
            long bits = (version == 1 ? 4 : 0) + (channels * (long)baseChannels * size);
            byte[] data = f.TakeBytes((bits + 7) / 8);
            long at = start + 3;
            int position = 0;
            int Read(int width)
            {
                int value = 0;
                for (int b = 0; b < width; b++, position++)
                {
                    value = (value << 1) | ((data[position / 8] >> (7 - (position % 8))) & 1);
                }

                return value;
            }

            if (version == 1)
            {
                fields.Add(Node.FromBits("Downmix Offset", at, 0, 4, NodeValue.Integer(Read(4)), description: Explain.DownmixOffset));
            }

            // Version 0 has a table for the LFE channel (Table 10) and one for the others: where the speakers of more than two channels are not stated, the codes stay codes.
            bool isUnknownLfe = version == 0 && speakers is null && baseChannels > 2;
            for (int output = 0; output < channels && baseChannels > 0; output++)
            {
                // A row of gains is long text: the file's downmixes together list as many rows as a table lists entries.
                if (state.ListedDownmixRows == MaxListedEntries)
                {
                    int left = channels - output;
                    fields.Add(Node.FromBits("More Entries", at, position, position + (left * (long)baseChannels * size), NodeValue.Integer(left, "entries", "entry"), description: Explain.MoreEntries));
                    break;
                }

                state.ListedDownmixRows++;
                int first = position;
                var gains = new string[Math.Min(baseChannels, MaxListedGains)];
                for (int input = 0; input < baseChannels; input++)
                {
                    int code = Read(size);
                    if (input >= gains.Length)
                    {
                        continue;
                    }

                    bool isLfe = speakers is not null && input < speakers.Count && speakers[input] is Speaker.LowFrequency or Speaker.LowFrequency2;
                    double gain = version == 1 ? DownmixGainsVersion1[code] : isLfe ? DownmixLfeGains[code] : DownmixGains[code];
                    gains[input] = isUnknownLfe ? $"code {code}"
                        : double.IsNegativeInfinity(gain) ? "off"
                        : gain.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
                }

                fields.Add(Node.FromBits("Coefficients", at, first, position, $"channel {output + 1}: {string.Join(", ", gains)}{(baseChannels > gains.Length ? ", ..." : "")}", description: Explain.DownmixRow));
            }
        }

        var node = new Node("Downmix", start, f.Position - start, $"to {Counts.Of(channels, "channel", "channels")}") { Description = Explain.DownmixEntry };
        foreach (Node field in fields)
        {
            node.Add(field);
        }

        box.Add(node);
        if (id is 0 or 127)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.dmix-reserved-id", $"The downmix at 0x{start:X} has downmix_ID {id}, which ISO/IEC 14496-12 12.2.5.3 reserves.", node);
        }

        return $"to {Counts.Of(channels, "channel", "channels")}";
    }
}
