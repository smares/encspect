using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Decoding;

// A packet whose records could need more values than the host lends (2^24 over all channels) is not walked into lent buffers: the decoder writes nothing and reports decode.frame-too-large.
// Vorbis bounds the records of a packet from its setup header alone, so a setup of 32 channels, one residue of type 2 with partitions of one value and eight stages, and blocks of 8192 samples
// needs about 2.4 times the limit (39,845,988 values); every packet of such a stream is reported. FLAC and AC-3 cannot reach the limit, and no input is known to for Opus.
public class FrameTooLargeTests
{
    private const int Channels = 32;

    private static byte[] Identification() =>
        [1, .. "vorbis"u8, .. new VorbisStreams.Bits().Put(0, 32).Put(Channels, 8).Put(44100, 32).Put(0, 32).Put(0, 32).Put(0, 32).Put(13 | (13 << 4), 8).Put(1, 8).Bytes()];

    private static byte[] Setup()
    {
        var bits = new VorbisStreams.Bits();
        bits.Put(0, 8).Put(0x564342, 24).Put(1, 16).Put(2, 24).Put(0, 1).Put(0, 1).Put(0, 5).Put(0, 5).Put(1, 4); // one codebook: two entries of one bit, a lookup of type 1
        bits.Put(0, 32).Put(1, 21).Put(788, 10).Put(0, 1).Put(0, 4).Put(0, 1).Put(0, 1).Put(1, 1); // its minimum 0, delta 1.0, values of one bit, not a sequence, the values 0 and 1
        bits.Put(0, 6).Put(0, 16); // one time domain transform
        bits.Put(0, 6).Put(1, 16).Put(0, 5).Put(0, 2).Put(4, 4); // one floor of type 1: no partitions, two posts
        bits.Put(0, 6).Put(2, 16).Put(0, 24).Put(Channels * 8192 / 2, 24).Put(0, 24).Put(0, 6).Put(0, 8); // one residue of type 2, partitions of one value, one class
        bits.Put(7, 3).Put(1, 1).Put(31, 5); // eight stages
        for (int stage = 0; stage < 8; stage++)
        {
            bits.Put(0, 8);
        }

        bits.Put(0, 6).Put(0, 16).Put(0, 1).Put(0, 1).Put(0, 2).Put(0, 8).Put(0, 8).Put(0, 8); // one mapping of one submap
        bits.Put(0, 6).Put(1, 1).Put(0, 16).Put(0, 16).Put(0, 8); // one long mode
        bits.Put(1, 1);
        return [5, .. "vorbis"u8, .. bits.Bytes()];
    }

    [Fact]
    public void AVorbisSetupWhoseRecordsOutgrowTheLentBuffersIsReportedForEveryPacket()
    {
        List<byte[]> packets = [Identification(), VorbisStreams.Packets("ogg/external-aotuv-b6.03-q5.ogg")[1], Setup(), [0, 0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0]];
        byte[] file = VorbisStreams.Ogg(packets, [0, 8192, 16384]);

        (Report report, _) = VorbisStreams.Decode(file);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.frame-too-large");
        Assert.NotNull(finding.Path);
        Assert.Equal(3, finding.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "vorbis.setup-invalid");
    }
}
