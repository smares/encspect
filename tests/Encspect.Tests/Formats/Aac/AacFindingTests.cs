using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// One crafted input for each finding of the AAC parser that no fixture's manifest lists: an ADTS file or ADIF stream built from an encoder-written fixture or from raw data block bits, an
// AudioSpecificConfig handed to its reader, a payload a container hands over, and an MP4 file whose sample table or configuration is changed. FindingCoverageTests checks that every code
// the parser emits is asserted somewhere.
public class AacFindingTests
{
    private static string Fixture(string name) => Path.Combine(Fixtures.FixtureDirectory, "aac", name);

    private static byte[] Adts(string name) => File.ReadAllBytes(Fixture(Path.Combine("adts", name)));

    // The bytes of a string of 0 and 1 (spaces ignored), padded with zero bits to whole bytes.
    private static byte[] Bits(string bits)
    {
        string text = bits.Replace(" ", string.Empty, StringComparison.Ordinal);
        text = text.PadRight((text.Length + 7) / 8 * 8, '0');
        return [.. Enumerable.Range(0, text.Length / 8).Select(i => Convert.ToByte(text.Substring(i * 8, 8), 2))];
    }

    // The frames of an ADTS file: where each starts and how long it is, from its frame length field.
    private static List<(int Offset, int Length)> Frames(byte[] file)
    {
        var frames = new List<(int, int)>();
        int at = 0;
        while (at + 7 <= file.Length && file[at] == 0xFF && (file[at + 1] & 0xF0) == 0xF0)
        {
            int length = ((file[at + 3] & 3) << 11) | (file[at + 4] << 3) | (file[at + 5] >> 5);
            frames.Add((at, length));
            at += length;
        }

        return frames;
    }

    // Frames of the AAC LC profile at 44.1 kHz with no CRC and the buffer fullness of a variable bitrate, each holding the same raw data block.
    private static byte[] Chain(byte[] block, int channelConfiguration, int count = 4)
    {
        int length = 7 + block.Length;
        byte[] header =
        [
            0xFF, 0xF1, (byte)((1 << 6) | (4 << 2) | (channelConfiguration >> 2)), (byte)(((channelConfiguration & 3) << 6) | ((length >> 11) & 3)),
            (byte)((length >> 3) & 0xFF), (byte)(((length & 7) << 5) | 0x1F), 0xFC,
        ];
        return [.. Enumerable.Repeat<byte[]>([.. header, .. block], count).SelectMany(frame => frame)];
    }

    private static readonly Dictionary<string, Func<byte[]>> Crafts = new()
    {
        // A frame of the MPEG-2 ID with the reserved profile, in every frame so that they stay one stream.
        ["aac.reserved-profile"] = () =>
        {
            byte[] file = Adts("stereo.aac");
            foreach ((int offset, _) in Frames(file))
            {
                file[offset + 1] |= 0x08;
                file[offset + 2] |= 0xC0;
            }

            return file;
        },

        // The second position of a frame of four protected raw data blocks, 0x10, is not above the first, 0x33.
        ["aac.block-positions-invalid"] = () =>
        {
            byte[] file = Adts("crc-blocks.aac");
            (int offset, _) = Frames(file)[0];
            file[offset + 9] = 0x00;
            file[offset + 10] = 0x10;
            return file;
        },

        // A protected frame of one block whose syntax breaks cannot be read to its end, so the elements its CRC covers are not known.
        ["aac.crc-not-verified"] = () =>
        {
            byte[] file = Adts("crc-stereo.aac");
            file[Frames(file)[0].Offset + 10] = 0xFF;
            return file;
        },

        ["aac.buffer-fullness-mixed"] = () =>
        {
            byte[] file = Adts("cbr.aac");
            (int offset, _) = Frames(file)[1];
            file[offset + 5] |= 0x1F;
            file[offset + 6] |= 0xFC;
            return file;
        },

        ["aac.encoder-claim-differs"] = () => [.. TestFiles.Id3v23(("TSSE", "LAME 3.100")), .. File.ReadAllBytes(Fixture("faac-1.40-adts.aac"))],

        // The first block of an ADIF stream breaks, and more than a block's longest length follows it: ADIF marks no block start, so none can be found after it.
        ["aac.adif-blocks-unread"] = () =>
        {
            byte[] file = [.. Adts("adif.aac"), .. new byte[70_000]];
            file[14] = 0xFF;
            return file;
        },

        // A fill element of 2 bytes whose data element says it holds 1 byte of data after its length: 3 bytes in all.
        ["aac.fill-payload-overrun"] = () => Chain(Bits("110 0010 0010 0000 00000001 111"), 2),

        // A single channel element of max_sfb 1 and a zero section, with pulse data that starts at scalefactor band 63, past the last band.
        ["aac.pulse-out-of-range"] = () => Chain(Bits("000 0000 01100100 0 00 0 000001 0 0000 00001 1 00 111111 00000 0001 0 0 111"), 1),
    };

    public static TheoryData<string> Codes => [.. Crafts.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Codes))]
    public void CraftedFileRaisesTheFinding(string code)
    {
        Report report = Analyzer.CreateDefault().Analyze("crafted.aac", new MemoryStream(Crafts[code]()));

        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        TestFiles.CheckInsideParents(report.Root);
    }

    // AudioSpecificConfigs (ISO/IEC 14496-3 1.6.2.1, Table 1.19) written out in bits: the audio object type (5 bits), the sampling frequency index (4), the channel configuration (4), and what its object type follows.
    private static readonly Dictionary<string, string> Configs = new()
    {
        // Object type 2 and a rate index, cut inside the channel configuration.
        ["aac.config-truncated"] = "00010 0100 00",

        // Object type 2, 44.1 kHz, stereo, frame length 0, no core coder, extension flag 1 and then extensionFlag3 1.
        ["aac.extension3"] = "00010 0100 0010 0 0 1 1",

        // Object type 8 (CELP), which no part of its configuration is read for.
        ["aac.object-type-not-analyzed"] = "01000 0100 0010 000",

        // Object type 2, 44.1 kHz, stereo, then the sync extension 0x2B7 naming object type 1, which it does not define.
        ["aac.unknown-sync-extension"] = "00010 0100 0010 0 0 0 01010110111 00001",

        // Object type 42 (USAC), rate index 3 of its own table, coreSbrFrameLengthIndex 5 and channel configuration index 1.
        ["aac.usac-reserved-frame-length"] = "11111 001010 0000 0000 00011 101 00001 0000000000",

        // Object type 2, 44.1 kHz, channel configuration 0 and a program config element that has no element and no comment.
        ["aac.pce-without-channels"] = "00010 0100 0000 0 0 0" + new string('0', 49),
    };

    public static TheoryData<string> ConfigCodes => [.. Configs.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(ConfigCodes))]
    public void CraftedConfigurationRaisesTheFinding(string code)
    {
        var reports = new List<(Severity Severity, string Code)>();
        var node = new Node("AudioSpecificConfig", 0, 1);
        AudioSpecificConfig.Parse(new MappedBytes(Bits(Configs[code]), 0), node, (severity, found, _, _) => reports.Add((severity, found)));

        Assert.Contains(code, reports.Select(r => r.Code));
    }

    // A container that hands over bytes of ADIF as one payload, which no sniff of the file has checked.
    private static Report Payload(byte[] payload)
    {
        byte[] file = ChunkedContainer.Build("RIFF", "TEST", ("AAC ", payload));
        return TestFiles.Analyze(file, new ChunkedContainer(codecs: new Dictionary<string, string> { ["AAC "] = "aac" }));
    }

    [Fact]
    public void AnAdifHeaderCutInsideAFieldIsTruncated()
    {
        Report report = Payload([.. "ADIF"u8.ToArray(), 0x00]);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.adif-header-truncated");
        Assert.NotNull(finding.Path);
    }

    // Variable bitrate, one program config element that has no channel.
    [Fact]
    public void AnAdifHeaderWithoutChannelsIsInvalid()
    {
        Report report = Payload([.. "ADIF"u8.ToArray(), 0x10, .. new byte[16]]);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.adif-header-invalid");
        Assert.NotNull(finding.Path);
    }

    private static Report Mp4(Action<byte[]> changeEntry, int[] sizes)
    {
        byte[] entry = Mp4Builder.AacEntry();
        changeEntry(entry);
        byte[] unit = Mp4Builder.AacUnit();
        byte[] data = Mp4Builder.FileWithMoov(at => Mp4Builder.Trak(1, entry, Mp4Builder.Stts(sizes.Length, 1024), Mp4Builder.Stsc(sizes.Length), Mp4Builder.Sizes(sizes),
            Mp4Builder.ChunkOffsets([at])), [.. sizes.SelectMany(s => s == 0 ? [] : unit)]);
        return Analyzer.CreateDefault().Analyze("crafted.m4a", new MemoryStream(data));
    }

    // Object type 7 (TwinVQ) has raw data blocks that are not read, so SBR signaled in their fill elements would go unseen.
    [Fact]
    public void AnObjectTypeWhoseBlocksAreNotReadMayHideImplicitSignaling()
    {
        Report twinVq = Mp4(entry =>
        {
            int config = entry.AsSpan().IndexOf<byte>([0x05, 2, 0x12, 0x10]);
            entry[config + 2] = 0x3A;
        }, [100, 100, 100]);

        Finding finding = Assert.Single(twinVq.Findings, f => f.Code == "aac.implicit-signaling-not-checked");
        Assert.NotNull(finding.Path);
    }

    [Fact]
    public void AnAccessUnitOfNoBytesIsReported()
    {
        byte[] unit = Mp4Builder.AacUnit();
        (byte[] file, _) = PagedContainer.Build(8, [0x12, 0x10], unit, [], unit);
        Report report = TestFiles.Analyze(file, new PagedContainer("aac", configured: true));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.empty-access-units");
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }
}
