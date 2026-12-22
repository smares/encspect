using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// What is withheld after missing input is the length of the tail before the gap, also where the decoder withheld that tail itself
// (docs/design/samples-definition.md, question 9 (d)).
public class WmaStandardTailSkipTests
{
    private const string Mono = "asf/external-windows-wma92-cbr-mono-44k-48.wma";
    private const int QuarterSize = 2;

    // Two objects are lost. After the first, blocks reuse exponents that are gone, so their output is withheld, the tail before the second
    // gap included. The blocks after the second gap send exponents: without the skip their first samples would be written.
    private sealed class RunSink : IPcmSink
    {
        public List<(long First, int Length)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Length);

        public void Write(PcmBlock block)
        {
            if (Runs.Count > 0 && Runs[^1].First + Runs[^1].Length == block.Position)
            {
                Runs[^1] = (Runs[^1].First, Runs[^1].Length + block.Length);
            }
            else
            {
                Runs.Add((block.Position, block.Length));
            }
        }

        public void End(long samples)
        {
        }
    }

    [Fact]
    public void ATailThatWasWithheldStillSkipsAsManySamplesAfterTheGap()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Mono));
        List<byte[]> objects = AsfBuilder.Objects(Mono, 0x0161);
        int at = file.AsSpan().IndexOf(new Guid("B7DC0791-A9B7-11CF-8EE6-00C00C205365").ToByteArray());
        ReadOnlySpan<byte> p = file.AsSpan(at);
        var format = new AudioFormat(0x0161, 1, (int)BinaryPrimitives.ReadUInt32LittleEndian(p[82..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(p[86..]),
            BinaryPrimitives.ReadUInt16LittleEndian(p[90..]), 16);
        StdParameters parameters = StdParameters.Create(format, p.Slice(96, BinaryPrimitives.ReadUInt16LittleEndian(p[94..])).ToArray());
        int frame = parameters.FrameLength;
        Assert.True(parameters.UsesVariableBlocks && parameters.UsesBitReservoir && !parameters.UsesNoiseSubstitution);

        for (int i = 0; i < objects.Count; i++)
        {
            byte[] superframe = Superframe(parameters, objects[i].Length, i, isSent: i is not (3 or 4));
            superframe.CopyTo(file, file.AsSpan().IndexOf(objects[i]));
        }

        var sink = new RunSink();
        using var stream = new MemoryStream(LosePacket(LosePacket(file, 5), 2));
        Report report = Analyzer.CreateDefault().Analyze("tail.wma", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid");
        // The second run starts 768 samples, three eighths of a frame (the tail before the second gap), after the first position decoded again.
        Assert.Equal(2048, frame);
        Assert.Equal([(4096L, 8960), (27392L, 16384)], sink.Runs);
    }

    // Three frames of four blocks of a quarter of the frame each; a block sends its exponents (all the same) or reuses them.
    private static byte[] Superframe(StdParameters p, int align, int index, bool isSent)
    {
        var body = new WmaBitWriter();
        for (int n = 0; n < 3; n++)
        {
            for (int b = 0; b < 4; b++)
            {
                if (n == 0 && b == 0)
                {
                    body.Write(QuarterSize, p.SizeIndexBits).Write(QuarterSize, p.SizeIndexBits);
                }

                body.Write(QuarterSize, p.SizeIndexBits);
                Block(p, body, isSent);
            }
        }

        var header = new WmaBitWriter().Write((uint)(((index & 15) << 4) | 3), 8).Write(0, p.BitOffsetBits);
        byte[] data = new byte[align];
        header.ToBytes(align).CopyTo(data, 0);
        int start = 8 + p.BitOffsetBits;
        Assert.True(start + body.Length <= align * 8);
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i])
            {
                data[(start + i) / 8] |= (byte)(0x80 >> ((start + i) % 8));
            }
        }

        return data;
    }

    private static void Block(StdParameters p, WmaBitWriter w, bool isSent)
    {
        w.Write(1, 1);
        w.Write(20, 7);
        w.Write(isSent ? 1u : 0u, 1);
        if (isSent)
        {
            int covered = 0;
            for (int band = 0; covered < p.FrameLength >> QuarterSize; band++)
            {
                w.Code(Tables.ExponentCodes, Tables.ExponentLengths, 60);
                int width = band < p.ExponentBands[QuarterSize].Length ? p.ExponentBands[QuarterSize][band] : 0;
                covered += width > 0 ? width : 4;
            }
        }

        int book = 2 * p.CodebookPair;
        w.Code(Tables.CoefficientCodes[book], Tables.CoefficientLengths[book], 2);
        w.Write(0, 1);
        w.Code(Tables.CoefficientCodes[book], Tables.CoefficientLengths[book], 1);
    }

    // The file without one data packet, its sizes and packet counts made right.
    private static byte[] LosePacket(byte[] file, int index)
    {
        int properties = file.AsSpan().IndexOf(new Guid("8CABDCA1-A947-11CF-8EE4-00C00C205365").ToByteArray());
        int data = file.AsSpan().IndexOf(new Guid("75B22636-668E-11CF-A6D9-00AA0062CE6C").ToByteArray());
        int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(properties + 92));
        int start = data + 50 + (index * size);
        byte[] result = [.. file[..start], .. file[(start + size)..]];
        long packets = BinaryPrimitives.ReadInt64LittleEndian(result.AsSpan(properties + 56)) - 1;
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(properties + 56), packets);
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(properties + 40), result.Length);
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(data + 16), BinaryPrimitives.ReadInt64LittleEndian(result.AsSpan(data + 16)) - size);
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(data + 40), packets);
        return result;
    }
}
