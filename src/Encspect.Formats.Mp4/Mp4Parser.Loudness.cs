using System.Text;
using Encspect.Core;

namespace Encspect.Formats.Mp4;

// What a file states about its gain and loudness in MP4 (docs/design/stated-gain.md): the ludt box (ISO/IEC 14496-12 12.2.7, named by ISO/IEC 23003-4 Table I.3) with its tlou and alou boxes, Apple's
// iTunNORM comment and the ReplayGain values of freeform iTunes items. Entries of a box or item inside a trak box are that track's streams'; any other is the file's.
public sealed partial class Mp4Parser
{
    private const string LudtCarrier = "ludt";

    // tlou (the track) and alou (the album) are full boxes of a ludt box in the user data of a track (ISO/IEC 14496-12 12.2.7.2); one in the movie's user data is read as the file's. Version 0 has one
    // entry. Version 1 has 2 reserved bits and the number of entries (6 bits). Version 2 has the loudness info type (2 bits) and the number of entries, then for type 1 or 2 a reserved bit and a
    // group ID (7 bits), for type 3 3 reserved bits and a group preset ID (5 bits). From version 1 each entry starts with its EQ set ID. The values are coded as ISO/IEC 23003-4 Tables A.47 to
    // A.53 code those of loudnessInfo(). The values of types 1 to 3 describe a group or preset, not the track, so they are shown and not listed as its stated levels.
    private static void LoudnessBox(State state, Node node, BoxHeader header, BoxFields f)
    {
        bool isAlbum = header.Type == "alou";
        int version = FullBox(node, f).Version;
        if (version >= 1 && !state.LoudnessBoxes.Add(header.Type))
        {
            state.Findings.Add(Severity.Warning, "mp4.duplicate-box", node, times => times == 1
                ? $"The ludt box holds another {header.Type} box of version 1 or later at 0x{header.Offset:X}, where ISO/IEC 14496-12 12.2.7.2 allows one; the entries of both are listed."
                : $"ludt boxes hold {Counts.Number(times)} more loudness boxes than ISO/IEC 14496-12 12.2.7.2 allows, first the {header.Type} box at 0x{header.Offset:X}; all their entries are listed.");
        }

        if (version > 2)
        {
            Unread(state, node, header, f, $"The {header.Type} box at 0x{header.Offset:X} has version {version}, which is not read.");
            return;
        }

        int count = 1;
        bool isReserved = false;
        string? group = null;
        bool isCut = false;
        var entries = new List<StatedLevel>();
        try
        {
            if (version >= 1)
            {
                long at = f.Position;
                int packed = (int)f.Take(1);
                int type = version >= 2 ? packed >> 6 : 0;
                count = packed & 0x3F;
                if (version == 1)
                {
                    isReserved = packed >> 6 != 0;
                }
                else
                {
                    node.Add(Node.FromBits("Loudness Info Type", at, 0, 2, NodeValue.Integer(type), description: Explain.LoudnessInfoType, topic: Topics.SoundCheck));
                }

                node.Add(Node.FromBits("Entries", at, 2, 8, NodeValue.Integer(count, "entries", "entry"), description: Explain.LoudnessEntries, topic: Topics.SoundCheck));
                if (type != 0)
                {
                    long groupAt = f.Position;
                    int packedGroup = (int)f.Take(1);
                    bool isPreset = type == 3;
                    int id = packedGroup & (isPreset ? 0x1F : 0x7F);
                    isReserved |= packedGroup >> (isPreset ? 5 : 7) != 0;
                    group = isPreset ? $"group preset {id}" : $"group {id}";
                    node.Add(Node.FromBits(isPreset ? "Group Preset ID" : "Group ID", groupAt, isPreset ? 3 : 1, 8, NodeValue.Integer(id), description: isPreset ? Explain.LoudnessGroupPresetId : Explain.LoudnessGroupId));
                }
            }

            node.Value = NodeValue.Integer(count, "entries", "entry");
            for (int i = 0; i < count; i++)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
                LoudnessEntry(state, node, f, version, isAlbum, group, entries, ref isReserved);
            }

            if (f.Remaining > 0)
            {
                Node extra = node.Add(new Node("Extra Data", f.Position, f.Remaining, NodeValue.Integer(f.Remaining, "bytes")) { Description = Explain.LoudnessExtraData, Topic = Topics.SoundCheck });
                long bytes = f.Remaining;
                state.Findings.Add(Severity.Info, "mp4.loudness-box-extra-data", extra, times => times == 1
                    ? $"{Counts.Bytes(bytes)} at 0x{extra.Offset:X} {Counts.Agree(bytes, "follows", "follow")} the last entry of the {header.Type} box."
                    : $"{Counts.Number(times)} loudness boxes hold bytes after their last entry, first the {header.Type} box at 0x{header.Offset:X}.");
            }
        }
        catch (EndOfStreamException)
        {
            isCut = true;
        }

        if (isCut)
        {
            state.Findings.Add(Severity.Warning, "mp4.loudness-box-truncated", node, times => times == 1
                ? $"The entries of the {header.Type} box at 0x{header.Offset:X} end after the box; nothing is listed for the entry it cuts."
                : $"{Counts.Number(times)} loudness boxes end inside their entries, first the {header.Type} box at 0x{header.Offset:X}; nothing is listed for the entries they cut.");
        }

        if (isReserved)
        {
            state.Findings.Add(Severity.Warning, "mp4.loudness-reserved", node, times => times == 1
                ? $"The {header.Type} box at 0x{header.Offset:X} holds reserved bits that are not 0, a reserved method, method value, measurement system or reliability."
                : $"{Counts.Number(times)} loudness boxes hold reserved values, first the {header.Type} box at 0x{header.Offset:X}.");
        }

        if (group is null)
        {
            Stated(state, entries);
        }
    }

    private static void Unread(State state, Node node, BoxHeader header, BoxFields f, string message)
    {
        if (f.Remaining > 0)
        {
            node.Add(new Node("Data", f.Position, f.Remaining, NodeValue.Integer(f.Remaining, "bytes")) { Description = Explain.UnreadData });
        }

        state.Findings.Add(Severity.Info, "mp4.loudness-box-unread", node, times => times == 1 ? message : $"{Counts.Number(times)} loudness boxes are of a version that is not read, first the {header.Type} box at 0x{header.Offset:X}.");
    }

    // One entry: an EQ set ID from version 1, 3 reserved bits, the downmix ID (7), DRC set ID (6), sample peak (12), true peak (12), the true peak's measurement system and reliability (4 each), a
    // count, and per measurement its method and value (8 each), system and reliability (4 each). A cut entry shows the fields before the cut and lists no values.
    private static void LoudnessEntry(State state, Node box, BoxFields f, int version, bool isAlbum, string? group, List<StatedLevel> entries, ref bool isReserved)
    {
        long start = f.Position;
        bool isListed = !state.Findings.IsDetaching;
        var one = new List<Node>();
        NodeValue? ids = null;
        var found = new List<StatedLevel>();
        int? eqSet = null;
        try
        {
            if (version >= 1)
            {
                long at = f.Position;
                int packed = (int)f.Take(1);
                eqSet = packed & 0x3F;
                isReserved |= packed >> 6 != 0;
                one.Add(Node.FromBits("EQ Set ID", at, 2, 8, NodeValue.Integer(eqSet.Value), description: Explain.LoudnessEqSetId));
            }

            long idsAt = f.Position;
            int word = (int)f.Take(2);
            int downmix = (word >> 6) & 0x7F;
            int drcSet = word & 0x3F;
            isReserved |= word >> 13 != 0;
            one.Add(Node.FromBits("Downmix ID", idsAt, 3, 10, NodeValue.Integer(downmix), description: Explain.LoudnessDownmixId));
            one.Add(Node.FromBits("DRC Set ID", idsAt, 10, 16, NodeValue.Integer(drcSet), description: Explain.LoudnessDrcSetId));
            ids = $"DRC set {drcSet}, downmix {downmix}{(group is null ? string.Empty : $", {group}")}{(isAlbum ? ", album" : string.Empty)}";

            long peaks = f.Position;
            int levels = (int)f.Take(3);
            int samplePeak = levels >> 12;
            int truePeak = levels & 0xFFF;
            Node samplePeakNode = Node.FromBits("Sample Peak Level", peaks, 0, 12, PeakValue(samplePeak, "dBFS"), description: Explain.LoudnessSamplePeak);
            one.Add(samplePeakNode);
            Node truePeakNode = Node.FromBits("True Peak Level", peaks, 12, 24, PeakValue(truePeak, "dBTP"), description: Explain.LoudnessTruePeak);
            one.Add(truePeakNode);
            long systems = f.Position;
            int packedSystem = (int)f.Take(1);
            string system = LoudnessInfoTables.MeasurementSystemName(packedSystem >> 4);
            string reliability = LoudnessInfoTables.ReliabilityName(packedSystem & 0xF);
            isReserved |= packedSystem >> 4 > 6 || (packedSystem & 0xF) > 3;
            one.Add(Node.FromBits("True Peak Measurement System", systems, 0, 4, system, description: Explain.LoudnessMeasurementSystem));
            one.Add(Node.FromBits("True Peak Reliability", systems, 4, 8, reliability, description: Explain.LoudnessReliability));

            if (samplePeak != 0)
            {
                found.Add(Level(isAlbum, StatedQuantity.SamplePeak, StatedLevel.Hundredths(LoudnessInfoTables.PeakNumber(samplePeak)), "dBFS", "Sample Peak", state.Findings.Resolve(samplePeakNode), new LoudnessContext(drcSet, downmix, eqSet)));
            }

            if (truePeak != 0)
            {
                found.Add(Level(isAlbum, StatedQuantity.TruePeak, StatedLevel.Hundredths(LoudnessInfoTables.PeakNumber(truePeak)), "dBTP", "True Peak", state.Findings.Resolve(truePeakNode), new LoudnessContext(drcSet, downmix, eqSet, system, reliability)));
            }

            long countAt = f.Position;
            int measurements = (int)f.Take(1);
            one.Add(new Node("Measurements", countAt, 1, NodeValue.Integer(measurements, "measurements", "measurement")) { Description = Explain.LoudnessMeasurements });
            for (int i = 0; i < measurements; i++)
            {
                long at = f.Position;
                int method = (int)f.Take(1);
                long coded = (long)f.Take(1);
                int packed = (int)f.Take(1);
                string measured = LoudnessInfoTables.MeasurementSystemName(packed >> 4);
                string trust = LoudnessInfoTables.ReliabilityName(packed & 0xF);
                isReserved |= method > 9 || LoudnessInfoTables.IsReservedValue(method, coded) || packed >> 4 > 6 || (packed & 0xF) > 3;
                NodeValue value = method > 9 ? NodeValue.Integer(coded) : LoudnessInfoTables.MethodValue(method, coded);
                var measurement = new Node("LoudnessMeasurement", at, 3, value) { Description = Explain.LoudnessMeasurement };
                measurement.Add(new Node("Method Definition", at, 1, LoudnessInfoTables.MethodName(method)) { Description = Explain.LoudnessMethodDefinition });
                Node stored = measurement.Add(new Node("Method Value", at + 1, 1, value) { Description = Explain.LoudnessMethodValue });
                measurement.Add(Node.FromBits("Measurement System", at + 2, 0, 4, measured, description: Explain.LoudnessMeasurementSystem));
                measurement.Add(Node.FromBits("Reliability", at + 2, 4, 8, trust, description: Explain.LoudnessReliability));
                one.Add(measurement);
                if (LoudnessInfoTables.MeasurementQuantity(method) is { } quantity)
                {
                    found.Add(Level(isAlbum, quantity, StatedLevel.Hundredths(LoudnessInfoTables.MethodNumber(method, coded)), method == 6 ? "LU" : "LUFS", LoudnessInfoTables.MethodLabel(method), state.Findings.Resolve(stored),
                        new LoudnessContext(drcSet, downmix, eqSet, measured, trust)));
                }
            }

            entries.AddRange(found);
        }
        finally
        {
            if (isListed)
            {
                var entry = new Node("LoudnessInfo", start, f.Position - start, ids) { Description = group is not null ? Explain.LoudnessInfoGroup : isAlbum ? Explain.LoudnessInfoAlbum : Explain.LoudnessInfo, Topic = Topics.SoundCheck };
                foreach (Node field in one)
                {
                    entry.Add(field);
                }

                box.Add(entry);
            }
        }
    }

    private static NodeValue PeakValue(int coded, string unit) =>
        coded == 0 ? NodeValue.Text("0 (undefined)") : NodeValue.Decimal(StatedLevel.Shown(LoudnessInfoTables.PeakNumber(coded)), 2, unit);

    private static StatedLevel Level(bool isAlbum, StatedQuantity quantity, int value, string unit, string field, Node source, LoudnessContext context) =>
        StatedLevel.Single(quantity, value, unit, null, isAlbum ? StatedScope.Album : StatedScope.Track, field, LudtCarrier, source, Explain.StatedLudt) with { Context = context };

    // The entries of a box or item of a track are that track's streams', any other's are the file's; those of a moov box that is not the movie are no one's.
    private static void Stated(State state, List<StatedLevel> entries)
    {
        if (state.IsMovieIgnored)
        {
            return;
        }

        foreach (StatedLevel level in entries)
        {
            if (state.Track is { } track)
            {
                track.Stated.Add(level);
            }
            else
            {
                state.Context.AddStatedLevel(level with { IsFileLevel = true });
            }
        }
    }

    // Apple's iTunNORM: ten hexadecimal words, of which the seventh and eighth are the peak samples of the two channels on a 32768 scale (StatedLevelText); the higher is the entry.
    private static void ITunNorm(State state, Node value, byte[] bytes, long at)
    {
        string text = Encoding.Latin1.GetString(bytes);
        if (!StatedLevelText.TryITunNorm(text, out StatedLevelText.ITunNormWords words))
        {
            state.Findings.Add(Severity.Info, "mp4.itunnorm-invalid", value, times => times == 1
                ? "The iTunNORM item does not hold ten hexadecimal words, so nothing is listed for it."
                : $"{Counts.Number(times)} iTunNORM items do not hold ten hexadecimal words, so nothing is listed for them.");
            return;
        }

        var nodes = new Node[StatedLevelText.ITunNormWords.Count];
        for (int i = 0; i < nodes.Length; i++)
        {
            (int start, int length, long number) = words[i];
            nodes[i] = value.Add(new Node(StatedLevelText.ITunNormWordName(i), at + start, length, StatedLevelText.ITunNormWordValue(i, number)) { Description = StatedLevelText.ITunNormWordDescription(i), Topic = Topics.SoundCheck });
        }

        if (words.PeakWord is { } peak)
        {
            var entries = new List<StatedLevel> { StatedLevelText.ITunNormPeak(words, "MP4", state.Findings.Resolve(nodes[peak])) };
            Stated(state, entries);
        }
    }

    // The ReplayGain values of one track's or the file's freeform items, gathered until the boxes are read so that a reference loudness among them applies to all.
    private static StatedLevelText.ReplayGain ItemReplayGain(State state) =>
        state.Track is { } track ? track.ReplayGain ??= new("MP4") : state.FileReplayGain ??= new("MP4");

    private static void FinishReplayGain(State state)
    {
        foreach (Track? track in state.Tracks.Cast<Track?>().Append(null))
        {
            StatedLevelText.ReplayGain? replayGain = track is null ? state.FileReplayGain : track.ReplayGain;
            if (replayGain is null)
            {
                continue;
            }

            var list = new StatedLevelList();
            replayGain.AddTo(list);
            if (track is null)
            {
                foreach (StatedLevel level in list.Items)
                {
                    state.Context.AddStatedLevel(level with { IsFileLevel = true });
                }

                state.Context.OmitStatedLevels(list.Omitted);
            }
            else
            {
                foreach (StatedLevel level in list.Items)
                {
                    track.Stated.Add(level);
                }

                track.Stated.Omit(list.Omitted);
            }

            if (replayGain.InvalidCount > 0)
            {
                state.Findings.AddNow(Severity.Info, "mp4.replaygain-invalid", replayGain.InvalidMessage, replayGain.InvalidNode!());
            }
        }
    }
}
