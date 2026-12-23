using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Formats.Wma.Decoding;

namespace Encspect.Tests.Formats.Wma;

public class WmaProLayerEdgeTests
{
    // The header of the layer of one channel: coded, the end index, the other fields at their fixed values and one band.
    private static List<(uint Value, int Count)> Header(int endIndex) =>
    [
        (0, 1), (1, 1), ((uint)endIndex, 5), (0, 2), (0, 1), (0, 3), (0, 4), (1, 1), (0, 1), (0, 2), (0, 4),
    ];

    private static Bits Written(List<(uint Value, int Count)> fields)
    {
        var data = new byte[64];
        int at = 0;
        foreach ((uint value, int count) in fields)
        {
            for (int i = count - 1; i >= 0; i--, at++)
            {
                data[at / 8] |= (byte)(((value >> i) & 1) << (7 - (at % 8)));
            }
        }

        return new Bits(data, at);
    }

    private static (LayerResult Result, ProLayer Layer, int Position) Read(int length, int lineEnd, List<(uint, int)> fields)
    {
        var parameters = ProParameters.Create(new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 }, [16, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x20, 0, 0x42, 0xC0]);
        var layer = new ProLayer();
        var reader = new ProLayerReader(parameters);
        reader.StartFrame();
        Bits bits = Written(fields);
        return (reader.Read(bits, bits.Length, length, [lineEnd, 0], [true, false], false, layer), layer, bits.Position);
    }

    // The first level code of the level 0, which ends the band's bits.
    private static (uint, int) LevelZero()
    {
        int at = ProLayerTables.FirstValues.IndexOf((short)0);
        return (ProLayerTables.FirstCodes[at], ProLayerTables.FirstLengths[at]);
    }

    [Fact]
    public void ALayerThatStartsPastItsEndIsRefused()
    {
        List<(uint, int)> fields = [.. Header(0), LevelZero()];
        (LayerResult result, _, _) = Read(2048, 100, fields);
        Assert.Equal(LayerResult.Read, result);

        (result, ProLayer layer, int position) = Read(2048, 2000, fields);
        Assert.Equal((LayerResult.NotRebuilt, layer.HeaderBits), (result, position));
    }

    [Fact]
    public void ABlockBelow128LinesHasItsLayerRead()
    {
        (LayerResult result, ProLayer layer, _) = Read(64, 4, [.. Header(31), LevelZero()]);
        Assert.Equal(LayerResult.Read, result);
        LayerBand band = layer.Bands[0][0];
        Assert.Equal((4, ProLayerReader.EndLine(31, 44100, 64), LayerBandKind.Quiet), (band.From, band.To, band.Kind));
    }

    // A band wider than the noise table reaches is 0 past its 769th line, and the RMS is that of the lines before it.
    [Fact]
    public void ANoiseBandWiderThanTheTableReachesEndsInZeros()
    {
        var target = new double[900];
        ProUpperBand.Rebuild(new LayerBand { Kind = LayerBandKind.Noise, Level2 = 40, Exponent = 1, SourceAt = 254, To = 900 }, [], target);
        double rms = Math.Sqrt(target.Take(769).Sum(x => x * x) / 769);
        Assert.Equal(Math.Exp(41 * 0.3515625 * Math.Log(10) / 20), rms, 9);
        Assert.All(target.Skip(769), x => Assert.Equal(0, x));
    }

    [Fact]
    public void ABandOfNoLinesIsNothing()
    {
        double[] target = [];
        ProUpperBand.Rebuild(new LayerBand { Kind = LayerBandKind.CopyWithNoise, Level2 = 40, Exponent = 1, From = 7, To = 7 }, [1, 2, 3], target);
        Assert.Empty(target);
    }
}
