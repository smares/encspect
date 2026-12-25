using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The elements of the hand-built fixtures with their data changed, each element with its CRC fixed, so that the reader of the data sees the change, or left broken
// (docs/design/mp3-surround.md, "Fixtures and cross-checks"). No change may throw, hang or end in a finding of a failed parse.
public class Mp3SurroundMutationTests
{
    private const int Seeds = 40;

    private static readonly string[] Families = ["flip", "zero-byte", "ff-byte", "random-bytes", "length-shorter", "zeroed"];

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string source in new[] { "every-code", "configurations", "invalid" })
        {
            foreach (string family in Families)
            {
                data.Add(source, family);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Changed_element_data_give_findings_and_no_failure(string source, string family)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", $"elements-{source}.mp3"));
        List<(int Start, int Length)> elements = Elements(original);
        Assert.NotEmpty(elements);

        for (int seed = 0; seed < Seeds; seed++)
        {
            var random = new Random(seed);
            byte[] data = [.. original];
            foreach ((int start, int length) in elements)
            {
                if (length > 4 && random.Next(3) != 0)
                {
                    Change(data, start, length, family, random);
                }
            }

            Report report = Analyzer.CreateDefault().Analyze("changed.mp3", new MemoryStream(data));

            Assert.DoesNotContain(report.Findings, f => f.Code.EndsWith(".failed", StringComparison.Ordinal));
        }
    }

    private static void Change(byte[] data, int start, int length, string family, Random random)
    {
        int payload = start + 4;
        int count = length - 4;
        switch (family)
        {
            case "flip":
                for (int i = random.Next(1, 4); i > 0; i--)
                {
                    data[payload + random.Next(count)] ^= (byte)(1 << random.Next(8));
                }

                break;
            case "zero-byte":
                data[payload + random.Next(count)] = 0;
                break;
            case "ff-byte":
                data[payload + random.Next(count)] = 0xFF;
                break;
            case "random-bytes":
                int from = random.Next(count);
                random.NextBytes(data.AsSpan(payload + from, count - from));
                break;
            case "length-shorter":
                length = 4 + random.Next(count);
                data[start + 1] = (byte)(0x30 | (length >> 4));
                data[start + 2] = (byte)((length << 4) | (data[start + 2] & 0x0F));
                break;
            default:
                data.AsSpan(payload, count).Clear();
                break;
        }

        // Every fifth change leaves the CRC as it was.
        if (random.Next(5) != 0)
        {
            int crc = Crc12(data.AsSpan(payload, length - 4));
            data[start + 2] = (byte)((data[start + 2] & 0xF0) | (crc >> 8));
            data[start + 3] = (byte)crc;
        }
    }

    private static List<(int Start, int Length)> Elements(byte[] data)
    {
        var found = new List<(int Start, int Length)>();
        for (int at = 0; at + 4 <= data.Length; at++)
        {
            int length = ((data[at + 1] & 0x0F) << 4) | (data[at + 2] >> 4);
            if (data[at] == 0xCF && data[at + 1] >> 4 == 3 && length > 4 && at + length <= data.Length
                && Crc12(data.AsSpan(at + 4, length - 4)) == (((data[at + 2] & 0x0F) << 8) | data[at + 3]))
            {
                found.Add((at, length));
                at += length - 1;
            }
        }

        return found;
    }

    private static int Crc12(ReadOnlySpan<byte> data)
    {
        int crc = 0xFFF;
        foreach (byte value in data)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                int feedback = ((crc >> 11) ^ (value >> bit)) & 1;
                crc = ((crc << 1) & 0xFFF) ^ (feedback * 0x80F);
            }
        }

        return crc;
    }
}
