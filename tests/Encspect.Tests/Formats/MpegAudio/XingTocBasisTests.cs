namespace Encspect.Tests.Formats.MpegAudio;

// Where the Xing TOC of Encspect's LAME test files counts its offsets from. Entry k (percent of the playing time) is compared
// with the offsets of the audio frames within one frame of k times the frame count over 100, read from the file's own frame
// headers without the analyzer: the entry equals floor(256 * (offset - base) / total) for some such frame, where the model
// "audio only" takes the offset from the first audio frame and the total as the header's byte count less the header frame, and
// "with header frame" takes both from the header frame's start (the byte count as it stands). Observed in the fixtures:
// LAME 3.90 to 3.93 and 3.95 to 4.0 fit "audio only"; 3.94 beta 1, which also counts the header frame in its frame count, fits
// "with header frame".
public class XingTocBasisTests
{
    private static readonly int[] Mpeg1Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    public static TheoryData<string, bool> Fixtures => new()
    {
        { "external-lame390-alt-extreme", false },
        { "external-lame392-alt-fast-standard", false },
        { "external-lame393-alt-standard", false },
        { "external-lame394b-vbr", true },
        { "external-lame395-preset-standard", false },
        { "external-lame396-preset-standard", false },
        { "external-lame397-preset-standard", false },
        { "external-lame3984-preset-standard", false },
        { "external-lame398b-vbr", false },
        { "external-lame3995-vbr", false },
        { "external-lame3101-vbr", false },
        { "external-lame40-vbr", false },
        { "external-lame-vbr-v2", false },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TheTocFitsTheOffsetsOfItsBasis(string name, bool includesHeaderFrame)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Support.Fixtures.FixtureDirectory, "mpeg-audio", name + ".mp3"));
        List<(int Offset, int Length)> frames = ReadFrames(data);
        (int headerOffset, int headerLength) = frames[0];
        int xing = headerOffset + 4 + 32;
        Assert.Equal("Xing", System.Text.Encoding.ASCII.GetString(data, xing, 4));
        uint flags = ReadUInt32(data, xing + 4);
        Assert.Equal(15u, flags);
        long byteCount = ReadUInt32(data, xing + 12);
        byte[] toc = data[(xing + 16)..(xing + 116)];
        List<(int Offset, int Length)> audio = frames.Skip(1).ToList();

        int audioOnly = Fit(toc, audio, audio[0].Offset, byteCount - headerLength);
        int withHeader = Fit(toc, audio, headerOffset, byteCount);
        int expected = includesHeaderFrame ? withHeader : audioOnly;
        int other = includesHeaderFrame ? audioOnly : withHeader;
        Assert.True(expected >= 90, $"{name}: {expected} of 100 entries fit the expected basis ({other} the other).");
        Assert.True(expected >= other + 30, $"{name}: {expected} against {other} entries.");
    }

    private static int Fit(byte[] toc, List<(int Offset, int Length)> audio, int origin, long total)
    {
        int fits = 0;
        for (int k = 0; k < 100; k++)
        {
            int center = k * audio.Count / 100;
            for (int j = Math.Max(0, center - 1); j <= Math.Min(audio.Count - 1, center + 1); j++)
            {
                if (256 * (audio[j].Offset - origin) / total == toc[k])
                {
                    fits++;
                    break;
                }
            }
        }

        return fits;
    }

    private static uint ReadUInt32(byte[] data, int at) => (uint)((data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3]);

    private static List<(int Offset, int Length)> ReadFrames(byte[] data)
    {
        var frames = new List<(int, int)>();
        int position = 0;
        while (position + 4 <= data.Length && data[position] == 0xFF && (data[position + 1] & 0xE0) == 0xE0)
        {
            int version = (data[position + 1] >> 3) & 3;
            int bitrate = (version == 3 ? Mpeg1Bitrates : Mpeg2Bitrates)[data[position + 2] >> 4] * 1000;
            int rate = (version == 3 ? new[] { 44100, 48000, 32000 } : new[] { 22050, 24000, 16000 })[(data[position + 2] >> 2) & 3];
            int length = ((version == 3 ? 144 : 72) * bitrate / rate) + ((data[position + 2] >> 1) & 1);
            if (position + length > data.Length)
            {
                break;
            }

            frames.Add((position, length));
            position += length;
        }

        return frames;
    }
}
