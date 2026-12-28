using System.Collections;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// What the numbering of mp3HD's MP3 frames takes from the stream, and what it gives the reading of the lossless frames (Mp3HdNumbering).
public sealed partial class MpegAudioParser
{
    // The delay that the MP3's Original File Length block states. mp3HD encoder 1.5.0 writes 2 + (samples + delay) / 1,152 MP3 frames, the information frame
    // included, rounded down.
    private const long Mp3HdEncoderDelay = 1201;

    // Audio is each MP3 frame at its number, -1 where the frame of a number is lost. Proven is set where numbers must be proven, per number. FrameCount is the
    // number of frames the stream had where the sample count gives it. Change is the first number at which a search found the frames to be numbered anew, and by
    // how much the offset changed there, Changes how many such places there are.
    private sealed record Mp3HdNumbers(List<int> Audio, BitArray? Proven, long? FrameCount, (int Unit, int By)? Change, int Changes);

    // Null where nothing calls for the numbering: no check fails, no bytes are lost between the frames and the sizes fit.
    private static Mp3HdNumbers? NumberMp3HdFrames(StreamState state, int first, Mp3HdData data, bool isSizeOff, List<int> proposal, ChunkedList<Mp3HdFrame> lossless)
    {
        var files = new List<(int Index, bool FollowsGap)>(StreamAudioFrames(state, first));
        bool hasFailed = false;
        for (int i = 0; i < lossless.Count && !hasFailed; i++)
        {
            hasFailed = !lossless[i].IsLost && lossless[i].HasCheck(Mp3HdCheck.Fails);
        }

        if (!isSizeOff && !hasFailed && !files.Exists(f => f.FollowsGap))
        {
            return null;
        }

        int? last = !isSizeOff ? 0
            : data.SampleCount is { } samples and > 0 && samples < int.MaxValue ? (int)(1 + ((samples + Mp3HdEncoderDelay) / SamplesPerMp3HdFrame)) - files.Count
            : null;
        bool isFirstKnown = state.Build.Frames[first].IsVbrHeader || last == 0;
        Mp3HdUnitFrame[] frames = UnitFrames(state, first, files, proposal);
        (int?[] offsets, bool[] isFollowed, bool[]? proven) = Mp3HdNumbering.Run(frames, lossless, last, isFirstKnown, isSizeOff, state.Context!.CancellationToken);
        return AtNumbers(frames, files, offsets, isFollowed, proven, isSizeOff && last is { } known ? (long)known + files.Count : null);
    }

    private static Mp3HdUnitFrame[] UnitFrames(StreamState state, int first, List<(int Index, bool FollowsGap)> files, List<int> proposal)
    {
        var frames = new Mp3HdUnitFrame[files.Count];
        var mp3 = new Mp3HdMp3Frames(state, files.ConvertAll(f => f.Index), state.Build.Frames[first].Parsed.IsMono ? 1 : 2);
        int u = 0;
        for (int j = 0; j < frames.Length; j++)
        {
            state.Context!.CancellationToken.ThrowIfCancellationRequested();
            bool isComputed = mp3.TryCompute(j) && !mp3.IsDamaged;

            // The proposal holds the frames it places in file order.
            while (u < proposal.Count && proposal[u] < files[j].Index)
            {
                u++;
            }

            int? proposed = u < proposal.Count && proposal[u] == files[j].Index ? u - j : null;
            Mp3HdFrameLines lines = mp3.Result;
            frames[j] = new(files[j].FollowsGap, isComputed, lines.Sums[0], lines.Sums[1], lines.HasLines[0], lines.HasLines[1], proposed);
        }

        return frames;
    }

    // Each frame at its number: numbers left out get none, and a number given twice keeps its first frame.
    private static Mp3HdNumbers AtNumbers(Mp3HdUnitFrame[] frames, List<(int Index, bool FollowsGap)> files, int?[] offsets, bool[] isFollowed, bool[]? proven,
        long? frameCount)
    {
        var audio = new List<int>();
        var units = new List<bool>();
        int lastNumbered = Array.FindLastIndex(offsets, o => o is not null);
        (int Unit, int By)? change = null;
        int changes = 0;
        int present = 0;
        for (int j = 0; j < files.Count; j++)
        {
            if (offsets[j] is not { } offset || j + offset < 0)
            {
                // Lost frames behind the last numbered one still count.
                if (j > lastNumbered)
                {
                    audio.Add(-1);
                    units.Add(false);
                }

                continue;
            }

            int u = j + offset;
            // A number that only the table or the distance gives is no finding, and neither is one of theirs that the checks confirm.
            if (isFollowed[j] && offset != present)
            {
                if (offset != frames[j].Proposed)
                {
                    change ??= (u, offset - present);
                    changes++;
                }

                present = offset;
            }

            if (u < audio.Count)
            {
                continue;
            }

            while (audio.Count < u)
            {
                audio.Add(-1);
                units.Add(false);
            }

            audio.Add(files[j].Index);
            units.Add(proven?[j] ?? true);
        }

        return new(audio, proven is null ? null : new BitArray(units.ToArray()), frameCount, change, changes);
    }
}
