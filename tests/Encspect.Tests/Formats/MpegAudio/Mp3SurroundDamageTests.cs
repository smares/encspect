using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// What MP3 Surround measures after damage (docs/design/mp3-surround.md, "Damage and withheld samples"): every measured sample is within 4 LSB of 16 bits of the
// undamaged decode's, and measuring resumes.
public class Mp3SurroundDamageTests(ITestOutputHelper output)
{
    private const string Folder = "mpeg-audio/mp3-surround/";
    private const int Frame = 1152;

    public enum Fault { Element, ElementThree, Zeroed, ZeroedThree, Start }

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

    private static (Dictionary<long, float[]> Measured, List<(long Offset, long Length)> Frames) Decode(byte[] file)
    {
        var sink = new VorbisStreams.RecordingSink();
        var withheld = new List<(long From, long To)>();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d is SurroundDecoder ? new Recording(d, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        Report report = analyzer.Analyze("damaged.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        var measured = new Dictionary<long, float[]>();
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int n = 0; n < channels[0].Length; n++)
            {
                measured[position + n] = [.. channels.Select(c => c[n])];
            }
        }

        foreach ((long from, long to) in withheld)
        {
            for (long at = from; at < to; at++)
            {
                measured.Remove(at);
            }
        }

        Node audio = report.Root.Children.First(n => n.Name == "MPEG Audio");
        return (measured, [.. audio.Children.Where(n => n.Name == "Frame").Select(n => (n.Offset, n.Length))]);
    }

    // The offset of the element's marker in the frame: 0xCF and 3 in the next four bits.
    private static int Element(byte[] file, (long Offset, long Length) frame)
    {
        for (int at = (int)frame.Offset + 36; at < frame.Offset + frame.Length - 1; at++)
        {
            if (file[at] == 0xCF && file[at + 1] >> 4 == 3)
            {
                return at;
            }
        }

        return -1;
    }

    [Theory]
    [InlineData("external-fhg-moving-voices", Fault.Element)]
    [InlineData("external-fhg-moving-voices", Fault.ElementThree)]
    [InlineData("external-fhg-moving-voices", Fault.Zeroed)]
    [InlineData("external-fhg-moving-voices", Fault.ZeroedThree)]
    [InlineData("external-fhg-moving-voices", Fault.Start)]
    [InlineData("external-fhg-channels-in-turn", Fault.Element)]
    [InlineData("external-fhg-channels-in-turn", Fault.Zeroed)]
    [InlineData("external-fhg-channels-in-turn", Fault.Start)]
    [InlineData("external-fhg-noise-bursts", Fault.Element)]
    [InlineData("external-fhg-noise-bursts", Fault.ZeroedThree)]
    [InlineData("external-fhg-coherence-pairs", Fault.Element)]
    [InlineData("external-fhg-coherence-pairs", Fault.Zeroed)]
    [InlineData("external-fhg-quiet-tones", Fault.Element)]
    [InlineData("external-fhg-quiet-tones", Fault.Zeroed)]
    [InlineData("external-fhg-lfe-sweep", Fault.ElementThree)]
    [InlineData("external-fhg-lfe-sweep", Fault.ZeroedThree)]
    public void What_is_measured_after_damage_is_the_undamaged_decode(string name, Fault fault)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(original);
        byte[] damaged = [.. original];
        int at = frames.Count / 3;
        long start = 0;
        switch (fault)
        {
            case Fault.Element or Fault.ElementThree:
                for (int f = at; f < at + (fault == Fault.Element ? 1 : 3); f++)
                {
                    int element = Element(original, frames[f]);
                    Assert.True(element >= 0);
                    damaged[element + 6] ^= 0x10;
                }

                break;
            case Fault.Zeroed or Fault.ZeroedThree:
                for (int f = at; f < at + (fault == Fault.Zeroed ? 1 : 3); f++)
                {
                    damaged.AsSpan((int)frames[f].Offset, (int)frames[f].Length).Clear();
                }

                break;
            case Fault.Start:
                start = frames[at].Offset;
                damaged = damaged[(int)start..];
                break;
        }

        // Each frame of the damaged file is compared with the one of the same bytes: a lost frame takes no positions.
        (Dictionary<long, float[]> measured, List<(long Offset, long Length)> found) = Decode(damaged);
        float worst = 0;
        int compared = 0;
        foreach ((long position, float[] samples) in measured)
        {
            int i = frames.FindIndex(frame => frame.Offset == found[(int)(position / Frame)].Offset + start);
            if (i >= 0 && reference.TryGetValue((i * Frame) + (position % Frame), out float[]? undamaged))
            {
                compared++;
                for (int c = 0; c < samples.Length; c++)
                {
                    worst = Math.Max(worst, Math.Abs(samples[c] - undamaged[c]));
                }
            }
        }

        int lost = fault == Fault.Start ? at * Frame : 0;
        output.WriteLine($"{name} {fault}: {compared} of {reference.Count - lost} compared, worst {worst * 32768:F2} LSB");
        Assert.InRange(worst, 0f, 4f / 32768);
        Assert.True(compared > (reference.Count - lost) / (fault == Fault.Start ? 10 : 3), $"{compared} of {reference.Count - lost}");
    }
}
