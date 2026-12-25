using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Formats.MpegAudio.Decoding.Lossless;

namespace Encspect.Tests.Formats.MpegAudio;

// mp3HD's 49 data tables have no formula (docs/design/mp3hd.md section 7). They approximate a known chain: MP3's synthesis followed by an integer MDCT of 576 lines.
// So one line through the mapping and the inverse integer MDCT gives the samples that line gives through MP3's synthesis, up to the error of 16-bit tables.
public class Mp3HdMappingChainTests
{
    private const int Lines = 576;
    private const int Granules = 12;
    private const int Amplitude = 1 << 24;
    private const int Delay = 912;
    private const int LongScale = 0x43E1DB33;
    private const int ShortScale = 0x27311C28;

    // The bounds are the measured errors, rounded up: relative, root mean square over the whole response. They cover lines 0 to 17, 18 to 557 and 558 to 575;
    // the mapping's blocks end at line 558, so the last 18 lines are approximated less closely, and short blocks' highest lines not at all.
    [Theory]
    [InlineData(0, 0.014, 0.006, 0.45)]
    [InlineData(1, 0.019, 0.015, 0.45)]
    [InlineData(2, 0.031, 0.019, 1.0001)]
    [InlineData(3, 0.065, 0.015, 0.45)]
    public void The_mapping_and_the_inverse_transform_give_what_MP3_synthesis_gives(int type, double first, double middle, double last)
    {
        for (int line = 0; line < Lines; line++)
        {
            float[] synthesis = Float(type, line), integer = Integer(type, line);
            double error = 0, energy = 0;
            for (int n = 0; n < integer.Length; n++)
            {
                // The delay of the integer chain against MP3's synthesis, and the scale that the constants of the dequantizer give.
                double want = n >= Delay ? 65536.0 / LongScale * synthesis[n - Delay] : 0;
                error += (integer[n] - want) * (integer[n] - want);
                energy += want * want;
            }

            // Short blocks' lines 567 to 575 reach no table, so they give no output.
            double bound = line < 18 ? first : line < 558 ? middle : type == 2 && line < 567 ? middle : last;
            Assert.True(Math.Sqrt(error / energy) < bound, $"Line {line}: {Math.Sqrt(error / energy):F4}");
        }
    }

    // The block types of the granules fed, legal around the granule that holds the line.
    private static (int[] Types, int At) Sequence(int type)
    {
        int[] types = new int[Granules];
        if (type == 0)
        {
            return (types, 4);
        }

        types[3] = 1;
        types[4] = 2;
        types[5] = 3;
        return (types, type + 2);
    }

    private static float[] Float(int type, int line)
    {
        (int[] types, int at) = Sequence(type);
        var samples = new float[Granules * Lines];
        var lines = new float[Lines];
        var overlap = new float[9 * 32];
        var history = new float[Polyphase.HistoryLength];
        var scratch = new float[Polyphase.ScratchLength];
        int previous = 0;
        for (int granule = 0; granule < Granules; granule++)
        {
            Array.Clear(lines);
            lines[line] = granule == at ? Amplitude * (type == 2 ? (float)LongScale / ShortScale : 1) : 0;
            int blockType = types[granule];
            if (blockType != 2)
            {
                Layer3Kernels.Antialias(lines, 31);
            }

            Layer3Kernels.ImdctGranule(lines, overlap, blockType, 0, previous, 0);
            previous = blockType;
            Layer3Kernels.ChangeSign(lines);
            Polyphase.Granule(history, lines, 18, 1, samples.AsSpan(granule * Lines, Lines), scratch);
        }

        return samples;
    }

    private static float[] Integer(int type, int line)
    {
        (int[] types, int at) = Sequence(type);
        var samples = new float[Granules * Lines];
        var mapping = new Mp3HdMapping();
        var transform = new Mp3HdTransform();
        var y = new int[Lines];
        var mapped = new int[Lines];
        var output = new int[Lines];
        int typeBefore = 0, typeBeforeThat = 0;
        for (int granule = 0; granule < Granules; granule++)
        {
            Array.Clear(y);
            y[line] = granule == at ? Amplitude : 0;
            mapping.Map(y, types[granule], line + 1, mapped);
            transform.Inverse(mapped, typeBeforeThat >= 2, false, false, output);
            (typeBeforeThat, typeBefore) = (typeBefore, types[granule]);
            for (int i = 0; i < Lines; i++)
            {
                samples[(granule * Lines) + i] = output[i];
            }
        }

        return samples;
    }
}
