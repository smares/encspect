using Encspect.Core;

namespace Encspect.Formats.Asf;

// What the replaygain_* attributes state (docs/design/stated-gain.md): those for stream number 0, the whole file, go to every audio stream and those
// that name a stream (Metadata and Metadata Library Objects, sections 4.7 and 4.8) to that stream.
public sealed partial class AsfParser
{
    private sealed record StatedIndex(Dictionary<int, StatedLevelList> Streams);

    // Lists the entries of every attribute set and reports the values that could not be read, whether or not a stream takes them.
    private static StatedIndex? IndexStated(State state)
    {
        if (state.ReplayGain.Count == 0)
        {
            return null;
        }

        var index = new StatedIndex([]);
        foreach ((int number, StatedLevelText.ReplayGain replayGain) in state.ReplayGain)
        {
            var list = new StatedLevelList();
            replayGain.AddTo(list);
            index.Streams.Add(number, list);
            if (replayGain.InvalidCount > 0)
            {
                // One finding however many stream numbers the attributes name.
                string message = replayGain.InvalidMessage;
                state.Findings.Add(Severity.Info, "asf.replaygain-invalid", replayGain.InvalidNode!(), count =>
                    count == 1 ? message : $"{message} {Counts.Number(count - 1)} more {(count == 2 ? "stream number's attributes hold" : "stream numbers' attributes hold")} such values.");
            }
        }

        return index;
    }

    // The stream's own entries, those the attributes give its number, then those for the whole file.
    private static void AttachStated(State state, StreamEntry entry, StatedIndex stated, int from)
    {
        for (int i = from; i < state.Context.Streams.Count; i++)
        {
            StreamInfo stream = state.Context.Streams[i];
            var list = new StatedLevelList();
            int omitted = stream.StatedLevelsOmitted;
            foreach (StatedLevel level in stream.StatedLevels)
            {
                list.Add(level);
            }

            foreach (int number in entry.Number == 0 ? [0] : new[] { entry.Number, 0 })
            {
                if (stated.Streams.TryGetValue(number, out StatedLevelList? own))
                {
                    omitted += own.Omitted;
                    foreach (StatedLevel level in own.Items)
                    {
                        list.Add(number == 0 ? level with { IsFileLevel = true } : level);
                    }
                }
            }

            state.Context.UpdateStream(stream, stream with { StatedLevels = [.. list.Items], StatedLevelsOmitted = omitted + list.Omitted });
        }
    }
}
