using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ac3;

// Findings of AC-3 and E-AC-3 that no committed fixture raises: each test changes a few bits or bytes of a committed fixture (the checksums stay as they were, which is not
// what the test is about) and asserts the finding it then raises, on a node.
public class Ac3DamageTests
{
    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3", name));

    private static void SetBits(byte[] data, long bit, int count, int value)
    {
        for (int i = 0; i < count; i++)
        {
            long at = bit + i;
            int mask = 0x80 >> (int)(at & 7);
            if (((value >> (count - 1 - i)) & 1) != 0)
            {
                data[at >> 3] |= (byte)mask;
            }
            else
            {
                data[at >> 3] &= (byte)~mask;
            }
        }
    }

    private static void AssertRaised(byte[] data, string name, string code)
    {
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Finding? finding = report.Findings.FirstOrDefault(f => f.Code == code);
        Assert.True(finding is not null, $"{code} is not raised; the findings are {string.Join(", ", report.Findings.Select(f => f.Code))}.");
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }

    private static Node? Find(Node node, string name, string? parent = null)
    {
        foreach (Node child in node.Children)
        {
            if (child.Name == name && (parent is null || node.Name == parent))
            {
                return child;
            }

            if (Find(child, name, parent) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // A frame size code of the smallest frame: the blocks of a stereo frame at 192 kbit/s do not fit it.
    [Fact]
    public void AnAudioBlockPastTheEndOfItsFrameIsReported()
    {
        byte[] data = Read("external-ffmpeg-stereo-192k.ac3");
        int last = data.AsSpan().LastIndexOf(new byte[] { 0x0B, 0x77 });
        data[last + 4] &= 0xC0;
        AssertRaised(data, "overrun.ac3", "ac-3.block-overrun");
    }

    // The independent frame of substream 1 states a frame size of six words, which its own header does not fit.
    [Fact]
    public void FieldsPastTheEndOfAShortFrameAreReported()
    {
        byte[] data = Read("substreams.eac3");
        data[5680 + 2] = (byte)(data[5680 + 2] & 0xF8);
        data[5680 + 3] = 5;
        AssertRaised(data, "header-overrun.eac3", "ac-3.header-overrun");
    }

    // auxdatal of 16,383 bits in a frame whose auxiliary data field holds fewer.
    [Fact]
    public void AnAuxiliaryLengthBeyondTheFieldIsReported()
    {
        byte[] data = Read("joc-auxiliary-data.eac3");
        Report report = Analyzer.CreateDefault().Analyze("aux.eac3", new MemoryStream(data));
        Node length = Find(report.Root, "Auxiliary Data Length")!;
        SetBits(data, (length.Offset * 8) + (length.BitOffset ?? 0), 14, 0x3FFF);
        AssertRaised(data, "auxiliary-length.eac3", "ac-3.auxiliary-length");
    }

    // The first independent substream is of stream type 2, converted from AC-3, and a dependent substream follows it.
    [Fact]
    public void ADependentSubstreamAfterAConvertedOneIsReported()
    {
        byte[] data = Read("substreams.eac3");
        data[2] |= 0x80;
        AssertRaised(data, "converted.eac3", "ac-3.dependent-after-converted");
    }

    // Independent substream 1 holds three audio blocks where substream 0 holds six.
    [Fact]
    public void SubstreamsOfDifferentBlockCountsAreReported()
    {
        byte[] data = Read("substreams.eac3");
        data[5680 + 4] = (byte)((data[5680 + 4] & ~0x30) | 0x20);
        AssertRaised(data, "blocks-differ.eac3", "ac-3.substream-blocks-differ");
    }

    // emdf_version of 3 with a variable_bits extension that asks for a fifth group.
    [Fact]
    public void AnEmdfFieldThatAsksForAFifthGroupIsReported()
    {
        byte[] data = Read("emdf-version.eac3");
        Report report = Analyzer.CreateDefault().Analyze("emdf.eac3", new MemoryStream(data));
        Node version = Find(report.Root, "Version", "EMDF Container")!;
        long at = (version.Offset * 8) + (version.BitOffset ?? 0);
        SetBits(data, at, 2, 3);
        SetBits(data, at + 2, 12, 0b001001001001);
        AssertRaised(data, "emdf-limit.eac3", "ac-3.emdf-limit");
    }

    // A sample that starts with the sync word in little-endian byte order (0x770B).
    [Fact]
    public void ASampleInLittleEndianByteOrderIsReported()
    {
        byte[] data = Read("external-ffmpeg-mp4-5.1-448k.mp4");
        int mdat = data.AsSpan().IndexOf("mdat"u8);
        int sync = mdat + data.AsSpan(mdat).IndexOf(new byte[] { 0x0B, 0x77 });
        (data[sync], data[sync + 1]) = (data[sync + 1], data[sync]);
        AssertRaised(data, "little-endian.mp4", "ac-3.little-endian");
    }

    // An ac-3 sample entry that holds a dec3 box.
    [Fact]
    public void AConfigurationBoxOfTheOtherCodecIsReported()
    {
        byte[] data = Read("external-ffmpeg-mp4-5.1-448k.mp4");
        "dec3"u8.CopyTo(data.AsSpan(data.AsSpan().IndexOf("dac3"u8)));
        AssertRaised(data, "box-type.mp4", "ac-3.config-box-type");
    }

    // A dac3 box of one byte, where its fields take three.
    [Fact]
    public void AConfigurationBoxCutInsideAFieldIsReported()
    {
        byte[] data = Read("external-ffmpeg-mp4-5.1-448k.mp4");
        int at = data.AsSpan().IndexOf("dac3"u8) - 4;
        data[at + 3] = 9;
        AssertRaised(data, "truncated-box.mp4", "ac-3.config-truncated");
    }

    // The mixing metadata of the first frame of substreams.eac3 (an independent 5.1 frame that has none) gets a mix definition of 3 and a mixdeflen of 0, which holds two bytes,
    // and mixing parameters that need more. The bits after it move on and the same number leave the frame's end, where the file's padding is.
    [Fact]
    public void MixingParametersBeyondTheirLengthAreReported()
    {
        byte[] data = Read("substreams.eac3");
        const int frameBytes = 800;
        long Bits(long at, int count) => Enumerable.Range(0, count).Aggregate(0L, (value, i) => (value << 1) | (uint)((data[(at + i) >> 3] >> (7 - (int)((at + i) & 7))) & 1));

        Assert.Equal((0L, 7L, 1L), (Bits(16, 2), Bits(36, 3), Bits(39, 1)));
        long mixmdate = 45 + 5 + 1 + (Bits(50, 1) == 1 ? 8 : 0);
        Assert.Equal(0L, Bits(mixmdate, 1));

        // For 3/2 and the LFE: dmixmod and the four mix levels (14 bits of 0), no LFE mix level, pgmscle 0, extpgmscle 0, mixdef 3, mixdeflen 0, then 16 bits of set flags and fields
        // (mixdata2e, the premix fields, six channel scale flags).
        bool[] inserted = [.. Enumerable.Repeat(false, 17), true, true, .. Enumerable.Repeat(false, 5), .. Enumerable.Repeat(true, 16)];
        long frameEnd = frameBytes * 8L;
        long tail = frameEnd - 17 - 1 - inserted.Length;
        bool[] original = [.. Enumerable.Range(0, (int)(frameEnd - mixmdate - 1)).Select(i => Bits(mixmdate + 1 + i, 1) == 1)];
        bool[] rebuilt = [.. inserted, .. original[..(original.Length - inserted.Length)]];
        SetBits(data, mixmdate, 1, 1);
        for (int i = 0; i < rebuilt.Length; i++)
        {
            SetBits(data, mixmdate + 1 + i, 1, rebuilt[i] ? 1 : 0);
        }

        Assert.True(tail > mixmdate);
        AssertRaised(data, "mix-data-overrun.eac3", "ac-3.mix-data-overrun");
    }

    [Fact]
    public void Probe()
    {
        byte[] a = Read("external-ffmpeg-stereo-192k.ac3");
        int last = a.AsSpan().LastIndexOf(new byte[] { 0x0B, 0x77 });
        a[last + 4] &= 0xC0;
        byte[] b = Read("substreams.eac3");
        b[5680 + 2] = (byte)(b[5680 + 2] & 0xF8);
        b[5680 + 3] = 5;
        string o = "";
        foreach (byte[] d in new[] { a, b })
        {
            Report report = Analyzer.CreateDefault().Analyze("x.ac3", new MemoryStream(d), new AnalysisOptions { Decoding = new DecodeOptions() });
            o += string.Join(", ", report.Findings.Select(f => f.Code)) + " | ";
        }

        Assert.Fail(o);
    }
}
