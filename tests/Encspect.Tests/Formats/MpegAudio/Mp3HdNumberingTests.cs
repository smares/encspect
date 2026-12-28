using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The numbering of mp3HD's MP3 frames on made-up sums alone (docs/design/mp3hd.md, section 11): frames are removed and repeated, and every unit that is proven
// must have the frame's true number. Original frame i goes with lossless frame i - 1; the first has none.
public class Mp3HdNumberingTests
{
    private const int Originals = 300;

    [Theory]
    // Random sums: all but the frames around a change are proven.
    [InlineData(0, 3, 20)]
    // Sums that repeat: a shift by the period meets every check, so only the stretches at the known ends could be told, and nothing wrong is.
    [InlineData(1, 3, null)]
    [InlineData(2, 3, null)]
    [InlineData(12, 3, null)]
    [InlineData(40, 3, null)]
    public void What_is_proven_has_its_true_number(int period, int faults, int? lostPerFault)
    {
        var random = new Random(period + 1);
        for (int run = 0; run < 100; run++)
        {
            uint[] sums = Sums(random, period);
            List<int> file = Enumerable.Range(0, Originals).ToList();
            for (int fault = 0; fault < faults; fault++)
            {
                int at = 1 + random.Next(file.Count - 90);
                // Up to the window on either side of the present number: a larger change is found only where it is the only one.
                int count = 1 + random.Next(8);
                if (random.Next(2) == 0)
                {
                    file.RemoveRange(at, count);
                }
                else
                {
                    file.InsertRange(at + count, file.GetRange(at, count));
                }
            }

            // Changes that leave the number of frames as it was, in sums that repeat, fail no check: what the design says can still pass.
            if (period > 0 && file.Count == Originals)
            {
                continue;
            }

            (int?[] offsets, bool[]? proven) = Number(sums, file);

            if (proven is null)
            {
                Assert.All(Enumerable.Range(0, file.Count), j => Assert.Equal(file[j], j + offsets[j]));
                continue;
            }

            Assert.All(Enumerable.Range(0, file.Count).Where(j => proven[j]), j => Assert.Equal(file[j], j + offsets[j]));
            Assert.True(lostPerFault is null || proven.Count(p => p) >= file.Count - (faults * lostPerFault), $"run {run}: {proven.Count(p => p)} of {file.Count}");
        }
    }

    // One change far beyond the window around the present number is found beside the last one, and two that leave the sizes as they were are both followed.
    [Theory]
    [InlineData(30, 0)]
    [InlineData(1, 1)]
    public void Numbers_far_off_and_two_changes_are_found(int removed, int repeated)
    {
        uint[] sums = Sums(new Random(7), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(100, removed);
        if (repeated > 0)
        {
            file.InsertRange(200, file.GetRange(200 - repeated, repeated));
        }

        (int?[] offsets, bool[]? proven) = Number(sums, file);

        Assert.NotNull(proven);
        Assert.Equal(removed, offsets[100]);
        Assert.Equal(removed - repeated, offsets[^1]);
        Assert.All(Enumerable.Range(0, file.Count).Where(j => proven[j]), j => Assert.Equal(file[j], j + offsets[j]));
        Assert.True(proven.Count(p => p) > file.Count - 30);
    }

    // Each change is found beside the number before it: the fourth and the second lie further than the window from both the stream's start and its end.
    [Fact]
    public void A_change_is_found_near_the_present_number()
    {
        uint[] sums = Sums(new Random(11), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        for (int at = 60; at <= 180; at += 40)
        {
            file.RemoveRange(at, 8);
        }

        (int?[] offsets, _) = Number(sums, file);

        Assert.All(Enumerable.Range(0, file.Count).Where(j => j is < 58 or >= 62 and < 98 or >= 102 and < 138 or >= 182), j => Assert.Equal(file[j], j + offsets[j]));
    }

    // After lost bytes the table or the distance may give a number far from the present one and from the last: it is a candidate too.
    [Fact]
    public void A_proposed_number_is_a_candidate()
    {
        uint[] sums = Sums(new Random(12), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(50, 30);
        file.RemoveRange(150, 30);
        Mp3HdUnitFrame[] frames = Frames(sums, file);
        frames[50] = frames[50] with { FollowsGap = true };
        for (int j = 50; j < frames.Length; j++)
        {
            frames[j] = frames[j] with { Proposed = 30 };
        }

        (int?[] offsets, _, _, _) = Mp3HdNumbering.Run(frames, Lossless(sums), 60, isFirstKnown: true, needsProof: true, CancellationToken.None);

        Assert.All(Enumerable.Range(52, 90), j => Assert.Equal(30, offsets[j]));
    }

    // The frames between a damaged one and a removed one keep the number before: the new one starts where its checks hold.
    [Fact]
    public void Frames_before_the_new_numbers_keep_the_old_one()
    {
        uint[] sums = Sums(new Random(13), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(106, 1);
        Mp3HdUnitFrame[] frames = Damaged(Frames(sums, file), 104);

        (int?[] offsets, bool[]? proven, _, _) = Mp3HdNumbering.Run(frames, Lossless(sums), 1, isFirstKnown: true, needsProof: true, CancellationToken.None);

        // One good frame between them is half of a proof of the old number, which the search therefore does not choose before the new one.
        Assert.All(Enumerable.Range(104, 2), j => Assert.Equal(0, offsets[j]));
        Assert.True(proven![101]);
    }

    // A failed check ends a proof: the frames beside it are proven only by 32 bits of their own.
    [Fact]
    public void A_proof_starts_over_after_a_failed_check()
    {
        uint[] sums = Sums(new Random(14), 0);
        Mp3HdUnitFrame[] frames = Damaged(Frames(sums, Enumerable.Range(0, Originals).ToList()), 50, 100);

        (_, bool[]? proven, _, _) = Mp3HdNumbering.Run(frames, Lossless(sums), 0, isFirstKnown: true, needsProof: true, CancellationToken.None);

        // Two granules of 8 bits are half of a proof.
        Assert.False(proven![99]);
        Assert.False(proven[101]);
        Assert.True(proven[97] && proven[103]);
    }

    // So does a search: a new number needs 32 bits without a failed check between, not 16 here and 16 there.
    [Fact]
    public void A_search_starts_over_after_a_failed_check()
    {
        uint[] sums = Sums(new Random(15), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(100, 1);
        Mp3HdUnitFrame[] frames = Damaged(Frames(sums, file), Enumerable.Range(0, 99).Select(i => 101 + (2 * i)).ToArray());

        (int?[] offsets, _, _, _) = Mp3HdNumbering.Run(frames, Lossless(sums), 1, isFirstKnown: true, needsProof: true, CancellationToken.None);

        Assert.All(offsets, o => Assert.Equal(0, o));
    }

    // Without the information frame and a last number, the first frames are proven by their checks alone: the first has none, so two need more.
    [Fact]
    public void The_first_number_is_not_known_without_the_information_frame()
    {
        uint[] sums = Sums(new Random(16), 0);

        (_, bool[]? proven, _, _) = Mp3HdNumbering.Run(Frames(sums, Enumerable.Range(0, Originals).ToList()), Lossless(sums), null, isFirstKnown: false,
            needsProof: true, CancellationToken.None);

        Assert.False(proven![0]);
        Assert.False(proven[1]);
        Assert.True(proven[10]);
    }

    // A stretch whose checks hold under the number of another stretch or the last one as well is not proven, however far off that number is.
    [Theory]
    [InlineData(100, false)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    public void Numbers_of_other_stretches_are_rivals(int later, bool hasThird)
    {
        // The first 30 frames are the same as those later by the offset of the next stretch or of the last one.
        uint[] sums = Sums(new Random(17), 0);
        sums.AsSpan(0, 60).CopyTo(sums.AsSpan(2 * later));
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(30, 100);
        if (hasThird)
        {
            file.RemoveRange(100, 1);
        }

        (int?[] offsets, bool[]? proven) = Number(sums, file);

        Assert.Equal(100, offsets[40]);
        Assert.DoesNotContain(true, proven![..30]);
    }

    [Fact]
    public void The_number_of_the_stretch_before_is_a_rival()
    {
        // After a damaged frame, the frames of the second stretch are the same as those 100 earlier, which the number of the first stretch pairs them with.
        uint[] sums = Sums(new Random(18), 0);
        sums.AsSpan(2 * 61, 2 * 39).CopyTo(sums.AsSpan(2 * 161));
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(30, 100);
        Mp3HdUnitFrame[] frames = Damaged(Frames(sums, file), 60);

        (int?[] offsets, bool[]? proven, _, _) = Mp3HdNumbering.Run(frames, Lossless(sums), 100, isFirstKnown: true, needsProof: true, CancellationToken.None);

        Assert.Equal(100, offsets[70]);
        Assert.DoesNotContain(true, proven![61..99]);
    }

    // A frame alone between lost bytes keeps the number that the distance gives it, here a wrong one, which is no ground to count the next change from.
    [Fact]
    public void A_change_is_counted_from_the_last_number_that_the_checks_confirmed()
    {
        uint[] sums = Sums(new Random(19), 0);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(100, 1);
        Mp3HdUnitFrame[] frames = Frames(sums, file);
        for (int j = 50; j < frames.Length; j++)
        {
            frames[j] = frames[j] with { Proposed = 7, FollowsGap = j is 50 or 51 };
        }

        Mp3HdNumbering.Outcome found = Mp3HdNumbering.Run(frames, Lossless(sums), 1, isFirstKnown: true, needsProof: true, CancellationToken.None);

        Assert.Equal(7, found.Offsets[50]);
        Assert.Equal((101, 1), found.Change);
        Assert.Equal(1, found.Changes);
    }

    // Where the reading of the lossless frames ended early, a number past the last one is not told apart: in sums that repeat, frames lost over a gap would
    // otherwise be numbered a period too low and proven, as only the lossless frames that are not there could tell.
    [Fact]
    public void Past_a_list_that_ended_early_nothing_is_proven_wrong()
    {
        // A period beyond the rivals on either side of a number: only the last number tells them apart.
        const int period = 80;
        uint[] sums = Sums(new Random(20), period);
        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(2, period);
        Mp3HdUnitFrame[] frames = Frames(sums, file);
        frames[2] = frames[2] with { FollowsGap = true };
        ChunkedList<Mp3HdFrame> lossless = Lossless(sums, 188);

        Mp3HdNumbering.Outcome found = Mp3HdNumbering.Run(frames, lossless, period, isFirstKnown: true, needsProof: true, CancellationToken.None,
            isListShort: true);

        // Under the number of the start, the frames from 109 on are as good as under their own, whose lossless frames are not there.
        Assert.All(Enumerable.Range(2, 180).Where(j => found.Proven![j]), j => Assert.Equal(file[j], j + found.Offsets[j]));
    }

    // Past the end of a short list nothing is compared, so that a change hidden there, which cancels an earlier one, must not be proven from the end.
    [Fact]
    public void The_last_number_anchors_nothing_past_a_list_that_ended_early()
    {
        const int period = 13;
        var random = new Random(21);
        uint[] sums = Sums(random, period);
        // Sums that do not repeat, which prove the number after the first gap from the start.
        for (int i = 2 * 30; i < 2 * 60; i++)
        {
            sums[i] = (uint)random.NextInt64();
        }

        List<int> file = Enumerable.Range(0, Originals).ToList();
        file.RemoveRange(2, period + 2);
        file.InsertRange(130 + period, file.GetRange(130, period));
        file.RemoveRange(250, period);
        Mp3HdUnitFrame[] frames = Frames(sums, file);
        frames[2] = frames[2] with { FollowsGap = true };

        Mp3HdNumbering.Outcome found = Mp3HdNumbering.Run(frames, Lossless(sums, 188), Originals - file.Count, isFirstKnown: true, needsProof: true,
            CancellationToken.None, isListShort: true);

        Assert.All(Enumerable.Range(0, file.Count).Where(j => found.Proven![j] && j + found.Offsets[j]!.Value <= 188),
            j => Assert.Equal(file[j], j + found.Offsets[j]));
    }

    // Digital silence is the same beside every silent MP3 frame: it is proven without a check that could tell.
    [Fact]
    public void Silence_needs_no_proof()
    {
        var lossless = new ChunkedList<Mp3HdFrame>();
        var granule = new Mp3HdGranule(0, 0, 0, 0, 8, 0, Mp3HdCheck.NotCompared, IsResidualZero: true);
        for (int i = 1; i < 50; i++)
        {
            lossless.Add(new Mp3HdFrame(0, 0, granule, granule, 2));
        }

        var frames = new Mp3HdUnitFrame[49];
        Array.Fill(frames, new Mp3HdUnitFrame(false, true, 0, 0, false, false, 0));

        (_, bool[]? proven, _, _) = Mp3HdNumbering.Run(frames, lossless, last: 1, isFirstKnown: false, needsProof: true, CancellationToken.None);

        // The first MP3 frame gives no output and has no lossless frame.
        Assert.All(proven!.Skip(1), Assert.True);
    }

    // The last frame's number comes from the sample count: mp3HD encoder 1.5.0 writes 2 + (samples + 1,201) / 1,152 MP3 frames, the information frame included.
    [Fact]
    public void Every_encode_has_the_frames_that_its_sample_count_gives()
    {
        string folder = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd");
        string[] encodes = Directory.GetFiles(folder, "external-*.mp3");
        Assert.NotEmpty(encodes);
        Assert.All(encodes, path =>
        {
            Report report = Analyzer.CreateDefault().Analyze(path, File.OpenRead(path));
            long samples = Nodes(report.Root, "Sample Count").First().Value!.AsInteger()!.Value;
            int frames = Nodes(report.Root, "MPEG Audio").SelectMany(n => n.Children).Count(n => n.Name == "Frame");

            Assert.Equal(2 + ((samples + 1201) / 1152), frames);
        });
    }

    private static IEnumerable<Node> Nodes(Node node, string name) =>
        (node.Name == name ? [node] : Enumerable.Empty<Node>()).Concat(node.Children.SelectMany(c => Nodes(c, name)));

    // The sums of each original frame's two granules; with a period they repeat.
    private static uint[] Sums(Random random, int period)
    {
        var sums = new uint[2 * Originals];
        for (int i = 0; i < sums.Length; i++)
        {
            sums[i] = period > 0 && i >= 2 * period ? sums[i - (2 * period)] : (uint)random.NextInt64();
        }

        return sums;
    }

    // Lossless frames whose checks of 8 bits hold beside their own MP3 frames.
    private static ChunkedList<Mp3HdFrame> Lossless(uint[] sums, int count = Originals - 1)
    {
        var lossless = new ChunkedList<Mp3HdFrame>();
        for (int i = 1; i <= count; i++)
        {
            lossless.Add(new Mp3HdFrame(0, 0, Granule(sums[2 * i]), Granule(sums[(2 * i) + 1]), 2));
        }

        return lossless;
    }

    // The MP3 frames of a file, by their original numbers.
    private static Mp3HdUnitFrame[] Frames(uint[] sums, List<int> file) =>
        file.Select(i => new Mp3HdUnitFrame(false, true, sums[2 * i], sums[(2 * i) + 1], true, true, 0)).ToArray();

    // Wrong lines in the frames at these places.
    private static Mp3HdUnitFrame[] Damaged(Mp3HdUnitFrame[] frames, params int[] places)
    {
        foreach (int place in places)
        {
            frames[place] = frames[place] with { Sum0 = frames[place].Sum0 + 1, Sum1 = frames[place].Sum1 + 1 };
        }

        return frames;
    }

    private static (int?[] Offsets, bool[]? Proven) Number(uint[] sums, List<int> file)
    {
        (int?[] offsets, bool[]? proven, _, _) = Mp3HdNumbering.Run(Frames(sums, file), Lossless(sums), Originals - file.Count, isFirstKnown: true,
            needsProof: file.Count != Originals, CancellationToken.None);
        return (offsets, proven);
    }

    private static Mp3HdGranule Granule(uint sum) => new(0, 0, 0, (ushort)(sum & 0xFF), 8, 0, Mp3HdCheck.Holds);
}
