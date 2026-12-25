using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// One frame of an MP3+V stream lost, cut or with its PlusV data broken, at every place (docs/design/damaged-units.md): every sample that is written and measured must be within
// 4 LSB of 16 bits of the undamaged stream's. The noise is replaced by one that repeats with every frame, since the positions shift with a lost frame, and every block starts
// the sines at phase 0; the levels and frequencies are what the blocks give.
public class PlusVDamageTests(ITestOutputHelper output)
{
    private const int Frame = 1152;
    private const double Bound = 4;

    public enum Fault { Zeroed, Cut, BrokenData, FailedChecksum, Unreadable }

    private sealed record Decoded(Dictionary<long, float[][]> Blocks, List<(long From, long To)> Unmeasured, List<(long Offset, long Length)> Frames, List<(long Offset, long End)> Data);

    private sealed class Recording(IDecoder real, List<(long From, long To)> withheld) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput, context.AddWork,
            () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                withheld.Add((position, position + samples));
                context.WithholdFromMeasurements(position, samples, reason);
            }));
    }

    private static Decoded Decode(byte[] file)
    {
        var sink = new VorbisStreams.RecordingSink();
        var withheld = new List<(long, long)>();
        var decoder = new PlusVDecoder
        {
            ForComparison = true,
            NoiseSource = (position, into) =>
            {
                for (int b = 0; b < into.Length; b++)
                {
                    for (int i = 0; i < into[b].Length; i++)
                    {
                        into[b][i] = 0.25 * PlusVKernels.Noise((((position + i) % PlusVSynthesis.FrameSamples) * into.Length) + b);
                    }
                }
            },
        };
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d is PlusVDecoder ? new Recording(decoder, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        Report report = analyzer.Analyze("damaged.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        Node audio = report.Root.Children.First(n => n.Name == "MPEG Audio");
        List<(long, long)> frames = [.. audio.Children.Where(n => n.Name == "Frame").Select(n => (n.Offset, n.Length))];
        Node? list = audio.Children.FirstOrDefault(n => n.Name == "PlusV Frames");
        List<(long, long)> data = list is null ? [] : [.. list.Children.Select(n => (n.Offset, n.Offset + n.Length))];
        return new Decoded(sink.Blocks.ToDictionary(b => b.Position, b => b.Channels), withheld, frames, data);
    }

    // big_values of the first granule's first channel set to 511, more than a granule holds (ISO/IEC 11172-3 2.4.2.7).
    private static void SetBigValues(byte[] file, int frame)
    {
        bool isMono = (file[frame + 3] & 0xC0) == 0xC0;
        int side = frame + 4 + ((file[frame + 1] & 1) == 0 ? 2 : 0);
        bool isMpeg1 = (file[frame + 1] & 0x08) != 0;
        // main_data_begin, private_bits and MPEG-1's scfsi, then part2_3_length (13818-3 2.4.1.7 for MPEG-2).
        int start = (isMpeg1 ? 9 + (isMono ? 5 + 4 : 3 + 8) : 8 + (isMono ? 1 : 2)) + 12;
        for (int bit = start; bit < start + 9; bit++)
        {
            file[side + (bit / 8)] |= (byte)(0x80 >> (bit % 8));
        }
    }

    [Theory]
    [InlineData("handbuilt-plusv-mixed-channels", Fault.Zeroed)]
    [InlineData("handbuilt-plusv-mixed-channels", Fault.Cut)]
    [InlineData("handbuilt-plusv-mixed-channels", Fault.FailedChecksum)]
    [InlineData("external-plusv-44k-stereo-cbr64", Fault.Zeroed)]
    [InlineData("external-plusv-44k-stereo-cbr64", Fault.Cut)]
    [InlineData("external-plusv-44k-stereo-cbr64", Fault.BrokenData)]
    [InlineData("external-plusv-32k-stereo-cbr56", Fault.Zeroed)]
    [InlineData("external-plusv-32k-stereo-cbr56", Fault.Cut)]
    [InlineData("external-plusv-32k-stereo-cbr56", Fault.BrokenData)]
    [InlineData("external-plusv-44k-full-rate", Fault.Zeroed)]
    [InlineData("external-plusv-44k-full-rate", Fault.Cut)]
    [InlineData("external-plusv-44k-full-rate", Fault.BrokenData)]
    [InlineData("external-plusv-44k-stereo-cbr128", Fault.Zeroed)]
    [InlineData("external-plusv-44k-mono-cbr48", Fault.Cut)]
    [InlineData("external-plusv-44k-sines-cbr64", Fault.Zeroed)]
    [InlineData("external-plusv-44k-bursts-cbr64", Fault.Cut)]
    [InlineData("external-plusv-44k-full-rate", Fault.Unreadable)]
    [InlineData("external-plusv-44k-stereo-cbr64", Fault.Unreadable)]
    [InlineData("external-plusv-44k-mono-cbr48", Fault.Unreadable)]
    [InlineData("external-plusv-32k-stereo-cbr56", Fault.Unreadable)]
    public void Every_measured_sample_of_a_damaged_stream_is_the_undamaged_ones(string name, Fault fault)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3v/" + name + ".mp3"));
        Decoded intact = Decode(file);
        var misses = new List<string>();
        long measured = 0;
        // A frame that stays a frame and does not decode can be the first one, which the other faults would take out of the stream.
        for (int k = fault == Fault.Unreadable ? 0 : 1; k < intact.Frames.Count - 1; k++)
        {
            (long offset, long length) = intact.Frames[k];
            byte[] damaged;
            long removed = 0;
            switch (fault)
            {
                case Fault.Zeroed:
                    damaged = [.. file];
                    Array.Clear(damaged, (int)offset, (int)length);
                    break;
                case Fault.Cut:
                    removed = length / 2;
                    damaged = [.. file[..(int)(offset + length - removed)], .. file[(int)(offset + length)..]];
                    break;
                case Fault.Unreadable:
                    damaged = [.. file];
                    SetBigValues(damaged, (int)offset);
                    break;
                case Fault.FailedChecksum:
                    damaged = [.. file];
                    damaged[offset + 4] ^= 1;
                    break;
                default:
                    if (k >= intact.Data.Count)
                    {
                        continue;
                    }

                    // The sync word broken, or a lean block's counter made 3.
                    damaged = [.. file];
                    damaged[intact.Data[k].Offset] |= 0xC0;
                    damaged[intact.Data[k].Offset] ^= 0x10;
                    break;
            }

            Decoded actual = Decode(damaged);
            // Where the frames before the damage are too few to be found, the stream starts after it and is another stream: its first frame may be a mono one.
            if (actual.Frames[0].Offset != 0)
            {
                continue;
            }

            for (int j = 0; j < actual.Frames.Count; j++)
            {
                long position = (long)j * Frame;
                long at = actual.Frames[j].Offset;
                int i = intact.Frames.FindIndex(f => f.Offset == (at < offset + length - removed ? at : at + removed));
                if (i < 0 || !actual.Blocks.TryGetValue(position, out float[][]? got) || !intact.Blocks.TryGetValue((long)i * Frame, out float[][]? want))
                {
                    continue;
                }

                double largest = 0;
                int first = -1, last = 0;
                var channels = new HashSet<int>();
                for (int n = 0; n < Frame; n++)
                {
                    if (actual.Unmeasured.Any(u => position + n >= u.From && position + n < u.To))
                    {
                        continue;
                    }

                    measured++;
                    for (int c = 0; c < got.Length; c++)
                    {
                        double d = Math.Abs(got[c][n] - want[c][n]) * 32768.0;
                        largest = Math.Max(largest, d);
                        if (d > Bound)
                        {
                            first = first < 0 ? n : first;
                            last = n;
                            channels.Add(c);
                        }
                    }
                }

                if (largest > Bound)
                {
                    misses.Add($"frame {k} damaged: frame {i} differs by {largest:F0} LSB at {first}-{last} channels {string.Join(',', channels)}");
                }
            }
        }

        output.WriteLine($"{measured} samples measured");
        Assert.True(measured > 0);
        Assert.True(misses.Count == 0, $"{misses.Count} misses: " + string.Join("; ", misses.Take(12)));
    }
}
