using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.Musepack;

// The channel mode follows "Stereo Coding", not the header's mid/side flag, which only says that frames may use it.
public class MusepackChannelModeTests
{
    // The fixture's header flags mid/side. A payload of zeros reads as a silent frame that codes no subband; one of ones as no frame at all.
    [Theory]
    [InlineData(40, 0x00, "Stereo")]
    [InlineData(2, 0xFF, "Joint stereo")]
    public void The_channel_mode_follows_the_frames_read(int length, byte fill, string mode)
    {
        byte[] file = WithAudioPackets(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc-standard.mpc")), length, fill);

        Assert.Equal(mode, Analyzer.CreateDefault().Analyze("crafted.mpc", new MemoryStream(file)).Streams.Single().ChannelMode);
    }

    // The SV8 file with the payload of every audio packet replaced: after "MPCK", packets of a two-letter key and a size that counts itself
    // and the key, seven bits a byte (SV8 specification, "Packet format").
    private static byte[] WithAudioPackets(byte[] file, int length, byte fill)
    {
        var result = new List<byte>(file[..4]);
        for (int at = 4; at + 3 <= file.Length;)
        {
            int next = at + 2;
            int size = 0;
            do
            {
                size = (size << 7) | (file[next] & 0x7F);
            }
            while ((file[next++] & 0x80) != 0);

            if (size < 3)
            {
                break;
            }

            if (file[at] == 'A' && file[at + 1] == 'P')
            {
                result.AddRange([(byte)'A', (byte)'P', (byte)(3 + length)]);
                result.AddRange(Enumerable.Repeat(fill, length));
            }
            else
            {
                result.AddRange(file.AsSpan(at, size));
            }

            at += size;
        }

        return [.. result];
    }
}
