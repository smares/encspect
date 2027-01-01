using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// applyCrossfade (ISO/IEC 23003-3 7.18.3.3): at a change of configuration whose audio pre-roll element sets it, the first 128 samples of the new decoder are faded in from what the old one gives for a
// silent unit. The reference values are the first samples of the same files from Fraunhofer's FDK AAC decoder (2.0.2, the built library as a black box, its limiter and loudness normalization off), 16 bits.
public class UsacCrossfadeTests
{
    private static readonly int[] Positions = [0, 8, 16, 32, 48, 64, 80, 96, 112, 120, 127];

    [Fact]
    public void TheWindowFadesLinearlyFromTheOldSamplesToTheNew()
    {
        float[] old = [.. Enumerable.Repeat(1f, UsacFrameDecoder.CrossfadeLength)];
        float[] output = new float[UsacFrameDecoder.CrossfadeLength + 2];
        output[UsacFrameDecoder.CrossfadeLength] = output[UsacFrameDecoder.CrossfadeLength + 1] = 5f;

        UsacFrameDecoder.Crossfade(old, output);

        Assert.Equal(1f, output[0]);
        Assert.Equal(1f - (1f / 127f), output[1]);
        Assert.Equal(1f - (64f / 127f), output[64]);
        Assert.Equal(0f, output[127]);
        Assert.Equal([5f, 5f], output[UsacFrameDecoder.CrossfadeLength..]);
    }

    // The old and new output are far apart at these changes (the two streams of xaac-*-crossfade code a signal and its reverse): over all 128 samples the largest differences from FDK AAC are 62, 128 and
    // 244 LSB, and 8,512, 723 and 4,590 without the crossfade.
    [Theory]
    [InlineData("xaac-switched-crossfade", 45, 2048, 0, new[] { 117, 2, 288, 7, 68, 47, -53, -157, -117, -162, -146 }, 80)]
    [InlineData("xaac-switched-crossfade", 45, 2048, 1, new[] { 104, -4, 293, 10, 71, 46, -12, -162, -80, -136, -181 }, 80)]
    [InlineData("xaac-lpd-crossfade-no-sbr", 28, 1024, 0, new[] { -3429, -3384, -4327, -8405, 7978, 5099, 706, 83, 257, 101, -14 }, 80)]
    [InlineData("xhe-fdk-mono-switch", 22, 4096, 0, new[] { -1904, 2447, 1971, 2734, 438, -1283, -2777, -3561, 3783, 3978, 3577 }, 250)]
    public void TheFirstSamplesAfterTheChangeAreThoseOfFdkAac(string name, int unit, int frame, int channel, int[] fdk, int bound)
    {
        Dictionary<long, float> samples = Decoded(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name + ".m4a")), channel);

        for (int i = 0; i < Positions.Length; i++)
        {
            float mine = samples[((long)unit * frame) + Positions[i]] * 32768f;
            Assert.InRange(mine, fdk[i] - bound, fdk[i] + bound);
        }
    }

    // The flag cleared in the same file: only the 128 samples after the change are other ones.
    [Theory]
    [InlineData("xaac-switched-crossfade", 45, 2048)]
    [InlineData("xaac-lpd-crossfade-no-sbr", 28, 1024)]
    [InlineData("xhe-fdk-mono-switch", 22, 4096)]
    public void OnlyTheFirstSamplesAfterTheChangeFade(string name, int unit, int frame)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name + ".m4a"));
        byte[] cleared = WithoutCrossfade(file, unit);

        Dictionary<long, float> with = Decoded(file, 0);
        Dictionary<long, float> without = Decoded(cleared, 0);

        long[] differing = [.. with.Keys.Where(position => with[position] != without[position]).Order()];
        long first = (long)unit * frame;
        Assert.NotEmpty(differing);
        Assert.InRange(differing[0], first, first + UsacFrameDecoder.CrossfadeLength - 1);
        Assert.InRange(differing[^1], first, first + UsacFrameDecoder.CrossfadeLength - 1);
        Assert.Equal(with.Keys.Order(), without.Keys.Order());
    }

    // 7.18.3.3: the old decoder is flushed with an access unit of all zero samples. The samples faded from are exactly those the old stream gives for such a unit coded after its last one: all bits zero,
    // which is a dependent unit with no pre-roll, a silent frequency domain frame of one long window with no band, and no fill element. This holds the flush to the clause at this switch point; FDK AAC's
    // own flush is elsewhere (docs/formats/aac.md).
    [Fact]
    public void TheSamplesFadedFromAreThoseOfASilentAccessUnit()
    {
        const int unit = 28;
        const int frame = 1024;
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-crossfade-no-sbr.m4a"));
        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);
        byte[] silent = LdMpsWithheldTests.MovieOf(entry, [.. units.Take(unit), new byte[4]], frame);

        Dictionary<long, float> faded = Decoded(file, 0);
        Dictionary<long, float> plain = Decoded(WithoutCrossfade(file, unit), 0);
        Dictionary<long, float> old = Decoded(silent, 0);

        float[] expected = Samples(plain, unit * frame);
        UsacFrameDecoder.Crossfade(Samples(old, unit * frame), expected);
        Assert.Equal(expected, Samples(faded, unit * frame));
    }

    private static float[] Samples(Dictionary<long, float> samples, long first) =>
        [.. Enumerable.Range(0, UsacFrameDecoder.CrossfadeLength).Select(i => samples[first + i])];

    private static Dictionary<long, float> Decoded(byte[] file, int channel)
    {
        (_, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(file, "switch.m4a");
        return VorbisStreams.ByPosition(sink, channel);
    }

    // The file with applyCrossfade of the access unit's audio pre-roll element set to 0, at the bit the analyzer's walk shows.
    private static byte[] WithoutCrossfade(byte[] file, int unit)
    {
        (Report report, _) = VorbisStreams.Decode(file, "switch.m4a");
        (int at, int length) = Unit(file, unit);

        // The first in the access unit is its own element's: the pre-roll's access units hold none.
        Node flag = Flags(report.Root).First(node => node.Offset >= at && node.Offset < at + length);
        Assert.True(flag.Value?.AsBoolean());
        byte[] cleared = [.. file];
        cleared[flag.Offset] ^= (byte)(0x80 >> flag.BitOffset!.Value);
        return cleared;
    }

    // Where the access unit of the number starts in the file and how long it is, by its sample tables (one chunk).
    private static (int At, int Length) Unit(byte[] data, int unit)
    {
        int stsz = data.AsSpan().IndexOf("stsz"u8) + 4;
        int stco = data.AsSpan().IndexOf("stco"u8) + 4;
        int at = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stco + 8));
        for (int i = 0; i < unit; i++)
        {
            at += BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stsz + 12 + (4 * i)));
        }

        return (at, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stsz + 12 + (4 * unit))));
    }

    private static IEnumerable<Node> Flags(Node node) =>
        (node.Name == "HasCrossfade" ? [node] : Array.Empty<Node>()).Concat(node.Children.SelectMany(Flags));
}
